using System.Diagnostics;
using System.Text;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Asking the user to authenticate (<see cref="LinuxUserAuthentication"/>) against a polkit authority and an fprintd of
/// the tests' own on a private system bus, the PAM configuration read from folders of the test's own, and, where
/// <c>CIS_POLKIT_APP_ID</c> names an app whose policy is installed, against the system's polkit with its text agent.
/// </summary>
public sealed class UserAuthenticationTests : IDisposable
{
    private const string AppId = "dev.cis.tests.authentication";
    private const string General = AppId + ".authenticate";
    private const string Unlock = General + ".unlock-journal";

    private static readonly DBusInterfaceInfo s_authority = new(Polkit.AuthorityInterface,
    [
        new DBusMethodInfo("CheckAuthorization", [new("subject", "(sa{sv})"), new("action_id", "s"), new("details", "a{ss}"), new("flags", "u"), new("cancellation_id", "s")], [new("result", "(bba{ss})")]),
        new DBusMethodInfo("CancelCheckAuthorization", [new("cancellation_id", "s")]),
        new DBusMethodInfo("EnumerateActions", [new("locale", "s")], [new("action_descriptions", "a(ssssssuuua{ss})")]),
    ]);

    private static readonly DBusInterfaceInfo s_fprintManager = new(Fprint.ManagerInterface,
        [new DBusMethodInfo("GetDefaultDevice", [], [new("device", "o")])]);

    private static readonly DBusInterfaceInfo s_fprintDevice = new(Fprint.DeviceInterface,
        [new DBusMethodInfo("ListEnrolledFingers", [new("username", "s")], [new("enrolled_fingers", "as")])]);

    private readonly DirectoryInfo _pam = Directory.CreateTempSubdirectory("cis-pam-");

    public void Dispose() => _pam.Delete(recursive: true);

    private PamStack WritePam(params (string Service, string Text)[] files) => WritePam(_pam.FullName, files);

    private static PamStack WritePam(string folder, params (string Service, string Text)[] files)
    {
        foreach (var (service, text) in files) File.WriteAllText(Path.Combine(folder, service), text);
        return new PamStack([folder]);
    }

    private PamStack WithFingerprints() => WritePam(("polkit-1", "auth sufficient pam_fprintd.so\nauth required pam_unix.so\n"));

    /// <summary>Starts it on <paramref name="ui"/> with a system bus connection of the test's delivering there, as the platform's does.</summary>
    private static async Task<Started> StartAsync(UiThread ui, PrivateBus system, PamStack pam, TimeSpan? fingersInterval = null)
    {
        var bus = await system.ConnectAsync(ui.Context).Within();
        var told = new Told();
        var authentication = await ui.Run(() =>
        {
            var started = LinuxUserAuthentication.Start(ui.Dispatcher, AppId, () => Task.FromResult<DBusConnection?>(bus), pam, told.Changed);
            if (fingersInterval is { } interval) started.FingersInterval = interval;
            return started;
        });
        return new Started(ui, bus, authentication, told);
    }

    /// <summary>How many times a change was told, on the UI thread.</summary>
    private sealed class Told
    {
        public int Count;

        public void Changed() => Count++;
    }

    private sealed class Started(UiThread ui, DBusConnection bus, LinuxUserAuthentication authentication, Told told) : IAsyncDisposable
    {
        public LinuxUserAuthentication Authentication => authentication;

        /// <summary>How many times a change of what the properties say was told.</summary>
        public Task<int> Changes() => ui.Run(() => told.Count);

        public DBusConnection Bus => bus;

        /// <summary>Waits for the first read.</summary>
        public Task ReadAsync() => authentication.Started.Within();

        public Task<bool> CanAuthenticate() => ui.Run(() => authentication.CanAuthenticate);

        public Task Run(Action<LinuxUserAuthentication> action) => ui.Run(() => action(authentication));

        public Task<Biometry> Biometry() => ui.Run(() => authentication.Biometry);

        public Task<AuthenticationResult> AuthenticateAsync(string reason, bool biometricsOnly = false) => ui.Run(() => authentication.AuthenticateAsync(reason, biometricsOnly));

