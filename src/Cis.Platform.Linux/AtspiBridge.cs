using Cis.Interop.Linux;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>Whether the application serves its accessibility tree (<see cref="AtspiBridge.ModeVariable"/>).</summary>
internal enum AtspiMode
{
    /// <summary>When the desktop says assistive technology wants it (<c>org.a11y.Status</c>), as Qt does.</summary>
    Auto,

    /// <summary>Always, wherever the accessibility bus is.</summary>
    On,

    /// <summary>Never.</summary>
    Off,
}

/// <summary>
/// Serves the application's windows and their accessibility trees over AT-SPI2, the D-Bus protocol Orca and other
/// assistive technology read Linux applications through: the application's root, a frame for each window and an object
/// for each node assistive technology meets, with the interfaces its role has (Accessible, Component, Action, Text,
/// EditableText, Value, Selection, Table, TableCell, Hypertext, Hyperlink), and the events that tell what changed.
/// </summary>
/// <remarks>
/// <para>
/// Lifetime. The accessibility bus is a bus of its own, which <c>at-spi-bus-launcher</c> (<c>org.a11y.Bus</c> on the
/// session bus) starts and says the address of; its <c>org.a11y.Status</c> says whether assistive technology wants
/// applications there (<c>IsEnabled</c>, <c>ScreenReaderEnabled</c>, which a screen reader sets as it starts). The
/// bridge follows both: it connects to the accessibility bus, exports its objects and embeds the application in the
/// registry's desktop when they say so, and lets go of it all when they no longer do, when the launcher goes or the bus
/// drops it. It never starts the launcher to ask. <see cref="ModeVariable"/> overrides the status: <c>on</c> serves
/// whatever the status says (for tools that read the bus without setting it), <c>off</c> never.
/// </para>
/// <para>
/// Cost. Until assistive technology reads a window's tree, the bridge reads nothing of it, so the handler makes no
/// nodes and tells no changes (the tree's contract). Objects are made for the nodes assistive technology meets (in a
/// reply or an event) and forgotten when they die. An event is sent only when a listener registered with the registry
/// wants it (<c>GetRegisteredEvents</c>, <c>EventListenerRegistered</c>), so a screen reader that ignores bounds isn't
/// sent a bounds change for each frame a scroll moves things.
/// </para>
/// <para>
/// Threads. Everything runs on the UI thread: the accessibility bus delivers its calls there, so a call reads the
/// tree and carries out an action as the handler's own code does. A call about an object that is gone (its node died,
/// its window closed, the application failed) is answered with <see cref="Atspi.DefunctError"/>; numbers assistive
/// technology sends (indices, offsets, coordinate types) are checked. A bug in the handler that throws while a call is
/// answered is answered as a plain failure, its message kept from the caller, and goes on to fail the application.
/// </para>
/// <para>
/// Coordinates. A Wayland client doesn't know where its windows are on the screen. As GTK 4 does there, extents asked
/// for in screen coordinates are given in the window's (the window's frame at 0, 0), which keeps what assistive
/// technology does with them (comparing them, finding an object at a point it was given) consistent; parent
/// coordinates are relative to the object's parent. All are in logical units, the window's coordinates.
/// </para>
/// </remarks>
internal sealed partial class AtspiBridge
{
    /// <summary>The environment variable that overrides the desktop's status: <c>on</c> or <c>off</c>.</summary>
    public const string ModeVariable = "CIS_ACCESSIBILITY";

    private readonly DBusConnection _sessionBus;
    private readonly IAtspiApplication _app;
    private readonly Dispatcher _dispatcher;
    private readonly SynchronizationContext _context;
    private readonly Action<string, Exception> _log;
    private readonly AtspiMode _mode;
    private readonly List<IDisposable> _statusWatches = [];
    private readonly List<IDisposable> _busRegistrations = [];
    private readonly List<Listener> _listeners = [];

    private bool _started;
    private bool _stopped;
    private bool _isEnabled;
    private bool _screenReaderEnabled;
    private int _statusReads;
    // Bumped whenever the bridge starts serving or stops: what an earlier start awaits is dropped once it moved on.
    private int _generation;
    private bool _connecting;
    private DBusConnection? _bus;
    private bool _embedded;
    private string? _desktopName;
    private string? _desktopPath;
    // When the registry can't say which events are listened for, every event is sent.
    private bool _allEvents;

