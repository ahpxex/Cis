using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;

namespace Cis.Platform.Linux.Tests;

/// <summary>Global shortcuts through the portal's GlobalShortcuts (<see cref="LinuxGlobalShortcuts"/>), against a portal of the test's own.</summary>
public sealed class GlobalShortcutTests : IDisposable
{
    private static readonly MenuShortcut s_quickEntry = new(Key.Space, KeyModifiers.Control | KeyModifiers.Alt);

    private readonly PrivateBus _bus = new();

    public void Dispose() => _bus.Dispose();

    [Fact]
    public async Task Without_the_portals_interface_there_are_no_global_shortcuts()
    {
        _bus.Require();
        await using var session = await ShellSession.StartAsync(_bus);
        Assert.Null(await session.Ui.Run(() => session.Platform.GlobalShortcuts));
    }

    [Fact]
    public async Task A_shortcut_is_bound_in_a_session_of_its_own_and_its_presses_reach_the_app()
    {
        _bus.Require();
        await using var portal = await ShortcutsPortal.StartAsync(_bus);
        await using var session = await ShellSession.StartAsync(_bus);
        var shortcuts = (LinuxGlobalShortcuts)(await session.Ui.Run(() => session.Platform.GlobalShortcuts))!;
        Assert.Equal(LinuxApp.Id, portal.RegisteredAppId);

        var bound = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await session.Ui.Run(() => shortcuts.Bound += (_, trigger) => bound.TrySetResult(trigger));
        var presses = 0;
        var (registration, status) = await session.Ui.Run(() =>
        {
            var held = shortcuts.TryRegister(s_quickEntry, () => presses++, out var status, "Add a note");
            return (held, status);
        });
        Assert.Equal(GlobalShortcutStatus.Registered, status);
        Assert.NotNull(registration);
        Assert.Equal("Ctrl+Alt+Space", await bound.Task.Within());
        var binding = Assert.Single(portal.Bindings);
        Assert.Equal("CTRL+ALT+space", binding.Trigger);
        // What the desktop keeps the user's answer by, the same each run.
        Assert.Equal("shortcut-CTRL-ALT-space", binding.Id);
        Assert.Equal("Add a note", binding.Description);

        // The same shortcut again is the app's already.
        var again = await session.Ui.Run(() => (shortcuts.TryRegister(s_quickEntry, () => { }, out var second), second));
        Assert.Null(again.Item1);
        Assert.Equal(GlobalShortcutStatus.TakenByThisApp, again.second);

        portal.Activate(binding.Session, binding.Id, "token-of-the-press");
        await BusChecks.Until(() => session.Ui.Run(() => presses).Result == 1, "the press to reach the app");
        // Its token was kept for a window the app shows for it; with none to spend it on, it waits for one.
        Assert.Equal("token-of-the-press", await session.Ui.Run(() => session.Platform.KeptActivationToken));
        // A press of another session's shortcut isn't this one's.
        portal.Activate("/org/freedesktop/portal/desktop/session/1_1/other", binding.Id, null);
        await Waits.RoundTripAsync(portal.Connection, shortcuts.Connection);
        Assert.Equal(1, await session.Ui.Run(() => presses));

        await session.Ui.Run(registration!.Dispose);
        await BusChecks.Until(() => portal.ClosedSessions.Contains(binding.Session), "the session to close");
        portal.Activate(binding.Session, binding.Id, null);
        await Waits.RoundTripAsync(portal.Connection, shortcuts.Connection);
        Assert.Equal(1, await session.Ui.Run(() => presses));
        // Given up, it can be held again.
        var third = await session.Ui.Run(() => (shortcuts.TryRegister(s_quickEntry, () => { }, out var held) is not null, held));
        Assert.Equal(GlobalShortcutStatus.Registered, third.held);
    }

