using System.Runtime.InteropServices;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The connection to the Wayland compositor and the globals the platform binds on it: what every window needs
/// (<c>wl_compositor</c>, <c>wl_shm</c>, <c>xdg_wm_base</c>), and the optional ones a window uses where the compositor
/// offers them, each at the highest version both sides know.
/// </summary>
/// <remarks>
/// Made on the thread that becomes the UI thread, and used only there, except the display (libwayland is thread-safe
/// for requests and for reading with the prepare-read protocol) and <see cref="Shm"/>, which render threads make their
/// buffers with (through a wrapper of their own queue).
/// </remarks>
internal sealed unsafe class WaylandConnection : IDisposable, WlRegistry.IEvents, XdgWmBase.IEvents, WlOutput.IEvents
{
    private readonly nint _registry;
    private readonly List<Output> _outputs = [];
    private readonly List<WaylandSeat> _seats = [];
    private LinuxPlatform? _platform;

    private WaylandConnection(nint display)
    {
        Display = display;
        _registry = WlDisplay.GetRegistry(display);
        WlRegistry.Listen(_registry, this);
    }

    /// <summary>The <c>wl_display</c>.</summary>
    public nint Display { get; }

    public nint Compositor { get; private set; }
    public uint CompositorVersion { get; private set; }
    public nint Subcompositor { get; private set; }
    public nint Shm { get; private set; }
    public nint WmBase { get; private set; }
    public uint WmBaseVersion { get; private set; }
    public nint DecorationManager { get; private set; }
    public nint Viewporter { get; private set; }
    public nint FractionalScaleManager { get; private set; }
    public nint CursorShapeManager { get; private set; }
    public nint TextInputManager { get; private set; }
    public nint DataDeviceManager { get; private set; }
    public uint DataDeviceManagerVersion { get; private set; }
    public nint PrimarySelectionManager { get; private set; }
    public nint Activation { get; private set; }
    public nint PointerGestures { get; private set; }
    public uint PointerGesturesVersion { get; private set; }
    public nint TabletManager { get; private set; }
    public nint PointerConstraints { get; private set; }
    public nint RelativePointerManager { get; private set; }
    public nint AlphaModifier { get; private set; }
    public nint IdleInhibitManager { get; private set; }

    /// <summary>The compositor's <c>ext_idle_notifier_v1</c>, which tells how long no input came; 0 without one.</summary>
    public nint IdleNotifier { get; private set; }

    public uint IdleNotifierVersion { get; private set; }
    public nint Exporter { get; private set; }
    public nint DialogManager { get; private set; }
    public nint SystemBell { get; private set; }
    public nint ToplevelIconManager { get; private set; }

    /// <summary>The seats: sets of input devices, each with its own keyboard focus.</summary>
    public IReadOnlyList<WaylandSeat> Seats => _seats;