        /// <summary>Starts asking, returning the task without waiting for it.</summary>
        public async Task<Task<AuthenticationResult>> StartAuthenticating(string reason)
        {
            Task<AuthenticationResult>? asking = null;
            await ui.Run(() => { asking = authentication.AuthenticateAsync(reason); });
            return asking!;
        }

        /// <summary>Waits until <paramref name="condition"/>, read on the UI thread, holds.</summary>
        public async Task UntilAsync(Func<LinuxUserAuthentication, bool> condition, string what)
        {
            var deadline = DateTime.UtcNow + Waits.Timeout;
            while (!await ui.Run(() => condition(authentication)))
            {
                if (DateTime.UtcNow > deadline) Assert.Fail($"Waited {Waits.Timeout.TotalSeconds:0} seconds for {what}.");
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await ui.Run(authentication.Dispose);
            bus.Dispose();
            ui.ThrowIfFailed();
        }
    }

    // The authority's answer to a check: authorized, a challenge, and its details.
    private static void Answer(DBusMethodCall call, bool authorized, bool challenge, params (string Key, string Value)[] details)
    {
        var reply = call.CreateReply("(bba{ss})");
        reply.WriteValue(DBusValue.Struct(DBusValue.Boolean(authorized), DBusValue.Boolean(challenge),
            DBusValue.Array("{ss}", [.. details.Select(d => DBusValue.DictEntry(DBusValue.String(d.Key), DBusValue.String(d.Value)))])));
        call.Reply(reply);
    }

    // The actions registered: the app's general action and its reason's, annotated with the reason, among another app's.
    private static void AnswerActions(DBusMethodCall call, params (string Id, string? Reason)[] actions)
    {
        var reply = call.CreateReply("a(ssssssuuua{ss})");
        reply.WriteValue(DBusValue.Array("(ssssssuuua{ss})", [.. actions.Prepend((Id: "org.example.other.authenticate", Reason: (string?)"unlock your journal")).Select(action => DBusValue.Struct(
            DBusValue.String(action.Id), DBusValue.String("Confirm it's you"), DBusValue.String("Wants to confirm it's you."), DBusValue.String("Cis"), DBusValue.String(""), DBusValue.String(""),
            DBusValue.UInt32(1), DBusValue.UInt32(1), DBusValue.UInt32(2),
            DBusValue.Array("{ss}", action.Reason is null ? [] : [DBusValue.DictEntry(DBusValue.String(LinuxUserAuthentication.ReasonAnnotation), DBusValue.String(action.Reason))])))]));
        call.Reply(reply);
    }

    private static (string Action, uint Flags, string Cancellation) Check(DBusMethodCall call)
    {
        var reader = call.GetReader();
        _ = reader.ReadValue("(sa{sv})");
        var action = reader.ReadString();
        _ = reader.ReadValue("a{ss}");
        return (action, reader.ReadUInt32(), reader.ReadString());
    }

    /// <summary>An authority that registers the general action and the journal's reason and answers checks with <paramref name="answer"/>.</summary>
    private static Task<FakeService> AuthorityAsync(PrivateBus system, Action<DBusMethodCall, (string Action, uint Flags, string Cancellation)> answer) =>
        FakeService.StartAsync(system, Polkit.AuthorityName, Polkit.AuthorityPath, s_authority, call =>
        {
            switch (call.Member)
            {
                case "EnumerateActions":
                    AnswerActions(call, (General, null), (Unlock, "unlock your journal"));
                    break;
                case "CheckAuthorization":
                    answer(call, Check(call));
                    break;
                default:
                    call.ReplyEmpty();
                    break;
            }
        });

    /// <summary>An fprintd whose default reader has <paramref name="fingers"/> enrolled (none: its error).</summary>
    private static Task<FakeService> FprintAsync(PrivateBus system, params string[] fingers) => FprintAsync(system, () => fingers);

