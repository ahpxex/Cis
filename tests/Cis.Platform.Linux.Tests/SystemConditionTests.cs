using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Saving power, the user's idle time and the session's end as the desktop's services tell them, against doubles on
/// private buses; and the user's languages and the app's folders, from environments of the tests' own.
/// </summary>
public sealed class SystemConditionTests : IDisposable
{
    private const string Profiles = "org.freedesktop.UPower.PowerProfiles";
    private const string ProfilesPath = "/org/freedesktop/UPower/PowerProfiles";
    private const string Idle = "org.gnome.Mutter.IdleMonitor";
    private const string IdlePath = "/org/gnome/Mutter/IdleMonitor/Core";

    private readonly PrivateBus _sessionBus = new();
    private readonly PrivateBus _systemBus = new();

    public void Dispose()
    {
        _sessionBus.Dispose();
        _systemBus.Dispose();
    }

    [Fact]
    public async Task The_power_saver_profile_is_low_power_mode_and_its_changes_are_told()
    {
        _systemBus.Require();
        using var daemon = await _systemBus.ConnectAsync().Within();
        var profiles = new TestInterface(new DBusInterfaceInfo(Profiles, properties: [new("ActiveProfile", "s")]));
        profiles.Properties["ActiveProfile"] = DBusValue.String("power-saver");
        using var exported = daemon.RegisterObject(ProfilesPath, DBusObject.Of(profiles));
        Assert.Equal(DBusRequestNameReply.PrimaryOwner, await daemon.RequestNameAsync(Profiles, cancellationToken: TestContext.Current.CancellationToken).Within());

        await using var session = await ShellSession.StartAsync(_sessionBus, _systemBus);
        // Read before the launch: what the app starts with, told nothing.
        Assert.True(await session.Ui.Run(() => session.Platform.IsLowPowerMode));
        await session.LaunchAsync();
        Assert.Empty(Events(session));

        Change("balanced");
        await BusChecks.Until(() => Events(session).Count == 1, "the power saver's end to be told");
        Assert.False(await session.Ui.Run(() => session.Platform.IsLowPowerMode));
        // From one profile that doesn't save power to another says nothing.
        Change("performance");
        Change("power-saver");
        await BusChecks.Until(() => Events(session).Count == 2, "the power saver to be told");
        Assert.True(await session.Ui.Run(() => session.Platform.IsLowPowerMode));
        Assert.Equal([SystemEvent.LowPowerModeChanged, SystemEvent.LowPowerModeChanged], Events(session));
        Assert.Equal(ThermalState.Unknown, session.Platform.ThermalState);

        void Change(string profile) =>
            daemon.EmitPropertiesChanged(ProfilesPath, Profiles, [KeyValuePair.Create("ActiveProfile", DBusValue.String(profile))]);
    }

    [Fact]
    public async Task Without_an_idle_monitor_the_idle_time_is_unknown()
    {
        _sessionBus.Require();
        await using var session = await ShellSession.StartAsync(_sessionBus);
        Assert.Null(await session.Ui.Run(() => session.Platform.IdleTime));
        Assert.False(await session.Ui.Run(() => session.Platform.IsLowPowerMode));
    }

    [Fact]
    public async Task Mutters_idle_monitor_tells_how_long_the_user_has_been_idle_and_when_they_are_back()
    {
        _sessionBus.Require();
        using var mutter = await _sessionBus.ConnectAsync().Within();
        var monitor = new Monitor(mutter, idle: 90_000);
        using var exported = mutter.RegisterObject(IdlePath, DBusObject.Of(monitor.Interface));
        Assert.Equal(DBusRequestNameReply.PrimaryOwner, await mutter.RequestNameAsync(Idle, cancellationToken: TestContext.Current.CancellationToken).Within());

        await using var session = await ShellSession.StartAsync(_sessionBus);
        Assert.Empty(monitor.Calls);
        // The first reading starts the watch; the answer comes with it.
        await BusChecks.Until(async () => await IdleTime() is { } time && time >= TimeSpan.FromSeconds(90) && time < TimeSpan.FromSeconds(120), "the time the user has been idle");
        await BusChecks.Until(() => monitor.Calls.Contains("AddUserActiveWatch"), "the user's return to be watched for");

        monitor.Fire(Monitor.ActiveWatch);
        await BusChecks.Until(async () => await IdleTime() == TimeSpan.Zero, "the user to be back");
        monitor.Fire(Monitor.IdleWatch);
        await BusChecks.Until(async () => await IdleTime() is { } time && time >= LinuxIdleTime.Threshold, "the user to be idle again");
        Assert.Single(monitor.Calls, "AddIdleWatch");

        Task<TimeSpan?> IdleTime() => session.Ui.Run(() => session.Platform.IdleTime);
    }