    /// <summary>
    /// GNOME's portal answers so for an app without a desktop entry (a development build), in an error name of the
    /// portals' own: the shortcuts are there all the same, and the desktop decides about each.
    /// </summary>
    [Fact]
    public async Task A_portal_that_finds_no_desktop_entry_of_the_app_still_binds_its_shortcuts()
    {
        _bus.Require();
        await using var portal = await ShortcutsPortal.StartAsync(_bus);
        portal.KnowsApp = false;
        await using var session = await ShellSession.StartAsync(_bus);
        var shortcuts = (LinuxGlobalShortcuts)(await session.Ui.Run(() => session.Platform.GlobalShortcuts))!;
        Assert.Null(portal.RegisteredAppId);
        var bound = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await session.Ui.Run(() => shortcuts.Bound += (_, trigger) => bound.TrySetResult(trigger));
        await session.Ui.Run(() => shortcuts.TryRegister(s_quickEntry, () => { }, out _));
        Assert.Equal("Ctrl+Alt+Space", await bound.Task.Within());
        // Without words of its own, the app's name.
        Assert.Equal(LinuxApp.Name, Assert.Single(portal.Bindings).Description);
    }

    [Fact]
    public async Task A_shortcut_the_user_refuses_ends_and_can_be_asked_for_again()
    {
        _bus.Require();
        await using var portal = await ShortcutsPortal.StartAsync(_bus);
        portal.RefuseBindings = true;
        await using var session = await ShellSession.StartAsync(_bus);
        var shortcuts = (LinuxGlobalShortcuts)(await session.Ui.Run(() => session.Platform.GlobalShortcuts))!;
        var bound = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await session.Ui.Run(() => shortcuts.Bound += (_, trigger) => bound.TrySetResult(trigger));
        var ended = 0;
        await session.Ui.Run(() => shortcuts.TryRegister(s_quickEntry, () => { }, out _)!.Ended += () => ended++);
        Assert.Null(await bound.Task.Within());
        Assert.Equal(1, await session.Ui.Run(() => ended));
        await BusChecks.Until(() => portal.ClosedSessions.Count == 1, "the session to close");

        portal.RefuseBindings = false;
        await session.Ui.Run(() =>
        {
            Assert.NotNull(shortcuts.TryRegister(s_quickEntry, () => { }, out var status));
            Assert.Equal(GlobalShortcutStatus.Registered, status);
        });
        await BusChecks.Until(() => portal.Bindings.Count == 1, "the shortcut to be bound");
        Assert.Equal(1, await session.Ui.Run(() => ended));
    }

    [Fact]
    public async Task A_binding_the_portal_leaves_unanswered_ends_as_the_portal_leaves_the_bus()
    {
        _bus.Require();
        var portal = await ShortcutsPortal.StartAsync(_bus);
        portal.AnswerBindings = false;
        await using var session = await ShellSession.StartAsync(_bus);
        var shortcuts = (LinuxGlobalShortcuts)(await session.Ui.Run(() => session.Platform.GlobalShortcuts))!;
        var bound = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await session.Ui.Run(() => shortcuts.Bound += (_, trigger) => bound.TrySetResult(trigger));
        var registration = await session.Ui.Run(() => shortcuts.TryRegister(s_quickEntry, () => { }, out _));
        await BusChecks.Until(() => portal.Bindings.Count == 1, "the shortcut to be asked for");
        Assert.False(bound.Task.IsCompleted);
        await portal.DisposeAsync();
        Assert.Null(await bound.Task.Within());
        await session.Ui.Run(registration!.Dispose);
    }

    [Fact]
    public async Task Stopping_closes_every_session()
    {
        _bus.Require();
        await using var portal = await ShortcutsPortal.StartAsync(_bus);
        await using var session = await ShellSession.StartAsync(_bus);
        var shortcuts = (LinuxGlobalShortcuts)(await session.Ui.Run(() => session.Platform.GlobalShortcuts))!;
        await session.Ui.Run(() =>
        {
            shortcuts.TryRegister(s_quickEntry, () => { }, out _);
            shortcuts.TryRegister(new MenuShortcut(Key.F5, KeyModifiers.None), () => { }, out _);
        });
        await BusChecks.Until(() => portal.Bindings.Count == 2, "both shortcuts to be bound");
        await session.StopAsync();
        await BusChecks.Until(() => portal.ClosedSessions.Count == 2, "the sessions to close");
    }