    /// <summary>An fprintd whose default reader has the fingers <paramref name="fingers"/> says enrolled as it is asked.</summary>
    private static async Task<FakeService> FprintAsync(PrivateBus system, Func<string[]> fingers)
    {
        const string Device = "/net/reactivated/Fprint/Device/0";
        var service = await FakeService.StartAsync(system, Fprint.ServiceName, Fprint.ManagerPath, s_fprintManager, call =>
        {
            var reply = call.CreateReply("o");
            reply.WriteObjectPath(Device);
            call.Reply(reply);
        });
        _ = service.Connection.RegisterObject(Device, DBusObject.Of(new TestInterface(s_fprintDevice, call =>
        {
            var enrolled = fingers();
            if (enrolled.Length == 0)
            {
                call.ReplyError(Fprint.NoEnrolledPrintsError, "No fingerprints enrolled");
                return true;
            }
            var reply = call.CreateReply("as");
            reply.WriteValue(DBusValue.StringArray(enrolled));
            call.Reply(reply);
            return true;
        })));
        return service;
    }

    [Fact]
    public async Task It_reads_as_it_starts_whether_polkit_would_ask_checking_the_apps_general_action_without_asking()
    {
        using var system = new PrivateBus();
        system.Require();
        using var authority = await AuthorityAsync(system, (call, _) => Answer(call, authorized: false, challenge: true));
        using var ui = new UiThread();
        await using var started = await StartAsync(ui, system, WritePam());

        await started.ReadAsync();
        Assert.True(await started.CanAuthenticate());
        Assert.Equal(1, await started.Changes());
        var (member, arguments) = authority.NextCall();
        Assert.Equal("CheckAuthorization", member);
        // The subject is the app's connection, whose process and user polkit looks up itself.
        Assert.Equal("system-bus-name", arguments[0][0].AsString());
        var subject = arguments[0][1];
        Assert.Equal(1, subject.Count);
        Assert.Equal("name", subject[0][0].AsString());
        Assert.Equal(started.Bus.UniqueName, subject[0][1].AsVariant().AsString());
        Assert.Equal(General, arguments[1].AsString());
        // No details (an app that isn't root may pass none) and no asking.
        Assert.Equal(0, arguments[2].Count);
        Assert.Equal(0u, arguments[3].AsUInt32());
        Assert.Equal("", arguments[4].AsString());
        // Read once: the properties answer with it.
        Assert.True(await started.CanAuthenticate());
        Assert.Empty(authority.Calls);
    }

    [Fact]
    public async Task Until_polkit_answers_it_cant_authenticate_and_a_polkit_that_never_answers_leaves_the_ui_thread_free()
    {
        using var system = new PrivateBus();
        system.Require();
        using var checks = new System.Collections.Concurrent.BlockingCollection<DBusMethodCall>();
        using var authority = await AuthorityAsync(system, (call, _) => checks.Add(call));
        using var fprint = await FprintAsync(system, "right-index-finger");
        using var ui = new UiThread();
        await using var started = await StartAsync(ui, system, WithFingerprints());

        Assert.True(checks.TryTake(out var first, Waits.Timeout));
        var clock = Stopwatch.StartNew();
        Assert.False(await started.CanAuthenticate());
        Assert.Equal(Biometry.None, await started.Biometry());
        // Asking waits for polkit as the UI thread goes on.
        var asking = await started.StartAuthenticating("unlock your journal");
        Assert.False(await started.CanAuthenticate());
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"The properties took {clock.Elapsed.TotalMilliseconds:0} ms.");
        Assert.False(started.Authentication.Started.IsCompleted);
        Assert.False(asking.IsCompleted);

        // Once polkit answers, what it said is known.
        Answer(first, authorized: false, challenge: true);
        await started.ReadAsync();
        Assert.True(await started.CanAuthenticate());
        Assert.Equal(Biometry.Fingerprint, await started.Biometry());
        Assert.False(asking.IsCompleted);
        await started.DisposeAsync();
        Assert.Equal(AuthenticationResult.Cancelled, await asking.Within());
    }