    [Fact]
    public async Task A_user_who_is_back_as_their_return_begins_to_be_watched_for_is_not_idle_for_good()
    {
        _sessionBus.Require();
        using var mutter = await _sessionBus.ConnectAsync().Within();
        // The signals follow the answers that name their watches at once: the app reads them together.
        var monitor = new Monitor(mutter, idle: 90_000) { FiresAtOnce = true };
        using var exported = mutter.RegisterObject(IdlePath, DBusObject.Of(monitor.Interface));
        Assert.Equal(DBusRequestNameReply.PrimaryOwner, await mutter.RequestNameAsync(Idle, cancellationToken: TestContext.Current.CancellationToken).Within());

        await using var session = await ShellSession.StartAsync(_sessionBus);
        await BusChecks.Until(async () => await IdleTime() is not null, "the time the user has been idle");
        await BusChecks.Until(async () => await IdleTime() == TimeSpan.Zero, "the user to be back");
        monitor.Fire(Monitor.IdleWatch);
        await BusChecks.Until(() => monitor.Calls.Count(c => c == "AddUserActiveWatch") == 2, "the user's return to be watched for again");
        await BusChecks.Until(async () => await IdleTime() == TimeSpan.Zero, "the user to be back again");

        Task<TimeSpan?> IdleTime() => session.Ui.Run(() => session.Platform.IdleTime);
    }

    [Fact]
    public async Task Asked_by_the_desktop_whether_the_session_may_end_the_app_is_told_and_the_desktop_answered()
    {
        _sessionBus.Require();
        using var portal = await FakeDesktopPortal.StartAsync(_sessionBus, new FakePortalInterface(PortalInterfaces.Inhibit, 3,
            new FakePortalMethod("CreateMonitor", "sa{sv}"), new FakePortalMethod("QueryEndResponse", "o", MakesRequest: false, OutSignature: "")));
        portal.AutoRespond = static _ => (0, []);
        await using var session = await ShellSession.StartAsync(_sessionBus);
        await session.LaunchAsync();
        var watching = session.Ui.Run(session.Platform.WatchSessionShellOnlyAsync);
        var create = await portal.NextCallAsync();
        Assert.Equal("CreateMonitor", create.Method);
        Assert.NotEmpty(create.Options["session_handle_token"].AsString());
        await watching.Within();

        // Running; asked; called off; asked again; ending: told once each time it is asked.
        Change(1);
        Change(2);
        var answer = await portal.NextCallAsync();
        Assert.Equal("QueryEndResponse", answer.Method);
        Assert.Equal(Handle, answer.Arguments[0].AsString());
        Assert.Equal([SystemEvent.SessionEnding], Events(session));
        Change(1);
        Change(2);
        _ = await portal.NextCallAsync();
        Change(3);
        await session.Ui.Run(() => { });
        Assert.Equal([SystemEvent.SessionEnding, SystemEvent.SessionEnding], Events(session));

        void Change(uint state)
        {
            var signal = DBusMessageWriter.Signal(FakeDesktopPortal.PortalPath, PortalInterfaces.Inhibit, "StateChanged", "oa{sv}");
            signal.WriteObjectPath(Handle);
            signal.BeginArray();
            signal.BeginDictEntry();
            signal.WriteString("session-state");
            signal.WriteVariant(DBusValue.UInt32(state));
            signal.EndDictEntry();
            signal.EndArray();
            portal.Connection.Send(signal);
        }
    }

    private const string Handle = "/org/freedesktop/portal/desktop/session/1_1/monitor";

    [Theory]
    [InlineData("en_US.UTF-8", "en-US")]
    [InlineData("zh_TW", "zh-TW")]
    [InlineData("sr_RS.UTF-8@latin", "sr-Latn-RS")]
    [InlineData("de_DE@euro", "de-DE")]
    [InlineData("ja", "ja")]
    [InlineData("C.UTF-8", null)]
    [InlineData("POSIX", null)]
    [InlineData("", null)]
    [InlineData("en/US", null)]
    public void A_locale_names_its_language(string locale, string? tag) => Assert.Equal(tag, LinuxPlatform.TagOf(locale));