    [Fact]
    public void Shortcuts_are_triggers_of_the_xdg_shortcuts_format()
    {
        Assert.Equal("CTRL+ALT+space", LinuxGlobalShortcuts.TriggerOf(s_quickEntry));
        Assert.Equal("SHIFT+LOGO+k", LinuxGlobalShortcuts.TriggerOf(new MenuShortcut(Key.K, KeyModifiers.Meta | KeyModifiers.Shift)));
        Assert.Equal("F12", LinuxGlobalShortcuts.TriggerOf(new MenuShortcut(Key.F12, KeyModifiers.None)));
        Assert.Equal("CTRL+7", LinuxGlobalShortcuts.TriggerOf(new MenuShortcut(Key.Digit7, KeyModifiers.Control)));
        Assert.Equal("ALT+Page_Down", LinuxGlobalShortcuts.TriggerOf(new MenuShortcut(Key.PageDown, KeyModifiers.Alt)));
        Assert.Equal("CTRL+KP_Add", LinuxGlobalShortcuts.TriggerOf(new MenuShortcut(Key.NumpadAdd, KeyModifiers.Control)));
        Assert.Null(LinuxGlobalShortcuts.TriggerOf(new MenuShortcut(Key.Lang1, KeyModifiers.Control)));
        // Every key a global shortcut may have, but the IME's, has a keysym.
        foreach (var key in Enum.GetValues<Key>())
        {
            if (key is Key.Unidentified or (>= Key.ShiftLeft and <= Key.Fn) or Key.NumLock or Key.CapsLock or Key.Lang1 or Key.Lang2) continue;
            Assert.NotNull(LinuxGlobalShortcuts.KeysymOf(key));
        }
    }

    /// <summary>
    /// A desktop portal of the test's own with GlobalShortcuts (version 1) and the host registry: sessions as asked,
    /// shortcuts bound as preferred (or refused), presses sent as the test says.
    /// </summary>
    private sealed class ShortcutsPortal : IAsyncDisposable
    {
        private readonly List<IDisposable> _objects = [];
        private readonly List<(string Session, string Id, string Trigger, string Description)> _bindings = [];
        private readonly List<string> _closed = [];

        private ShortcutsPortal(DBusConnection connection) => Connection = connection;

        public DBusConnection Connection { get; }

        public string? RegisteredAppId { get; private set; }

        /// <summary>Whether the portal finds a desktop entry of the app's id, by which it registers it.</summary>
        public bool KnowsApp { get; set; } = true;

        public bool RefuseBindings { get; set; }

        /// <summary>Whether bindings are answered at all: when not, the request is taken and its response never comes.</summary>
        public bool AnswerBindings { get; set; } = true;

        public IReadOnlyList<(string Session, string Id, string Trigger, string Description)> Bindings
        {
            get
            {
                lock (_bindings) return [.. _bindings];
            }
        }

        public IReadOnlyList<string> ClosedSessions
        {
            get
            {
                lock (_closed) return [.. _closed];
            }
        }

        public static async Task<ShortcutsPortal> StartAsync(PrivateBus bus)
        {
            var portal = new ShortcutsPortal(await bus.ConnectAsync().Within());
            var shortcuts = new TestInterface(new DBusInterfaceInfo(PortalInterfaces.GlobalShortcuts,
                methods:
                [
                    new("CreateSession", [new("options", "a{sv}")], [new("handle", "o")]),
                    new("BindShortcuts", [new("session_handle", "o"), new("shortcuts", "a(sa{sv})"), new("parent_window", "s"), new("options", "a{sv}")], [new("handle", "o")]),
                ],
                properties: [new("version", "u")]), portal.Handle);
            shortcuts.Properties["version"] = DBusValue.UInt32(1);
            var registry = new TestInterface(new DBusInterfaceInfo(GlobalShortcutsPortal.RegistryInterface,
                methods: [new("Register", [new("app_id", "s"), new("options", "a{sv}")])]), call =>
                {
                    var reader = call.GetReader();
                    var appId = reader.ReadString();
                    if (!portal.KnowsApp)
                    {
                        call.ReplyError("org.freedesktop.portal.Error.Failed", $"Could not register app ID: App info not found for '{appId}'");
                        return true;
                    }
                    portal.RegisteredAppId = appId;
                    call.ReplyEmpty();
                    return true;
                });
            portal._objects.Add(portal.Connection.RegisterObject(PortalSettings.PortalPath, DBusObject.Of(shortcuts, registry)));
            portal._objects.Add(portal.Connection.RegisterObjectTree(PortalSettings.PortalPath + "/session", DBusObject.Of(new TestInterface(
                new DBusInterfaceInfo(GlobalShortcutsPortal.SessionInterface, methods: [new("Close")]), call =>
                {
                    lock (portal._closed) portal._closed.Add(call.Path);
                    call.ReplyEmpty();
                    return true;
                }))));
            Assert.Equal(DBusRequestNameReply.PrimaryOwner, await portal.Connection.RequestNameAsync(PortalSettings.PortalName).Within());
            return portal;
        }