    [Fact]
    public async Task What_polkit_says_changed_is_read_again()
    {
        using var system = new PrivateBus();
        system.Require();
        var installed = false;
        using var authority = await AuthorityAsync(system, (call, check) =>
        {
            if (Volatile.Read(ref installed)) Answer(call, authorized: false, challenge: true);
            else call.ReplyError(Polkit.FailedError, $"Action {check.Action} is not registered");
        });
        using var ui = new UiThread();
        await using var started = await StartAsync(ui, system, WritePam());
        await started.ReadAsync();
        Assert.False(await started.CanAuthenticate());
        // Nothing found that wasn't so before the read: nothing told.
        Assert.Equal(0, await started.Changes());

        // The app's package installed: polkit says its actions changed.
        Volatile.Write(ref installed, true);
        authority.Signal(Polkit.AuthorityPath, Polkit.AuthorityInterface, "Changed", "", _ => { });
        await started.UntilAsync(a => a.CanAuthenticate, "the action to be read again");
        Assert.Equal(1, await started.Changes());

        Volatile.Write(ref installed, false);
        authority.Signal(Polkit.AuthorityPath, Polkit.AuthorityInterface, "Changed", "", _ => { });
        await started.UntilAsync(a => !a.CanAuthenticate, "the action removed to be read again");
        Assert.Equal(2, await started.Changes());
    }

    [Fact]
    public async Task Polkit_and_fprintd_starting_are_read_again_and_the_fingers_as_the_biometry_is_read()
    {
        using var system = new PrivateBus();
        system.Require();
        using var ui = new UiThread();
        await using var started = await StartAsync(ui, system, WithFingerprints(), fingersInterval: TimeSpan.MaxValue);
        await started.ReadAsync();
        Assert.False(await started.CanAuthenticate());

        // polkit starts.
        using var authority = await AuthorityAsync(system, (call, _) => Answer(call, authorized: false, challenge: true));
        await started.UntilAsync(a => a.CanAuthenticate, "polkit to be read as it started");
        Assert.Equal(Biometry.None, await started.Biometry());

        // fprintd starts.
        var fingers = new[] { "right-index-finger" };
        using (var fprint = await FprintAsync(system, () => Volatile.Read(ref fingers)))
        {
            await started.UntilAsync(a => a.Biometry == Biometry.Fingerprint, "fprintd to be read as it started");
            // polkit's answer and the fingers, each told.
            Assert.Equal(2, await started.Changes());

            // Fingers deleted: fprintd says nothing, the biometry's read reads them again.
            Volatile.Write(ref fingers, []);
            Assert.Equal(Biometry.Fingerprint, await started.Biometry());
            started.Authentication.FingersInterval = TimeSpan.Zero;
            await started.UntilAsync(a => a.Biometry == Biometry.None, "the fingers to be read again");
            Assert.Equal(3, await started.Changes());

            // Enrolled again in the desktop's settings: read as the app becomes active, and told.
            Volatile.Write(ref fingers, ["left-thumb"]);
            await started.Run(a => a.OnAppActivated());
            await started.UntilAsync(a => a.Biometry == Biometry.Fingerprint, "the fingers enrolled to be read as the app became active");
            Assert.Equal(4, await started.Changes());
        }
    }

    [Fact]
    public async Task One_already_authorized_can_authenticate_and_succeeds()
    {
        using var system = new PrivateBus();
        system.Require();
        using var authority = await AuthorityAsync(system, (call, _) => Answer(call, authorized: true, challenge: false));
        using var ui = new UiThread();
        await using var started = await StartAsync(ui, system, WritePam());

        await started.ReadAsync();
        Assert.True(await started.CanAuthenticate());
        Assert.Equal(AuthenticationResult.Succeeded, await started.AuthenticateAsync("unlock your journal"));
    }