    [Fact]
    public void The_languages_are_gettexts_list_and_then_the_locale_of_messages()
    {
        Assert.Equal(["zh-CN", "zh", "en-US"], Languages(("LANGUAGE", "zh_CN:zh:C"), ("LANG", "en_US.UTF-8")));
        Assert.Equal(["fr-FR"], Languages(("LC_ALL", ""), ("LC_MESSAGES", "fr_FR.UTF-8"), ("LANG", "en_US.UTF-8")));
        Assert.Equal(["en-GB", "en"], Languages(("LANGUAGE", "en_GB:en"), ("LANG", "en_GB.UTF-8")));
        // gettext takes no notice of LANGUAGE in the C locale.
        Assert.Empty(Languages(("LANGUAGE", "de"), ("LANG", "C")));
        Assert.Empty(Languages());

        static IReadOnlyList<string> Languages(params (string Name, string Value)[] variables) =>
            LinuxPlatform.LanguagesOf(name => variables.FirstOrDefault(v => v.Name == name).Value);
    }

    [Fact]
    public void The_apps_folders_are_the_xdg_ones_under_its_name()
    {
        var folders = LinuxPlatform.FoldersOf("Notes", new XdgDirectories(name => name == "XDG_CACHE_HOME" ? "/var/tmp/cache" : null, "/home/ada"));
        Assert.Equal("/home/ada/.local/share/Notes", folders.Data);
        Assert.Equal("/var/tmp/cache/Notes", folders.Cache);
        Assert.Equal("/home/ada/.local/state/Notes", folders.State);
        Assert.Equal("/home/ada/.local/state/Notes/logs", folders.Logs);
        Assert.Equal("/var/tmp/cache/Notes/Temporary", folders.Temporary);
        // A name is one folder, never a way out of it.
        Assert.Equal("/home/ada/.local/share", System.IO.Path.GetDirectoryName(LinuxPlatform.FoldersOf("../a/b", new XdgDirectories(_ => null, "/home/ada")).Data));
    }

    [Fact]
    public void Temporary_files_are_kept_where_no_other_user_can_put_a_folder_or_a_link_first()
    {
        // Whatever the temporary folder of the system is: in the user's home, on the disk.
        var folders = LinuxPlatform.FoldersOf("Notes", new XdgDirectories(name => name == "XDG_RUNTIME_DIR" ? "/run/user/1000" : null, "/home/ada"));
        Assert.Equal("/home/ada/.cache/Notes/Temporary", folders.Temporary);
        // This user's own, as the app gets it: not in the folder everyone writes in.
        var own = LinuxPlatform.FoldersOf("Notes").Temporary;
        Assert.StartsWith(XdgDirectories.Current.CacheHome + "/", own, StringComparison.Ordinal);
        Assert.NotEqual(System.IO.Path.GetTempPath().TrimEnd('/'), System.IO.Path.GetDirectoryName(own));
    }

    private static List<SystemEvent> Events(ShellSession session) => session.Ui.Run(() => session.App.SystemEvents.ToList()).Result;

    /// <summary>Mutter's idle monitor, with one idle watch and one for the user's return.</summary>
    private sealed class Monitor
    {
        public const uint IdleWatch = 7;
        public const uint ActiveWatch = 8;

        private readonly DBusConnection _connection;
        private readonly ulong _idle;
        private readonly List<string> _calls = [];

        public Monitor(DBusConnection connection, ulong idle)
        {
            (_connection, _idle) = (connection, idle);
            Interface = new TestInterface(new DBusInterfaceInfo(Idle,
                methods:
                [
                    new("GetIdletime", [], [new("idletime", "t")]),
                    new("AddIdleWatch", [new("interval", "t")], [new("id", "u")]),
                    new("AddUserActiveWatch", [], [new("id", "u")]),
                ],
                signals: [new("WatchFired", [new("id", "u")])]), Handle);
        }

        public TestInterface Interface { get; }

        /// <summary>Whether the user is back the moment their return is watched for.</summary>
        public bool FiresAtOnce { get; init; }

        public IReadOnlyList<string> Calls
        {
            get
            {
                lock (_calls) return [.. _calls];
            }
        }

        public void Fire(uint watch)
        {
            var signal = DBusMessageWriter.Signal(IdlePath, Idle, "WatchFired", "u");
            signal.WriteUInt32(watch);
            _connection.Send(signal);
        }

        private bool Handle(DBusMethodCall call)
        {
            lock (_calls) _calls.Add(call.Member);
            if (call.Member == "GetIdletime")
            {
                var time = call.CreateReply("t");
                time.WriteUInt64(_idle);
                call.Reply(time);
                return true;
            }
            var reply = call.CreateReply("u");
            reply.WriteUInt32(call.Member == "AddIdleWatch" ? IdleWatch : ActiveWatch);
            call.Reply(reply);
            if (FiresAtOnce && call.Member == "AddUserActiveWatch") Fire(ActiveWatch);
            return true;
        }
    }
}