    public AtspiBridge(DBusConnection sessionBus, IAtspiApplication app, Dispatcher dispatcher, Action<string, Exception> log, AtspiMode mode)
    {
        _sessionBus = sessionBus;
        _app = app;
        _dispatcher = dispatcher;
        _context = new DispatcherSynchronizationContext(dispatcher);
        _log = log;
        _mode = mode;
        _root = new AtspiRootObject();
        _tree = new ObjectTree(this);
        _interfaces = new Interfaces(this);
    }

    /// <summary>The mode <see cref="ModeVariable"/> asks for: <see cref="AtspiMode.Auto"/> when it is unset or says neither.</summary>
    public static AtspiMode ModeFromEnvironment()
    {
        var value = Environment.GetEnvironmentVariable(ModeVariable);
        if (string.Equals(value, "on", StringComparison.OrdinalIgnoreCase)) return AtspiMode.On;
        if (string.Equals(value, "off", StringComparison.OrdinalIgnoreCase)) return AtspiMode.Off;
        return AtspiMode.Auto;
    }

    /// <summary>Whether the application is embedded in the registry's desktop, its objects read.</summary>
    public bool IsServing => _embedded;

    /// <summary>The accessibility bus while the bridge is connected to it.</summary>
    internal DBusConnection? Bus => _bus;

    /// <summary>Starts following the desktop's status (or serving at once, or never, as the mode says). On the UI thread.</summary>
    public void Start()
    {
        _dispatcher.VerifyAccess();
        if (_started || _stopped) return;
        _started = true;
        switch (_mode)
        {
            case AtspiMode.On:
                _isEnabled = true;
                Update();
                break;
            case AtspiMode.Auto:
                _ = _dispatcher.Observe(WatchStatusAsync());
                break;
        }
    }