    [Fact]
    public async Task Where_polkit_refuses_the_app_its_action_isnt_registered_or_there_is_no_polkit_it_cant()
    {
        using var system = new PrivateBus();
        system.Require();
        using var ui = new UiThread();

        // No authority on the bus at all.
        await using (var started = await StartAsync(ui, system, WithFingerprints()))
        {
            await started.ReadAsync();
            Assert.False(await started.CanAuthenticate());
            Assert.Equal(Biometry.None, await started.Biometry());
            Assert.Equal(AuthenticationResult.Unavailable, await started.AuthenticateAsync("unlock your journal"));
        }

        // No system bus.
        var alone = await ui.Run(() => LinuxUserAuthentication.Start(ui.Dispatcher, AppId, () => Task.FromResult<DBusConnection?>(null), WithFingerprints(), () => { }));
        await alone.Started.Within();
        Assert.False(await ui.Run(() => alone.CanAuthenticate));
        Assert.Equal(AuthenticationResult.Unavailable, await ui.Run(() => alone.AuthenticateAsync("unlock your journal")));
        await ui.Run(alone.Dispose);

        var registered = true;
        using var authority = await AuthorityAsync(system, (call, check) =>
        {
            if (Volatile.Read(ref registered)) Answer(call, authorized: false, challenge: false);
            else call.ReplyError(Polkit.FailedError, $"Action {check.Action} is not registered");
        });
        using var fprint = await FprintAsync(system, "right-index-finger");
        foreach (var answer in new[] { "refused", "not registered" })
        {
            Volatile.Write(ref registered, answer == "refused");
            await using var started = await StartAsync(ui, system, WithFingerprints());
            await started.ReadAsync();
            Assert.False(await started.CanAuthenticate());
            Assert.Equal(Biometry.None, await started.Biometry());
            Assert.Equal(AuthenticationResult.Unavailable, await started.AuthenticateAsync("unlock your journal"));
        }
        // Never asking the user.
        Assert.DoesNotContain(authority.Calls, call => call.Member == "CheckAuthorization" && call.Arguments[3].AsUInt32() != 0);
    }

    [Theory]
    [InlineData("unlock your journal", Unlock)]
    [InlineData("  unlock your journal ", Unlock)]
    [InlineData("export your notes", General)]
    public async Task It_asks_with_the_reasons_own_action_or_the_general_one_letting_the_agent_ask(string reason, string action)
    {
        using var system = new PrivateBus();
        system.Require();
        using var authority = await AuthorityAsync(system, (call, check) => Answer(call, authorized: check.Flags != 0, challenge: check.Flags == 0));
        using var ui = new UiThread();
        await using var started = await StartAsync(ui, system, WritePam());
        await started.ReadAsync();

        var (result, onUi) = await ui.Run(async () =>
        {
            var result = await started.Authentication.AuthenticateAsync(reason);
            return (result, ui.Dispatcher.CheckAccess());
        });
        Assert.Equal(AuthenticationResult.Succeeded, result);
        Assert.True(onUi);
        var asked = authority.Calls.Where(call => call.Member == "CheckAuthorization" && call.Arguments[3].AsUInt32() != 0).ToList();
        var check = Assert.Single(asked);
        Assert.Equal(action, check.Arguments[1].AsString());
        Assert.Equal(Polkit.AllowUserInteraction, check.Arguments[3].AsUInt32());
        // Named, so that it can be cancelled.
        Assert.NotEqual("", check.Arguments[4].AsString());
        Assert.Contains(authority.Calls, call => call.Member == "EnumerateActions");
    }

    [Theory]
    [InlineData(true, false, false, AuthenticationResult.Succeeded)]
    [InlineData(false, false, false, AuthenticationResult.Failed)]
    [InlineData(false, false, true, AuthenticationResult.Cancelled)]
    [InlineData(false, true, false, AuthenticationResult.Unavailable)]
    public async Task What_polkit_answers_is_the_result(bool authorized, bool challenge, bool dismissed, AuthenticationResult expected)
    {
        using var system = new PrivateBus();
        system.Require();
        using var authority = await AuthorityAsync(system, (call, check) =>
        {
            if (check.Flags == 0) Answer(call, authorized: false, challenge: true);
            else if (dismissed) Answer(call, authorized, challenge, (Polkit.DismissedDetail, "true"));
            else Answer(call, authorized, challenge);
        });
        using var ui = new UiThread();
        await using var started = await StartAsync(ui, system, WritePam());

        Assert.Equal(expected, await started.AuthenticateAsync("unlock your journal"));
    }

    [Fact]
    public async Task Biometry_only_is_unavailable_without_asking()
    {
        using var system = new PrivateBus();
        system.Require();
        using var authority = await AuthorityAsync(system, (call, _) => Answer(call, authorized: false, challenge: true));
        using var fprint = await FprintAsync(system, "right-index-finger");
        using var ui = new UiThread();
        await using var started = await StartAsync(ui, system, WithFingerprints());
        await started.ReadAsync();
        Assert.Equal(Biometry.Fingerprint, await started.Biometry());

        Assert.Equal(AuthenticationResult.Unavailable, await started.AuthenticateAsync("unlock your journal", biometricsOnly: true));
        Assert.DoesNotContain(authority.Calls, call => call.Member == "EnumerateActions" || call.Arguments[3].AsUInt32() != 0);
    }