        private bool Handle(DBusMethodCall call)
        {
            var sender = call.Sender!.TrimStart(':').Replace('.', '_');
            var reader = call.GetReader();
            switch (call.Member)
            {
                case "CreateSession":
                    {
                        var options = reader.ReadValue("a{sv}");
                        var handleToken = Option(options, "handle_token");
                        var sessionToken = Option(options, "session_handle_token");
                        var request = $"{PortalSettings.PortalPath}/request/{sender}/{handleToken}";
                        var reply = call.CreateReply("o");
                        reply.WriteObjectPath(request);
                        call.Reply(reply);
                        Respond(request, 0, ("session_handle", DBusValue.String($"{PortalSettings.PortalPath}/session/{sender}/{sessionToken}")));
                        return true;
                    }
                case "BindShortcuts":
                    {
                        var session = reader.ReadObjectPath();
                        var shortcuts = reader.ReadValue("a(sa{sv})");
                        _ = reader.ReadString();
                        var options = reader.ReadValue("a{sv}");
                        var request = $"{PortalSettings.PortalPath}/request/{sender}/{Option(options, "handle_token")}";
                        var reply = call.CreateReply("o");
                        reply.WriteObjectPath(request);
                        call.Reply(reply);
                        if (RefuseBindings)
                        {
                            Respond(request, (uint)PortalResponseCode.Cancelled);
                            return true;
                        }
                        var id = shortcuts[0][0].AsString();
                        var trigger = Option(shortcuts[0][1], "preferred_trigger");
                        lock (_bindings) _bindings.Add((session, id, trigger, Option(shortcuts[0][1], "description")));
                        if (!AnswerBindings) return true;
                        var described = DBusValue.Array("(sa{sv})", DBusValue.Struct(DBusValue.String(id),
                            DBusValue.Dictionary(new KeyValuePair<string, DBusValue>("trigger_description", DBusValue.String("Ctrl+Alt+Space")))));
                        Respond(request, 0, ("shortcuts", described));
                        return true;
                    }
                default:
                    return false;
            }
        }

        private static string Option(DBusValue options, string name) =>
            options.TryGetValue(name, out var value) ? value.AsVariant().AsString() : throw new InvalidOperationException($"No {name} given.");

        private void Respond(string request, uint code, params (string Name, DBusValue Value)[] results)
        {
            var signal = DBusMessageWriter.Signal(request, PortalRequest.RequestInterface, "Response", "ua{sv}");
            signal.WriteUInt32(code);
            signal.BeginArray();
            foreach (var (name, value) in results)
            {
                signal.BeginDictEntry();
                signal.WriteString(name);
                signal.WriteVariant(value);
                signal.EndDictEntry();
            }
            signal.EndArray();
            Connection.Send(signal);
        }

        /// <summary>Signals a press of <paramref name="id"/> in <paramref name="session"/>, with an activation token if given.</summary>
        public void Activate(string session, string id, string? token)
        {
            var signal = DBusMessageWriter.Signal(PortalSettings.PortalPath, PortalInterfaces.GlobalShortcuts, "Activated", "osta{sv}");
            signal.WriteObjectPath(session);
            signal.WriteString(id);
            signal.WriteUInt64(0);
            signal.BeginArray();
            if (token is not null)
            {
                signal.BeginDictEntry();
                signal.WriteString("activation_token");
                signal.WriteVariant(DBusValue.String(token));
                signal.EndDictEntry();
            }
            signal.EndArray();
            Connection.Send(signal);
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var registered in _objects) registered.Dispose();
            Connection.Dispose();
            await Task.CompletedTask;
        }
    }
}