    /// <summary>Stops serving and following the status for good: the registry forgets the application.</summary>
    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        StopServing();
        foreach (var watch in _statusWatches) watch.Dispose();
        _statusWatches.Clear();
    }

    // ---- the desktop's status ---------------------------------------------------------------------------------

    private async Task WatchStatusAsync()
    {
        try
        {
            var owner = new DBusMatchRule
            {
                Sender = DBusConnection.BusName,
                Interface = DBusConnection.BusInterface,
                Member = "NameOwnerChanged",
                Args = { [0] = Atspi.BusName },
            };
            Keep(await _sessionBus.AddMatchAsync(owner, OnLauncherOwnerChanged).ConfigureAwait(true));
            var status = new DBusMatchRule
            {
                Sender = Atspi.BusName,
                Path = Atspi.BusPath,
                Interface = DBusConnection.PropertiesInterface,
                Member = "PropertiesChanged",
                Args = { [0] = Atspi.StatusInterface },
            };
            Keep(await _sessionBus.AddMatchAsync(status, OnStatusChanged).ConfigureAwait(true));
            if (_stopped) return;
            await ReadStatusAsync().ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            if (!_stopped) _log("Whether assistive technology wants the application can't be read, so it isn't served", e);
        }

        void Keep(IDisposable watch)
        {
            if (_stopped) watch.Dispose();
            else _statusWatches.Add(watch);
        }
    }

    /// <summary>Reads <c>org.a11y.Status</c> without starting the launcher: none running means nobody wants the bus.</summary>
    private async Task ReadStatusAsync()
    {
        var read = ++_statusReads;
        var call = DBusMessageWriter.MethodCall(Atspi.BusName, Atspi.BusPath, DBusConnection.PropertiesInterface, "GetAll", "s");
        call.Flags |= DBusMessageFlags.NoAutoStart;
        call.WriteString(Atspi.StatusInterface);
        (bool Enabled, bool ScreenReader) status;
        try
        {
            status = await _sessionBus.CallAsync(call, ReadStatus).ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            // No launcher (none running is the usual way of saying nobody wants the bus), or one that can't answer.
            if (e.ErrorName is not (DBusErrors.ServiceUnknown or DBusErrors.NameHasNoOwner) && !_stopped)
            {
                _log("Whether assistive technology wants the application can't be read, so it isn't served", e);
            }
            status = (false, false);
        }
        // An answer overtaken by a later read is stale.
        if (_stopped || read != _statusReads) return;
        _isEnabled = status.Enabled;
        _screenReaderEnabled = status.ScreenReader;
        Update();
    }

    private static (bool Enabled, bool ScreenReader) ReadStatus(DBusMessage reply)
    {
        reply.ExpectSignature("a{sv}");
        var reader = reply.GetReader();
        bool enabled = false, screenReader = false;
        var end = reader.BeginArray(DBusType.DictEntry);
        while (reader.HasNext(end))
        {
            reader.BeginDictEntry();
            var name = reader.ReadString();
            var value = reader.ReadVariant();
            if (value.Type != DBusType.Boolean) continue;
            if (name == "IsEnabled") enabled = value.AsBoolean();
            else if (name == "ScreenReaderEnabled") screenReader = value.AsBoolean();
        }
        return (enabled, screenReader);
    }

    private void OnLauncherOwnerChanged(DBusMessage signal)
    {
        if (_stopped || !signal.HasSignature("sss")) return;
        var reader = signal.GetReader();
        if (reader.ReadString() != Atspi.BusName) return;
        _ = reader.ReadString();
        if (reader.ReadString().Length == 0)
        {
            // The launcher went, and the bus with it.
            _statusReads++;
            _isEnabled = _screenReaderEnabled = false;
            Update();
            return;
        }
        _ = _dispatcher.Observe(ReadStatusAsync());
    }

    private void OnStatusChanged(DBusMessage signal)
    {
        if (_stopped || !signal.HasSignature("sa{sv}as")) return;
        var reader = signal.GetReader();
        if (reader.ReadString() != Atspi.StatusInterface) return;
        var changed = false;
        var end = reader.BeginArray(DBusType.DictEntry);
        while (reader.HasNext(end))
        {
            reader.BeginDictEntry();
            var name = reader.ReadString();
            var value = reader.ReadVariant();
            if (value.Type != DBusType.Boolean) continue;
            if (name == "IsEnabled") _isEnabled = value.AsBoolean();
            else if (name == "ScreenReaderEnabled") _screenReaderEnabled = value.AsBoolean();
            else continue;
            changed = true;
        }
        var invalidated = false;
        end = reader.BeginArray(DBusType.String);
        while (reader.HasNext(end))
        {
            if (reader.ReadString() is "IsEnabled" or "ScreenReaderEnabled") invalidated = true;
        }
        if (invalidated)
        {
            _ = _dispatcher.Observe(ReadStatusAsync());
            return;
        }
        if (!changed) return;
        // What the signal says is newer than any read still on its way.
        _statusReads++;
        Update();
    }

    // ---- serving ----------------------------------------------------------------------------------------------

    /// <summary>Starts or stops serving as the status now says.</summary>
    private void Update()
    {
        if (_stopped) return;
        var wanted = (_isEnabled || _screenReaderEnabled) && _app.IsRunning;
        if (wanted && _bus is null && !_connecting)
        {
            _ = _dispatcher.Observe(StartServingAsync(++_generation));
        }
        else if (!wanted && (_bus is not null || _connecting))
        {
            StopServing();
        }
    }

    private async Task StartServingAsync(int generation)
    {
        _connecting = true;
        DBusConnection? bus = null;
        try
        {
            var address = Environment.GetEnvironmentVariable(Atspi.BusAddressVariable);
            if (string.IsNullOrEmpty(address))
            {
                var call = DBusMessageWriter.MethodCall(Atspi.BusName, Atspi.BusPath, Atspi.BusInterface, "GetAddress");
                address = await _sessionBus.CallAsync(call, static reply =>
                {
                    reply.ExpectSignature("s");
                    return reply.GetReader().ReadString();
                }).ConfigureAwait(true);
            }
            if (generation != _generation) return;
            bus = await DBusConnection.ConnectAsync(address, new DBusConnectionOptions { Context = _context }).ConfigureAwait(true);
            if (generation != _generation) return;
            _bus = bus;
            bus = null;
            _connecting = false;
            _bus.Disconnected += OnBusDisconnected;
            _busRegistrations.Add(_bus.RegisterObjectTree(Atspi.ObjectsPath, _tree));
            _busRegistrations.Add(_bus.RegisterObject(Atspi.CachePath, DBusObject.Of(_interfaces.Cache)));
            await WatchRegistryAsync(_bus, generation).ConfigureAwait(true);
            if (generation != _generation) return;
            await EmbedAsync(generation).ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            if (generation != _generation) return;
            _log("The application can't be served to assistive technology", e);
            StopServing();
        }
        finally
        {
            bus?.Dispose();
            if (generation == _generation) _connecting = false;
        }
    }

    /// <summary>Follows the registry: the events listened for, and the registry starting again (which forgets the application).</summary>
    private async Task WatchRegistryAsync(DBusConnection bus, int generation)
    {
        var registered = new DBusMatchRule
        {
            Sender = Atspi.RegistryName,
            Path = Atspi.RegistryPath,
            Interface = Atspi.RegistryInterface,
            Member = "EventListenerRegistered",
        };
        Keep(await bus.AddMatchAsync(registered, OnListenerRegistered).ConfigureAwait(true));
        var deregistered = new DBusMatchRule
        {
            Sender = Atspi.RegistryName,
            Path = Atspi.RegistryPath,
            Interface = Atspi.RegistryInterface,
            Member = "EventListenerDeregistered",
        };
        Keep(await bus.AddMatchAsync(deregistered, OnListenerDeregistered).ConfigureAwait(true));
        var owner = new DBusMatchRule
        {
            Sender = DBusConnection.BusName,
            Interface = DBusConnection.BusInterface,
            Member = "NameOwnerChanged",
            Args = { [0] = Atspi.RegistryName },
        };
        Keep(await bus.AddMatchAsync(owner, OnRegistryOwnerChanged).ConfigureAwait(true));

        void Keep(IDisposable match)
        {
            if (generation != _generation) match.Dispose();
            else _busRegistrations.Add(match);
        }
    }

    /// <summary>Reads the events listened for, then embeds the application's root in the registry's desktop.</summary>
    private async Task EmbedAsync(int generation)
    {
        var bus = _bus!;
        var events = DBusMessageWriter.MethodCall(Atspi.RegistryName, Atspi.RegistryPath, Atspi.RegistryInterface, "GetRegisteredEvents");
        List<(string Bus, string Event)>? listeners;
        try
        {
            listeners = await bus.CallAsync(events, ReadListeners).ConfigureAwait(true);
        }
        catch (DBusException e) when (e.ErrorName is DBusErrors.UnknownMethod or DBusErrors.InvalidArgs)
        {
            // A registry that can't say: every event goes out.
            listeners = null;
        }
        if (generation != _generation) return;
        _listeners.Clear();
        _allEvents = listeners is null;
        if (listeners is not null)
        {
            foreach (var (name, @event) in listeners) _listeners.Add(Listener.Parse(name, @event));
        }
        var embed = DBusMessageWriter.MethodCall(Atspi.RegistryName, Atspi.RootPath, Atspi.SocketInterface, "Embed", "(so)");
        embed.BeginStruct();
        embed.WriteString(bus.UniqueName!);
        embed.WriteObjectPath(Atspi.RootPath);
        embed.EndStruct();
        var desktop = await bus.CallAsync(embed, static reply =>
        {
            reply.ExpectSignature("(so)");
            var reader = reply.GetReader();
            reader.BeginStruct();
            return (Name: reader.ReadString(), Path: reader.ReadObjectPath());
        }).ConfigureAwait(true);
        if (generation != _generation) return;
        _desktopName = desktop.Name;
        _desktopPath = desktop.Path;
        _embedded = true;
    }

    /// <summary>The registry's <c>(bus name, event)</c> pairs; later registries add more fields to each, which are skipped.</summary>
    private static List<(string Bus, string Event)> ReadListeners(DBusMessage reply)
    {
        var signature = reply.Signature;
        if (!signature.StartsWith("a(ss", StringComparison.Ordinal)) throw new InvalidDBusMessageException($"The registered events came as \"{signature}\".");
        var all = reply.GetReader().ReadValue(signature);
        var listeners = new List<(string, string)>(all.Count);
        for (var i = 0; i < all.Count; i++)
        {
            var entry = all[i];
            listeners.Add((entry[0].AsString(), entry[1].AsString()));
        }
        return listeners;
    }

    private void OnListenerRegistered(DBusMessage signal)
    {
        if (_bus is null || !signal.Signature.StartsWith("ss", StringComparison.Ordinal)) return;
        var reader = signal.GetReader();
        var name = reader.ReadString();
        _listeners.Add(Listener.Parse(name, reader.ReadString()));
    }

    private void OnListenerDeregistered(DBusMessage signal)
    {
        if (_bus is null || !signal.Signature.StartsWith("ss", StringComparison.Ordinal)) return;
        var reader = signal.GetReader();
        var name = reader.ReadString();
        var @event = reader.ReadString();
        for (var i = 0; i < _listeners.Count; i++)
        {
            if (_listeners[i].Bus != name || _listeners[i].Event != @event) continue;
            _listeners.RemoveAt(i);
            return;
        }
    }

    private void OnRegistryOwnerChanged(DBusMessage signal)
    {
        if (_bus is null || !signal.HasSignature("sss")) return;
        var reader = signal.GetReader();
        if (reader.ReadString() != Atspi.RegistryName) return;
        _ = reader.ReadString();
        var owner = reader.ReadString();
        // The registry that knew the application and its listeners is gone; one starting again knows neither.
        _embedded = false;
        _listeners.Clear();
        _allEvents = false;
        if (owner.Length > 0) _ = _dispatcher.Observe(ReembedAsync(_generation));
    }

    private async Task ReembedAsync(int generation)
    {
        try
        {
            await EmbedAsync(generation).ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            if (generation != _generation) return;
            _log("The application can't be served to the accessibility registry that started again", e);
            StopServing();
        }
    }

    private void OnBusDisconnected(DBusException reason)
    {
        if (_stopped || _bus is null) return;
        _log("The accessibility bus dropped the application", reason);
        // Served again when the status next says so (the launcher starting again, a screen reader starting).
        StopServing();
    }

    /// <summary>Leaves the registry's desktop, closes the accessibility bus and forgets every object.</summary>
    private void StopServing()
    {
        _generation++;
        _connecting = false;
        var bus = _bus;
        _bus = null;
        foreach (var registration in _busRegistrations) registration.Dispose();
        _busRegistrations.Clear();
        if (bus is not null)
        {
            bus.Disconnected -= OnBusDisconnected;
            if (_embedded && bus.IsConnected && bus.UniqueName is { } name)
            {
                var unembed = DBusMessageWriter.MethodCall(Atspi.RegistryName, Atspi.RootPath, Atspi.SocketInterface, "Unembed", "(so)");
                unembed.BeginStruct();
                unembed.WriteString(name);
                unembed.WriteObjectPath(Atspi.RootPath);
                unembed.EndStruct();
                bus.TrySend(unembed);
            }
            bus.Dispose();
        }
        _embedded = false;
        _desktopName = _desktopPath = null;
        _listeners.Clear();
        _allEvents = false;
        ForgetObjects();
    }

    // ---- events -----------------------------------------------------------------------------------------------

    /// <summary>
    /// A listener the registry knows of: an event name as assistive technology registered it (<c>object:state-changed:focused</c>,
    /// <c>window:</c>), split into its category, type and detail, each lower-cased without dashes and underscores (both
    /// spellings, <c>state-changed</c> and <c>StateChanged</c>, are in use), empty for any.
    /// </summary>
    internal readonly record struct Listener(string Bus, string Event, string Category, string Type, string Detail)
    {
        public static Listener Parse(string bus, string @event)
        {
            var parts = @event.Split(':', 4);
            return new Listener(bus, @event, Normalize(parts, 0), Normalize(parts, 1), Normalize(parts, 2));
        }

        private static string Normalize(string[] parts, int index)
        {
            if (index >= parts.Length) return "";
            var part = parts[index];
            var buffer = part.Length <= 128 ? stackalloc char[part.Length] : new char[part.Length];
            var length = 0;
            foreach (var c in part)
            {
                if (c is '-' or '_') continue;
                buffer[length++] = char.ToLowerInvariant(c);
            }
            return new string(buffer[..length]);
        }

        /// <summary>Whether the listener wants the event (each name already in the normalized spelling).</summary>
        public bool Wants(string category, string type, string detail) =>
            (Category.Length == 0 || Category == category) && (Type.Length == 0 || Type == type) && (Detail.Length == 0 || Detail == detail);
    }

    /// <summary>Whether a listener wants the event, its names in the normalized spelling (<see cref="Listener"/>).</summary>
    internal bool Wants(string category, string type, string detail = "")
    {
        if (!_embedded) return false;
        if (_allEvents) return true;
        foreach (var listener in _listeners)
        {
            if (listener.Wants(category, type, detail)) return true;
        }
        return false;
    }
}