    [Fact]
    public async Task A_check_under_way_when_it_is_disposed_is_cancelled_by_its_name()
    {
        using var system = new PrivateBus();
        system.Require();
        var asking = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var authority = await AuthorityAsync(system, (call, check) =>
        {
            if (check.Flags == 0) Answer(call, authorized: false, challenge: true);
            // The agent's dialog is up: the answer waits for the user.
            else asking.SetResult(check.Cancellation);
        });
        using var ui = new UiThread();
        var started = await StartAsync(ui, system, WritePam());

        var result = await started.StartAuthenticating("unlock your journal");
        var cancellation = await asking.Task.Within();
        Assert.False(result.IsCompleted);

        await ui.Run(started.Authentication.Dispose);
        Assert.Equal(AuthenticationResult.Cancelled, await result.Within());
        var (member, arguments) = authority.NextCall();
        while (member != "CancelCheckAuthorization") (member, arguments) = authority.NextCall();
        Assert.Equal(cancellation, arguments[0].AsString());
        // Disposed, it says it can't and asks no more.
        Assert.False(await started.CanAuthenticate());
        Assert.Equal(AuthenticationResult.Unavailable, await started.AuthenticateAsync("unlock your journal"));
        await started.DisposeAsync();
    }

    [Fact]
    public async Task The_biometry_is_a_fingerprint_where_fprintd_has_fingers_enrolled_and_polkits_pam_stack_verifies_them()
    {
        using var system = new PrivateBus();
        system.Require();
        using var authority = await AuthorityAsync(system, (call, _) => Answer(call, authorized: false, challenge: true));
        using var ui = new UiThread();

        async Task<Biometry> BiometryAsync(PamStack pam)
        {
            await using var started = await StartAsync(ui, system, pam);
            await started.ReadAsync();
            return await started.Biometry();
        }

        // No fprintd.
        Assert.Equal(Biometry.None, await BiometryAsync(WithFingerprints()));
        using (var fprint = await FprintAsync(system))
            Assert.Equal(Biometry.None, await BiometryAsync(WithFingerprints()));
        using (var fprint = await FprintAsync(system, "right-index-finger"))
        {
            Assert.Equal(Biometry.Fingerprint, await BiometryAsync(WithFingerprints()));
            var (member, arguments) = fprint.NextCall();
            Assert.Equal("GetDefaultDevice", member);
            Assert.Empty(arguments);
            // Enrolled, but polkit's stack only takes the password.
            Assert.Equal(Biometry.None, await BiometryAsync(WritePam(("polkit-1", "auth required pam_unix.so\n"))));
        }
    }

    [Fact]
    public async Task The_platform_asks_with_the_apps_own_actions_until_its_run_ends()
    {
        using var bus = new PrivateBus();
        bus.Require();
        using var system = new PrivateBus();
        system.Require();
        using var authority = await AuthorityAsync(system, (call, _) => Answer(call, authorized: false, challenge: true));
        await using var session = await ShellSession.StartAsync(bus, system);
        // Read on the platform's system bus as the run started; the launch doesn't wait for it.
        var (_, arguments) = authority.NextCall();
        await session.LaunchAsync();

        // Told if it came after the launch; before, the app reads it as it launches.
        await BusChecks.Until(() => session.Ui.Run(() => session.Platform.UserAuthentication!.CanAuthenticate), "polkit's answer");
        Assert.Equal(LinuxApp.Id + ".authenticate", arguments[1].AsString());

        await session.StopAsync();
        Assert.Null(await session.Ui.Run(() => session.Platform.UserAuthentication));
    }