    /// <summary>
    /// Connects to the compositor <c>WAYLAND_DISPLAY</c> names (or <c>wayland-0</c>), and binds its globals.
    /// </summary>
    /// <exception cref="PlatformNotSupportedException">No compositor to connect to, or one without what windows need.</exception>
    public static WaylandConnection Connect()
    {
        var display = WaylandClient.wl_display_connect(null);
        if (display == 0)
        {
            var name = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
            throw new PlatformNotSupportedException(
                name is null
                    ? "Cis runs on Wayland, and there is no Wayland compositor to connect to (WAYLAND_DISPLAY isn't set): start the app in a Wayland session."
                    : $"Cis couldn't connect to the Wayland compositor \"{name}\": {Libc.Describe(Marshal.GetLastSystemError())}.");
        }
        var connection = new WaylandConnection(display);
        try
        {
            // The globals, then what the bound ones tell at once (outputs, seats' capabilities).
            connection.Roundtrip();
            connection.Roundtrip();
            if (connection.Compositor == 0 || connection.Shm == 0 || connection.WmBase == 0)
            {
                throw new PlatformNotSupportedException(
                    "The Wayland compositor lacks what windows need (wl_compositor version 4, wl_shm and xdg_wm_base).");
            }
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Starts telling <paramref name="platform"/> of what changes, on the UI thread.</summary>
    public void Start(LinuxPlatform platform) => _platform = platform;

    /// <summary>The platform the connection serves, once started.</summary>
    public LinuxPlatform Platform => _platform ?? throw new InvalidOperationException("The connection serves no platform yet.");

    /// <summary>The clipboard, the seats' selection.</summary>
    public WaylandClipboard Clipboard => _clipboard ??= new WaylandClipboard(this);

    private WaylandClipboard? _clipboard;

    /// <summary>The primary selection, the seats' (<c>zwp_primary_selection_device_v1</c>); null where the compositor has none.</summary>
    public WaylandPrimarySelection? PrimarySelection =>
        PrimarySelectionManager == 0 ? null : _primarySelection ??= new WaylandPrimarySelection(this);

    private WaylandPrimarySelection? _primarySelection;

    /// <summary>How held keys repeat on the first seat with a keyboard (<see cref="WaylandSeat.KeyRepeat"/>); null without one.</summary>
    public (TimeSpan Delay, TimeSpan? Interval)? KeyRepeat
    {
        get
        {
            foreach (var seat in _seats)
            {
                if (seat.HasKeyboardDevice) return seat.KeyRepeat;
            }
            return null;
        }
    }

    /// <summary>
    /// The seat the clipboard is read and set through: the one with the keyboard on one of the app's windows, else the
    /// first that has a data device.
    /// </summary>
    public WaylandSeat? ClipboardSeat
    {
        get
        {
            WaylandSeat? first = null;
            foreach (var seat in _seats)
            {
                if (seat.DataDevice == 0) continue;
                if (seat.HasKeyboard) return seat;
                first ??= seat;
            }
            return first;
        }
    }

    /// <summary>
    /// The keymap automation's keys are found and typed in (<see cref="IViewInput.SendKey"/>): the keyboard's that is
    /// on <paramref name="view"/>, else any seat's, else the default keymap's where no seat has a keyboard (a
    /// compositor without input devices); null where libxkbcommon has no keymap data at all.
    /// </summary>
    public XkbKeyboard? KeyboardFor(LinuxView view)
    {
        XkbKeyboard? any = null;
        foreach (var seat in _seats)
        {
            if (seat.Keyboard is not { } keyboard) continue;
            if (seat.HasKeyboardOn(view)) return keyboard;
            any ??= keyboard;
        }
        if (any is not null) return any;
        if (_defaultKeyboard is null)
        {
            if (_xkbContext == 0) _xkbContext = Xkb.xkb_context_new(0);
            if (_xkbContext != 0) _defaultKeyboard = XkbKeyboard.FromDefaults(_xkbContext);
        }
        return _defaultKeyboard;
    }

    private XkbKeyboard? _defaultKeyboard;
    private nint _xkbContext;

    /// <summary>A view's pointer shape or scale changed: the seats whose pointer is on it show it.</summary>
    public void OnCursorChanged(LinuxView view)
    {
        foreach (var seat in _seats) seat.OnCursorChanged(view);
    }

    private WaylandCursorTheme? _cursorTheme;

    /// <summary>The user's pointer theme, which shows shapes where the compositor has no <c>cursor-shape-v1</c>; loaded at first use.</summary>
    public WaylandCursorTheme CursorTheme => _cursorTheme ??= new WaylandCursorTheme(this);

    /// <summary>The desktop named a pointer theme or size (null where it says nothing): pointers shown from the theme show again.</summary>
    public void ConfigureCursorTheme(string? name, int? size)
    {
        if (!CursorTheme.Configure(name, size)) return;
        foreach (var seat in _seats) seat.OnCursorThemeChanged();
    }

    /// <summary>A dialog of a view came up, which takes the window's input: the seats cancel the fingers on it.</summary>
    public void CancelTouches(LinuxView view)
    {
        foreach (var seat in _seats) seat.CancelTouchesOn(view);
    }

    /// <summary>A view is closing: the seats stop sending it input.</summary>
    public void OnViewClosing(LinuxView view)
    {
        foreach (var seat in _seats) seat.OnViewClosing(view);
    }

    /// <summary>Sends what was asked and waits until the compositor handled it, dispatching what comes meanwhile.</summary>
    public void Roundtrip()
    {
        if (WaylandClient.wl_display_roundtrip(Display) < 0) throw DescribeError();
        WaylandProxies.ThrowIfDispatchFailed();
    }

    /// <summary>Why the connection broke: the compositor's protocol error when it sent one, else the system's error.</summary>
    public Exception DescribeError()
    {
        var errno = WaylandClient.wl_display_get_error(Display);
        if (errno == 71)
        {
            WlInterface* iface;
            uint id;
            var code = WaylandClient.wl_display_get_protocol_error(Display, &iface, &id);
            var name = iface is null ? "an object" : WaylandProxies.String(iface->Name);
            return new InvalidOperationException($"The Wayland compositor ended the connection over a protocol error: {name} {id}, error {code}.");
        }
        return new InvalidOperationException(errno == 0
            ? "The connection to the Wayland compositor broke."
            : $"The connection to the Wayland compositor broke: {Libc.Describe(errno)}.");
    }

    /// <summary>
    /// The outputs (monitors) as screens: their size in logical units and their scale. Made once for the outputs as
    /// they are, and again only after they change (an app's layout reads them as it places its popups).
    /// </summary>
    public IReadOnlyList<Screen> Screens => _screens ??= ReadScreens();

    // The screens as last read, until the outputs change.
    private IReadOnlyList<Screen>? _screens;

    private Screen[] ReadScreens()
    {
        var screens = new Screen[_outputs.Count];
        for (var i = 0; i < _outputs.Count; i++) screens[i] = ScreenOf(i);
        return screens;
    }

    /// <summary>
    /// The screen of the first output, in the order the compositor announced them, that a surface is on
    /// (<c>wl_surface.enter</c>); null for none. Wayland doesn't say how much of a surface is on each.
    /// </summary>
    public Screen? ScreenOf(IReadOnlyCollection<nint> outputs)
    {
        for (var i = 0; i < _outputs.Count; i++)
        {
            if (outputs.Contains(_outputs[i].Proxy)) return Screens[i];
        }
        return null;
    }

    private Screen ScreenOf(int index)
    {
        var output = _outputs[index];
        var scale = Math.Max(1, output.Scale);
        var bounds = new Rect(output.X, output.Y, output.Width / (float)scale, output.Height / (float)scale);
        return new Screen(output.Name ?? output.Global.ToString(System.Globalization.CultureInfo.InvariantCulture),
            output.Description ?? output.Name ?? "Display", bounds, bounds, scale, output.Refresh / 1000.0, index == 0);
    }

    /// <summary>The highest integer scale of the outputs a surface is on (<c>wl_surface.enter</c>), 1 for none.</summary>
    public int ScaleOf(IReadOnlyCollection<nint> outputs)
    {
        var scale = 0;
        foreach (var output in _outputs)
        {
            if (outputs.Contains(output.Proxy)) scale = Math.Max(scale, output.Scale);
        }
        return Math.Max(1, scale);
    }

    /// <summary>The refresh interval of the fastest output, 60 Hz when none says.</summary>
    public TimeSpan RefreshInterval
    {
        get
        {
            var fastest = 0;
            foreach (var output in _outputs) fastest = Math.Max(fastest, output.Refresh);
            return TimeSpan.FromSeconds(1000.0 / (fastest > 0 ? fastest : 60000));
        }
    }

    // ---- registry ------------------------------------------------------------------------------------------

    void WlRegistry.IEvents.Global(nint proxy, uint name, string? @interface, uint versionValue)
    {
        var version = versionValue;
        switch (@interface)
        {
            case "wl_compositor" when version >= 4:
                CompositorVersion = Math.Min(version, WlCompositor.Version);
                Compositor = Bind(name, WlCompositor.Interface, CompositorVersion);
                break;
            case "wl_subcompositor":
                Subcompositor = Bind(name, WlSubcompositor.Interface, 1);
                break;
            case "wl_shm":
                Shm = Bind(name, WlShm.Interface, 1);
                break;
            case "xdg_wm_base":
                WmBaseVersion = Math.Min(version, XdgWmBase.Version);
                WmBase = Bind(name, XdgWmBase.Interface, WmBaseVersion);
                XdgWmBase.Listen(WmBase, this);
                break;
            case "wl_seat":
                var seatVersion = Math.Min(version, WlSeat.Version);
                _seats.Add(new WaylandSeat(this, Bind(name, WlSeat.Interface, seatVersion), name, seatVersion));
                break;
            case "wl_output":
                var output = new Output { Global = name, Proxy = Bind(name, WlOutput.Interface, Math.Min(version, WlOutput.Version)) };
                _outputs.Add(output);
                _screens = null;
                WlOutput.Listen(output.Proxy, this);
                break;
            case "zxdg_decoration_manager_v1":
                DecorationManager = Bind(name, ZxdgDecorationManagerV1.Interface, 1);
                break;
            case "wp_viewporter":
                Viewporter = Bind(name, WpViewporter.Interface, 1);
                break;
            case "wp_fractional_scale_manager_v1":
                FractionalScaleManager = Bind(name, WpFractionalScaleManagerV1.Interface, 1);
                break;
            case "wp_cursor_shape_manager_v1":
                CursorShapeManager = Bind(name, WpCursorShapeManagerV1.Interface, 1);
                break;
            case "zwp_text_input_manager_v3":
                TextInputManager = Bind(name, ZwpTextInputManagerV3.Interface, 1);
                foreach (var seat in _seats) seat.BindManaged();
                break;
            case "wl_data_device_manager":
                DataDeviceManagerVersion = Math.Min(version, WlDataDeviceManager.Version);
                DataDeviceManager = Bind(name, WlDataDeviceManager.Interface, DataDeviceManagerVersion);
                foreach (var seat in _seats) seat.BindManaged();
                break;
            case "zwp_primary_selection_device_manager_v1":
                PrimarySelectionManager = Bind(name, ZwpPrimarySelectionDeviceManagerV1.Interface, 1);
                foreach (var seat in _seats) seat.BindManaged();
                break;
            case "xdg_activation_v1":
                Activation = Bind(name, XdgActivationV1.Interface, 1);
                break;
            case "zwp_pointer_gestures_v1":
                PointerGesturesVersion = Math.Min(version, ZwpPointerGesturesV1.Version);
                PointerGestures = Bind(name, ZwpPointerGesturesV1.Interface, PointerGesturesVersion);
                foreach (var seat in _seats) seat.BindManaged();
                break;
            case "zwp_tablet_manager_v2":
                TabletManager = Bind(name, ZwpTabletManagerV2.Interface, 1);
                foreach (var seat in _seats) seat.BindManaged();
                break;
            case "zwp_pointer_constraints_v1":
                PointerConstraints = Bind(name, ZwpPointerConstraintsV1.Interface, 1);
                break;
            case "zwp_relative_pointer_manager_v1":
                RelativePointerManager = Bind(name, ZwpRelativePointerManagerV1.Interface, 1);
                break;
            case "wp_alpha_modifier_v1":
                AlphaModifier = Bind(name, WpAlphaModifierV1.Interface, 1);
                break;
            case "zwp_idle_inhibit_manager_v1":
                IdleInhibitManager = Bind(name, ZwpIdleInhibitManagerV1.Interface, 1);
                break;
            case "ext_idle_notifier_v1":
                IdleNotifierVersion = Math.Min(version, ExtIdleNotifierV1.Version);
                IdleNotifier = Bind(name, ExtIdleNotifierV1.Interface, IdleNotifierVersion);
                break;
            case "zxdg_exporter_v2":
                Exporter = Bind(name, ZxdgExporterV2.Interface, 1);
                break;
            case "xdg_wm_dialog_v1":
                DialogManager = Bind(name, XdgWmDialogV1.Interface, 1);
                break;
            case "xdg_system_bell_v1":
                SystemBell = Bind(name, XdgSystemBellV1.Interface, 1);
                break;
            case "xdg_toplevel_icon_manager_v1":
                ToplevelIconManager = Bind(name, XdgToplevelIconManagerV1.Interface, 1);
                break;
        }
    }

    void WlRegistry.IEvents.GlobalRemove(nint proxy, uint name)
    {
        for (var i = 0; i < _outputs.Count; i++)
        {
            if (_outputs[i].Global != name) continue;
            var output = _outputs[i];
            _outputs.RemoveAt(i);
            _screens = null;
            if (WaylandClient.wl_proxy_get_version(output.Proxy) >= WlOutput.ReleaseSince) WlOutput.Release(output.Proxy);
            else WaylandProxies.Destroy(output.Proxy);
            return;
        }
        for (var i = 0; i < _seats.Count; i++)
        {
            if (_seats[i].Global != name) continue;
            var seat = _seats[i];
            _seats.RemoveAt(i);
            seat.Dispose();
            return;
        }
    }

    private nint Bind(uint name, WlInterface* iface, uint version) => WlRegistry.Bind(_registry, name, iface, version);

    void XdgWmBase.IEvents.Ping(nint proxy, uint serial) => XdgWmBase.Pong(proxy, serial);

    // ---- outputs -------------------------------------------------------------------------------------------

    private sealed class Output
    {
        public uint Global;
        public nint Proxy;
        public int X, Y, Width, Height, Refresh, Scale = 1;
        public string? Name, Description;
    }

    private Output? Find(nint proxy)
    {
        foreach (var output in _outputs)
        {
            if (output.Proxy == proxy) return output;
        }
        return null;
    }

    void WlOutput.IEvents.Geometry(nint proxy, int x, int y, int physicalWidth, int physicalHeight, WlOutput.Subpixel subpixel, string? make, string? model, WlOutput.Transform transform)
    {
        if (Find(proxy) is not { } output) return;
        output.X = x;
        output.Y = y;
    }

    void WlOutput.IEvents.Mode(nint proxy, WlOutput.Mode flags, int width, int height, int refresh)
    {
        if ((flags & WlOutput.Mode.Current) == 0 || Find(proxy) is not { } output) return;
        output.Width = width;
        output.Height = height;
        output.Refresh = refresh;
    }

    void WlOutput.IEvents.Scale(nint proxy, int factor)
    {
        if (Find(proxy) is { } output) output.Scale = Math.Max(1, factor);
    }

    void WlOutput.IEvents.Name(nint proxy, string? name)
    {
        if (Find(proxy) is { } output) output.Name = name;
    }

    void WlOutput.IEvents.Description(nint proxy, string? description)
    {
        if (Find(proxy) is { } output) output.Description = description;
    }

    void WlOutput.IEvents.Done(nint proxy)
    {
        _screens = null;
        if (_platform is null) return;
        foreach (var view in _platform.Views) view.OnOutputsChanged();
    }

    public void Dispose()
    {
        _clipboard?.Dispose();
        _primarySelection?.Dispose();
        _defaultKeyboard?.Dispose();
        if (_xkbContext != 0) Xkb.xkb_context_unref(_xkbContext);
        _xkbContext = 0;
        foreach (var seat in _seats) seat.Dispose();
        _seats.Clear();
        _outputs.Clear();
        _screens = null;
        // After the seats, whose cursor surfaces may show the theme's buffers.
        _cursorTheme?.Dispose();
        WaylandClient.wl_display_disconnect(Display);
    }
}