    [Fact]
    public void A_services_stack_is_its_first_folders_file_else_others()
    {
        using var second = new TemporaryFolder();
        WritePam(second.Path, ("polkit-1", "auth sufficient pam_fprintd.so\n"), ("other", "auth required pam_fprintd.so\n"));
        WritePam(("polkit-1", "auth required pam_unix.so\n"));
        var stack = new PamStack([_pam.FullName, second.Path]);
        // The administrator's file hides the distribution's.
        Assert.False(stack.Runs("polkit-1", "auth", "pam_fprintd.so"));
        Assert.True(new PamStack([second.Path, _pam.FullName]).Runs("polkit-1", "auth", "pam_fprintd.so"));
        // A service without a file of its own is "other"'s.
        Assert.True(stack.Runs("sudo", "auth", "pam_fprintd.so"));
        Assert.False(new PamStack([_pam.FullName]).Runs("sudo", "auth", "pam_fprintd.so"));
    }

    [Fact]
    public void A_stack_takes_in_the_files_it_includes_of_its_type()
    {
        var stack = WritePam(
            ("polkit-1", "#%PAM-1.0\n# auth sufficient pam_fprintd.so\n@include common-auth\naccount include common-account\n"),
            ("common-auth", "auth\t[success=2 default=ignore]\tpam_fprintd.so max-tries=1 \\\n  timeout=10\nauth [success=1 default=ignore] /usr/lib/security/pam_unix.so nullok\nauth requisite pam_deny.so\n"),
            ("common-account", "account required pam_unix.so\n"),
            ("login", "-auth optional pam_gnome_keyring.so\nauth substack common-auth\n"),
            ("sudo", "auth include system-auth\naccount required pam_fprintd.so\n"),
            ("system-auth", "auth required pam_unix.so\nauth include sudo\n"));
        Assert.True(stack.Runs("polkit-1", "auth", "pam_fprintd.so"));
        Assert.True(stack.Runs("polkit-1", "auth", "pam_unix.so"));
        Assert.True(stack.Runs("polkit-1", "account", "pam_unix.so"));
        Assert.False(stack.Runs("polkit-1", "account", "pam_fprintd.so"));
        Assert.True(stack.Runs("login", "auth", "pam_fprintd.so"));
        Assert.True(stack.Runs("login", "auth", "pam_gnome_keyring.so"));
        // The commented line isn't read; another type's line isn't this type's; files including each other end.
        Assert.False(stack.Runs("sudo", "auth", "pam_fprintd.so"));
        Assert.True(stack.Runs("sudo", "auth", "pam_unix.so"));
        Assert.False(stack.Runs("missing", "auth", "pam_unix.so"));
    }

    private sealed class TemporaryFolder : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-pam-");

        public string Path => _folder.FullName;

        public void Dispose() => _folder.Delete(recursive: true);
    }

    /// <summary>
    /// Against the system's polkit, where <c>CIS_POLKIT_APP_ID</c> names an app whose policy (from its Linux folder's
    /// <c>share/polkit-1/actions</c>) is installed and no desktop agent would ask for this process: it can
    /// authenticate; without an agent it is unavailable; with <c>pkttyagent</c> asking for this process, for a reason
    /// the app declared (or its general action where it declared none) the agent says the reason's message, a wrong
    /// password fails, and disposing it while the agent asks cancels the agent's request.
    /// </summary>
    [Fact]
    public async Task With_the_systems_polkit_and_its_text_agent()
    {
        var appId = Environment.GetEnvironmentVariable("CIS_POLKIT_APP_ID");
        Assert.SkipWhen(string.IsNullOrEmpty(appId), "CIS_POLKIT_APP_ID names no app whose polkit policy is installed.");
        string reason, action, message;
        using (var system = await DBusConnection.ConnectSystemBusAsync(cancellationToken: TestContext.Current.CancellationToken).Within())
        {
            var actions = await Polkit.EnumerateActionsAsync(system, TestContext.Current.CancellationToken).Within();
            var general = actions.Single(a => a.Id == appId + ".authenticate");
            var declared = actions.FirstOrDefault(a => a.Id.StartsWith(general.Id + ".", StringComparison.Ordinal) && a.Annotations.ContainsKey(LinuxUserAuthentication.ReasonAnnotation));
            (reason, action, message) = declared is null
                ? ("confirm it's you", general.Id, general.Message)
                : (declared.Annotations[LinuxUserAuthentication.ReasonAnnotation], declared.Id, declared.Message);
        }
        using var ui = new UiThread();
        using var bus = await DBusConnection.ConnectSystemBusAsync(new DBusConnectionOptions { Context = ui.Context }, TestContext.Current.CancellationToken).Within();
        var authentication = await ui.Run(() => LinuxUserAuthentication.Start(ui.Dispatcher, appId!, () => Task.FromResult<DBusConnection?>(bus), PamStack.System, () => { }));
        try
        {
            await authentication.Started.Within();
            Assert.True(await ui.Run(() => authentication.CanAuthenticate));
            Assert.Equal(AuthenticationResult.Unavailable, await ui.Run(() => authentication.AuthenticateAsync(reason)));

            using var agent = TextAgent.Start(Environment.ProcessId);
            // Until the agent has registered, polkit has no one to ask: asked again until it asks for the password.
            var result = AuthenticationResult.Unavailable;
            var deadline = DateTime.UtcNow + Waits.Timeout;
            while (result == AuthenticationResult.Unavailable && DateTime.UtcNow < deadline)
            {
                Task<AuthenticationResult>? asking = null;
                await ui.Run(() => { asking = authentication.AuthenticateAsync(reason); });
                var typed = false;
                while (!asking!.IsCompleted)
                {
                    if (!typed && agent.Said("Password:") > 0)
                    {
                        agent.Type("not the password\n");
                        typed = true;
                    }
                    await Task.Delay(20, TestContext.Current.CancellationToken);
                }
                result = await asking;
            }
            Assert.Equal(AuthenticationResult.Failed, result);
            await agent.WaitForAsync("AUTHENTICATION FAILED", 1);
            Assert.Equal(1, agent.Said($"AUTHENTICATING FOR {action} ===="));
            Assert.Equal(1, agent.Said(message));

            Task<AuthenticationResult>? cancelled = null;
            await ui.Run(() => { cancelled = authentication.AuthenticateAsync(reason); });
            await agent.WaitForAsync("Password:", 2);
            await ui.Run(authentication.Dispose);
            Assert.Equal(AuthenticationResult.Cancelled, await cancelled!.Within());
            // polkit tells the agent; pkttyagent hears it once the line it is reading the password from ends.
            agent.Type("\n");
            await agent.WaitForAsync("Cancelled", 1);
        }
        finally
        {
            await ui.Run(authentication.Dispose);
            ui.ThrowIfFailed();
        }
    }

    /// <summary>polkit's text agent, <c>pkttyagent</c>, asking for one process, run in a terminal of <c>script</c>'s that the test types into.</summary>
    private sealed class TextAgent : IDisposable
    {
        private readonly Process _process;
        private readonly StringBuilder _said = new();
        private readonly Task _reading;

        private TextAgent(Process process)
        {
            _process = process;
            _reading = Task.Run(async () =>
            {
                var buffer = new char[256];
                int read;
                while ((read = await process.StandardOutput.ReadAsync(buffer)) > 0)
                    lock (_said) _said.Append(buffer, 0, read);
            });
        }

        public static TextAgent Start(int process)
        {
            var start = new ProcessStartInfo("script", ["-qfc", $"pkttyagent --process {process}", "/dev/null"])
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            return new TextAgent(Process.Start(start) ?? throw new InvalidOperationException("script didn't start."));
        }

        public void Type(string text)
        {
            _process.StandardInput.Write(text);
            _process.StandardInput.Flush();
        }

        /// <summary>How many times the agent has said <paramref name="text"/>.</summary>
        public int Said(string text)
        {
            string said;
            lock (_said) said = _said.ToString();
            var count = 0;
            for (var at = said.IndexOf(text, StringComparison.Ordinal); at >= 0; at = said.IndexOf(text, at + text.Length, StringComparison.Ordinal)) count++;
            return count;
        }

        /// <summary>Waits until the agent has said <paramref name="text"/> <paramref name="times"/> times.</summary>
        public async Task WaitForAsync(string text, int times)
        {
            var deadline = DateTime.UtcNow + Waits.Timeout;
            while (Said(text) < times)
            {
                if (DateTime.UtcNow > deadline || _process.HasExited)
                {
                    lock (_said) Assert.Fail($"The agent didn't say \"{text}\" {times} times; it said:\n{_said}");
                }
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
        }

        public void Dispose()
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            _process.WaitForExit();
            _reading.Wait(Waits.Timeout);
            _process.Dispose();
        }
    }
}
