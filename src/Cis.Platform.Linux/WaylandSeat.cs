using System.Numerics;
using System.Runtime.InteropServices;
using Cis.Interop.Linux;
using Cis.Threading;
using static Cis.Interop.Linux.Xkb;

namespace Cis.Platform.Linux;

/// <summary>
/// A seat: the pointer and keyboard the compositor gives the app's surfaces, sent to the view under the pointer and
/// the view with the keyboard.
/// </summary>
/// <remarks>
/// <para>
/// The pointer's events come as frames (<c>wl_pointer.frame</c>, version 5): a move, a press, a scroll's axes. Moves
/// and presses are delivered as they come; a scroll's axes are gathered until the frame ends, so a diagonal scroll is
/// one event. A wheel's notches (<c>axis_value120</c>, or <c>axis_discrete</c> before it) scroll by lines, three a
/// notch; a touchpad's fingers (<c>axis_source</c> finger or continuous) scroll by the logical units they moved,
/// as a gesture that ends with <c>axis_stop</c>. While a button is held the compositor keeps the pointer on the
/// surface it pressed (an implicit grab), so a drag goes on outside the window; the
/// <see cref="PointerTracker"/> holds a leave back until the last button is released.
/// </para>
/// <para>
/// Keys come as event codes, their position; the keymap the compositor sends makes them keys and text
/// (<see cref="XkbKeyboard"/>). Repeating is the client's: a held key that repeats goes down again after the delay
/// and then at the rate <c>repeat_info</c> gives.
/// </para>
/// </remarks>
internal sealed unsafe partial class WaylandSeat : IDisposable, WlSeat.IEvents, WlPointer.IEvents, WlKeyboard.IEvents, WlDataDevice.IEvents
{
    // The buttons' event codes (linux/input-event-codes.h).
    private const uint BTN_LEFT = 0x110, BTN_RIGHT = 0x111, BTN_MIDDLE = 0x112, BTN_SIDE = 0x113, BTN_EXTRA = 0x114;
    private const uint BTN_FORWARD = 0x115, BTN_BACK = 0x116;
    private const float LinesPerNotch = 3;
    // GTK's and GNOME's defaults: the double-click time and distance.
    private static readonly TimeSpan s_doubleClickTime = TimeSpan.FromMilliseconds(400);
    private const float DoubleClickDistance = 5;

    private readonly WaylandConnection _wayland;
    private readonly uint _version;
    private nint _seat;
    private nint _xkbContext;
    private nint _composeTable;

    private nint _pointer;
    private nint _cursorDevice;
    private LinuxView? _pointerView;
    private uint _enterSerial;
    private Point _position;
    private PressCounter _presses;
    // The buttons whose presses the window's frame took (LinuxView.TakePress): their releases are its too.
    private PointerButtons _framePresses;
    // The pointer shape last shown since the pointer entered a window, and (from the theme) the scale it was shown at.
    private WpCursorShapeDeviceV1.Shape? _shownShape;
    private int _shownScale;
    // The surface the theme's pointer images show on, where the compositor has no cursor-shape-v1.
    private nint _cursorSurface;
    // The serial of the primary button's latest press.
    private uint _primarySerial;
    // A scroll's axes, gathered until the frame ends.
    private WlPointer.AxisSource? _axisSource;
    private Vector2 _axisValue;
    private Vector2 _axis120;
    private bool _axisStopped;
    private bool _scrollGesture;
    // The fingers' recent motion in a touchpad scroll, for the momentum after they lift.
    private readonly ScrollVelocity _fingerVelocity = new();
    private uint _axisTime;

    private nint _keyboard;
    private XkbKeyboard? _xkb;
    private LinuxView? _keyboardView;
    private int _repeatRate = 25;
    private TimeSpan _repeatDelay = TimeSpan.FromMilliseconds(600);
    private DispatcherTimer? _repeatTimer;
    private uint _repeatCode;
    // The keys the view was told went down and not yet up, by event code.
    private readonly HashSet<uint> _keysDown = [];

    private nint _dataDevice;
    // The offers the data device introduced, until it says what each is for (the selection, a drag).
    private readonly List<WaylandDataOffer> _newOffers = [];
    private WaylandDataOffer? _selection;

    private WaylandTextInput? _textInput;

    public WaylandSeat(WaylandConnection wayland, nint seat, uint global, uint version)
    {
        _wayland = wayland;
        _seat = seat;
        Global = global;
        _version = version;
        WlSeat.Listen(seat, this);
        BindManaged();
    }

    /// <summary>
    /// Makes the seat's objects that come from managers bound so far (its data device, its text input), each once: the
    /// registry announces globals in the compositor's order, so a manager can come after the seat.
    /// </summary>
    public void BindManaged()
    {
        if (_dataDevice == 0 && _wayland.DataDeviceManager != 0)
        {
            _dataDevice = WlDataDeviceManager.GetDataDevice(_wayland.DataDeviceManager, _seat);
            WlDataDevice.Listen(_dataDevice, this);
        }
        if (_textInput is null && _wayland.TextInputManager != 0) _textInput = new WaylandTextInput(this, _wayland.TextInputManager);
        BindPrimaryDevice();
    }

    /// <summary>The seat's text input, where the compositor has text input (<c>zwp_text_input_manager_v3</c>).</summary>
    public WaylandTextInput? TextInput => _textInput;

    /// <summary>The seat's <c>wl_data_device</c>, the clipboard's and drags'; 0 where the compositor has no data devices.</summary>
    public nint DataDevice => _dataDevice;

    /// <summary>What the clipboard holds, as the compositor last told the app (it tells the client with the keyboard).</summary>
    public WaylandDataOffer? Selection => _selection;

    /// <summary>The registry's name of the seat's global.</summary>
    public uint Global { get; }

    /// <summary>The <c>wl_seat</c>.</summary>
    public nint Proxy => _seat;

    /// <summary>The serial of the latest input event the seat had: what a request that answers the user carries.</summary>
    public uint LatestSerial { get; private set; }

    void WlSeat.IEvents.Capabilities(nint proxy, WlSeat.Capability capabilities)
    {
        var hasPointer = (capabilities & WlSeat.Capability.Pointer) != 0;
        if (hasPointer && _pointer == 0)
        {
            _pointer = WlSeat.GetPointer(_seat);
            WlPointer.Listen(_pointer, this);
            if (_wayland.CursorShapeManager != 0) _cursorDevice = WpCursorShapeManagerV1.GetPointer(_wayland.CursorShapeManager, _pointer);
        }
        else if (!hasPointer && _pointer != 0)
        {
            ReleasePointer();
        }
        var hasKeyboard = (capabilities & WlSeat.Capability.Keyboard) != 0;
        if (hasKeyboard && _keyboard == 0)
        {
            _keyboard = WlSeat.GetKeyboard(_seat);
            WlKeyboard.Listen(_keyboard, this);
        }
        else if (!hasKeyboard && _keyboard != 0)
        {
            ReleaseKeyboard();
        }
    }

    // ---- the pointer -------------------------------------------------------------------------------------------

    void WlPointer.IEvents.Enter(nint proxy, uint serial, nint surface, double surfaceX, double surfaceY)
    {
        _enterSerial = serial;
        LatestSerial = serial;
        _pointerView = ViewOf(surface);
        _position = new Point((float)surfaceX, (float)surfaceY);
        _framePresses = PointerButtons.None;
        _shownShape = null;
        if (_pointerView is not { } view) return;
        ApplyCursor(view);
        if (Usable(view)) view.Pointer.Entered(_position, Modifiers, LinuxClock.Now);
    }

    void WlPointer.IEvents.Leave(nint proxy, uint serial, nint surface)
    {
        LatestSerial = serial;
        var view = _pointerView;
        _pointerView = null;
        if (view is not null && Usable(view)) view.Pointer.Exited(_position, Modifiers, LinuxClock.Now);
    }

    void WlPointer.IEvents.Motion(nint proxy, uint time, double surfaceX, double surfaceY)
    {
        _position = new Point((float)surfaceX, (float)surfaceY);
        if (_pointerView is not { } view || !Usable(view)) return;
        view.OnFramePointerMoved(_position);
        if (view.IsClosed) return;
        ApplyCursor(view);
        if (TakesInput(view)) view.MovedFromSeat(this, _primarySerial, _position, Modifiers, LinuxClock.FromEventTime(time));
    }

    void WlPointer.IEvents.Button(nint proxy, uint serial, uint time, uint button, WlPointer.ButtonState state)
    {
        LatestSerial = serial;
        if (_pointerView is not { } view || !TakesInput(view)) return;
        var which = button switch
        {
            BTN_LEFT => PointerButtons.Primary,
            BTN_RIGHT => PointerButtons.Secondary,
            BTN_MIDDLE => PointerButtons.Middle,
            BTN_SIDE or BTN_BACK => PointerButtons.Back,
            BTN_EXTRA or BTN_FORWARD => PointerButtons.Forward,
            _ => PointerButtons.None,
        };
        if (which == PointerButtons.None) return;
        var timestamp = LinuxClock.FromEventTime(time);
        if (state == WlPointer.ButtonState.Pressed)
        {
            // A press stops a scroll's momentum where it is, as a finger on a moving list does.
            view.StopMomentum();
            if (view.IsClosed) return;
            var count = _presses.Press(which, _position, timestamp, s_doubleClickTime, DoubleClickDistance);
            // The window's own frame (its title bar, its edges) may take the press, and then its release.
            if (view.TakePress(this, serial, which, _position, count))
            {
                _framePresses |= which;
                return;
            }
            if (view.IsClosed) return;
            // A drag starts from the primary button's press (the compositor's implicit grab) or a move while it is held.
            if (which == PointerButtons.Primary) _primarySerial = serial;
            view.PressedFromSeat(this, serial, which, _position, Modifiers, timestamp, count);
        }
        else if ((_framePresses & which) != 0)
        {
            _framePresses &= ~which;
            view.EndFramePress();
        }
        else
        {
            view.Pointer.Released(which, _position, PointerType.Mouse, Modifiers, timestamp, _presses.Count);
        }
    }

    void WlPointer.IEvents.Axis(nint proxy, uint time, WlPointer.Axis axis, double value)
    {
        _axisTime = time;
        if (axis == WlPointer.Axis.VerticalScroll) _axisValue.Y += (float)value;
        else _axisValue.X += (float)value;
        if (_version < 5) EndScroll();
    }

    void WlPointer.IEvents.AxisSource(nint proxy, WlPointer.AxisSource axisSource) => _axisSource = axisSource;

    void WlPointer.IEvents.AxisStop(nint proxy, uint time, WlPointer.Axis axis)
    {
        _axisTime = time;
        _axisStopped = true;
    }

    void WlPointer.IEvents.AxisDiscrete(nint proxy, WlPointer.Axis axis, int discrete)
    {
        // Before version 8: whole notches. From 8 the compositor sends value120 instead.
        if (axis == WlPointer.Axis.VerticalScroll) _axis120.Y += discrete * 120;
        else _axis120.X += discrete * 120;
    }

    void WlPointer.IEvents.AxisValue120(nint proxy, WlPointer.Axis axis, int value120)
    {
        if (axis == WlPointer.Axis.VerticalScroll) _axis120.Y += value120;
        else _axis120.X += value120;
    }

    void WlPointer.IEvents.Frame(nint proxy) => EndScroll();

    /// <summary>The frame's scroll, gathered from its axes, to the view under the pointer.</summary>
    private void EndScroll()
    {
        var source = _axisSource;
        var value = _axisValue;
        var notches = _axis120;
        var stopped = _axisStopped;
        _axisSource = null;
        _axisValue = _axis120 = Vector2.Zero;
        _axisStopped = false;
        if (value == Vector2.Zero && notches == Vector2.Zero && !stopped) return;
        if (_pointerView is not { } view || !TakesInput(view)) return;
        var time = LinuxClock.FromEventTime(_axisTime);
        // A new scroll stops the momentum of the last where it is.
        if (value != Vector2.Zero || notches != Vector2.Zero)
        {
            view.StopMomentum();
            if (view.IsClosed) return;
        }
        // A wheel (or a scroll the compositor says nothing of the source of, but counts in notches) scrolls by lines.
        if (source is WlPointer.AxisSource.Wheel or WlPointer.AxisSource.WheelTilt || (source is null && notches != Vector2.Zero))
        {
            var lines = notches != Vector2.Zero ? notches / 120 * LinesPerNotch : value / 10 * LinesPerNotch;
            view.Handler.OnScroll(new ScrollEvent(_position, lines, ScrollUnit.Line, GesturePhase.None, false, Modifiers, time));
            return;
        }
        // Fingers on a touchpad: a gesture that begins with the first motion and ends when they lift.
        GesturePhase phase;
        if (!_scrollGesture)
        {
            if (stopped && value == Vector2.Zero) return;
            _scrollGesture = true;
            _fingerVelocity.Reset();
            phase = GesturePhase.Began;
        }
        else
        {
            phase = GesturePhase.Changed;
        }
        if (value != Vector2.Zero)
        {
            _fingerVelocity.Add(time, value);
            view.Handler.OnScroll(new ScrollEvent(_position, value, ScrollUnit.Logical, phase, false, Modifiers, time));
        }
        if (!stopped || view.IsClosed) return;
        _scrollGesture = false;
        view.Handler.OnScroll(new ScrollEvent(_position, Vector2.Zero, ScrollUnit.Logical, GesturePhase.Ended, false, Modifiers, time));
        // Lifted while moving fast enough, the fingers throw the content on (the compositor leaves the inertia to the client).
        var velocity = _fingerVelocity.Release(time);
        if (!view.IsClosed) view.StartMomentum(velocity, _position, Modifiers);
    }

    /// <summary>Shows the pointer shape on the window under the pointer, if it is <paramref name="view"/>.</summary>
    public void OnCursorChanged(LinuxView view)
    {
        if (_pointerView == view) ApplyCursor(view);
    }

    /// <summary>The user's pointer theme changed: a pointer shown from it shows again.</summary>
    public void OnCursorThemeChanged()
    {
        _shownShape = null;
        if (_pointerView is { } view && Usable(view)) ApplyCursor(view);
    }

    /// <summary>
    /// Shows the pointer shape of where the pointer is on <paramref name="view"/>: a resize shape over the edges of a
    /// window that draws its own frame, else the shape the window asked for. Sent only when it changes: by name where
    /// the compositor has <c>cursor-shape-v1</c>, else as an image of the user's theme at the window's scale.
    /// </summary>
    private void ApplyCursor(LinuxView view)
    {
        if (_pointer == 0) return;
        var shape = LinuxView.ResizeShape(view.ResizeEdgeAt(_position)) ?? view.Cursor switch
        {
            PointerCursor.Text => WpCursorShapeDeviceV1.Shape.Text,
            PointerCursor.PointingHand => WpCursorShapeDeviceV1.Shape.Pointer,
            PointerCursor.ResizeLeftRight => WpCursorShapeDeviceV1.Shape.EwResize,
            PointerCursor.ResizeUpDown => WpCursorShapeDeviceV1.Shape.NsResize,
            _ => WpCursorShapeDeviceV1.Shape.Default,
        };
        if (_cursorDevice != 0)
        {
            if (shape == _shownShape) return;
            _shownShape = shape;
            WpCursorShapeDeviceV1.SetShape(_cursorDevice, _enterSerial, shape);
            return;
        }
        var scale = Math.Max(1, (int)MathF.Ceiling(view.Metrics.Scale));
        if (shape == _shownShape && scale == _shownScale) return;
        // Without an image of the theme's, the compositor keeps the pointer it showed (its default, on entering).
        if (!_wayland.CursorTheme.TryGet(shape, scale, out var image)) return;
        _shownShape = shape;
        _shownScale = scale;
        if (_cursorSurface == 0) _cursorSurface = WlCompositor.CreateSurface(_wayland.Compositor);
        // A buffer scale must divide the buffer's size: an image the theme has no size of the scale's for shows unscaled.
        var bufferScale = image.Width % scale == 0 && image.Height % scale == 0 ? scale : 1;
        WlSurface.SetBufferScale(_cursorSurface, bufferScale);
        WlSurface.Attach(_cursorSurface, image.Buffer, 0, 0);
        WlSurface.DamageBuffer(_cursorSurface, 0, 0, image.Width, image.Height);
        WlSurface.Commit(_cursorSurface);
        WlPointer.SetCursor(_pointer, _enterSerial, _cursorSurface, image.HotspotX / bufferScale, image.HotspotY / bufferScale);
    }

    // ---- the keyboard ------------------------------------------------------------------------------------------

    void WlKeyboard.IEvents.Keymap(nint proxy, WlKeyboard.KeymapFormat format, int fd, uint size)
    {
        if (format != WlKeyboard.KeymapFormat.XkbV1)
        {
            _ = Libc.close(fd);
            return;
        }
        EnsureXkbContext();
        var keyboard = XkbKeyboard.FromKeymap(_xkbContext, _composeTable, fd, size);
        if (keyboard is null) return;
        _xkb?.Dispose();
        _xkb = keyboard;
    }

    void WlKeyboard.IEvents.Enter(nint proxy, uint serial, nint surface, ReadOnlySpan<byte> keys)
    {
        LatestSerial = serial;
        _keyboardView = ViewOf(surface);
        // The keys already held as the keyboard came are not the view's: they went down elsewhere.
        if (_keyboardView is { } view && Usable(view)) view.OnKeyboardFocus(true);
    }

    void WlKeyboard.IEvents.Leave(nint proxy, uint serial, nint surface)
    {
        LatestSerial = serial;
        var view = _keyboardView;
        _keyboardView = null;
        StopRepeat();
        _xkb?.ResetCompose();
        if (view is null || !Usable(view)) return;
        ReleaseKeysHeld(view);
        if (!view.IsClosed) view.OnKeyboardFocus(false);
    }

    void WlKeyboard.IEvents.Key(nint proxy, uint serial, uint time, uint key, WlKeyboard.KeyState state)
    {
        LatestSerial = serial;
        if (_keyboardView is not { } view || !Usable(view) || _xkb is not { } xkb) return;
        var timestamp = LinuxClock.FromEventTime(time);
        if (state == WlKeyboard.KeyState.Pressed)
        {
            // A key pressed while a dialog of the window is up isn't the window's, nor is its release.
            if (view.IsDialogUp) return;
            _keysDown.Add(key);
            StopRepeat();
            if (xkb.Repeats(key) && _repeatRate > 0)
            {
                _repeatCode = key;
                RepeatTimer.Start(_repeatDelay);
            }
            view.OnKeyDown(KeyEventOf(KeyEventKind.Down, key, repeat: false, timestamp), xkb, key);
        }
        else
        {
            if (key == _repeatCode) StopRepeat();
            if (!_keysDown.Remove(key)) return;
            view.OnKeyUp(KeyEventOf(KeyEventKind.Up, key, repeat: false, timestamp));
        }
    }

    void WlKeyboard.IEvents.Modifiers(nint proxy, uint serial, uint modsDepressed, uint modsLatched, uint modsLocked, uint group) =>
        _xkb?.UpdateMask(modsDepressed, modsLatched, modsLocked, group);

    void WlKeyboard.IEvents.RepeatInfo(nint proxy, int rate, int delay)
    {
        _repeatRate = Math.Max(0, rate);
        _repeatDelay = TimeSpan.FromMilliseconds(Math.Max(0, delay));
        if (_repeatRate == 0) StopRepeat();
        _wayland.Platform.UpdateInputSettings();
    }

    private KeyEvent KeyEventOf(KeyEventKind kind, uint code, bool repeat, TimeSpan timestamp)
    {
        var physical = EvdevKeys.Physical(code);
        var logical = _xkb?.Logical(code, physical) ?? physical;
        return new KeyEvent(kind, logical, physical, Modifiers, repeat, timestamp);
    }

    /// <summary>How held keys repeat, as the compositor said (<c>repeat_info</c>): the delay, and the interval, null when they don't.</summary>
    public (TimeSpan Delay, TimeSpan? Interval) KeyRepeat =>
        (_repeatDelay, _repeatRate > 0 ? TimeSpan.FromSeconds(1.0 / _repeatRate) : null);

    private DispatcherTimer RepeatTimer => _repeatTimer ??= _wayland.Platform.Dispatcher.CreateTimer(Repeat);

    /// <summary>The held key goes down again, and again after the rate's interval, while it stays held.</summary>
    private void Repeat()
    {
        if (_keyboardView is not { } view || !TakesInput(view) || _xkb is not { } xkb || !_keysDown.Contains(_repeatCode)) return;
        RepeatTimer.Start(TimeSpan.FromSeconds(1.0 / _repeatRate));
        view.OnKeyDown(KeyEventOf(KeyEventKind.Down, _repeatCode, repeat: true, LinuxClock.Now), xkb, _repeatCode);
    }

    private void StopRepeat() => _repeatTimer?.Stop();

    /// <summary>Tells the view of the keys it was told went down that are still held as the keyboard leaves it: they go up for it.</summary>
    private void ReleaseKeysHeld(LinuxView view)
    {
        if (_keysDown.Count == 0) return;
        var codes = _keysDown.ToArray();
        _keysDown.Clear();
        foreach (var code in codes)
        {
            view.OnKeyUp(KeyEventOf(KeyEventKind.Up, code, repeat: false, LinuxClock.Now));
            if (view.IsClosed) return;
        }
    }

    /// <summary>The modifiers held, as the keyboard says; none without one.</summary>
    public KeyModifiers Modifiers => _xkb?.Modifiers ?? KeyModifiers.None;

    /// <summary>What the seat's keymap makes of keys; null before the compositor sent one.</summary>
    public XkbKeyboard? Keyboard => _xkb;

    /// <summary>Whether the seat's keyboard is on one of the app's windows.</summary>
    public bool HasKeyboard => _keyboardView is not null;

    /// <summary>Whether the seat has a keyboard at all, on a view of the app's or not.</summary>
    public bool HasKeyboardDevice => _keyboard != 0;

    /// <summary>Whether the seat has the keyboard on <paramref name="view"/>.</summary>
    public bool HasKeyboardOn(LinuxView view) => _keyboardView == view;

    private void EnsureXkbContext()
    {
        if (_xkbContext != 0) return;
        _xkbContext = xkb_context_new(0);
        if (_xkbContext == 0) return;
        // The compose sequences are the locale's, found as the C library would: LC_ALL, LC_CTYPE, LANG.
        var locale = Environment.GetEnvironmentVariable("LC_ALL") is { Length: > 0 } all ? all
            : Environment.GetEnvironmentVariable("LC_CTYPE") is { Length: > 0 } ctype ? ctype
            : Environment.GetEnvironmentVariable("LANG") is { Length: > 0 } lang ? lang : "C";
        var bytes = (byte*)Marshal.StringToCoTaskMemUTF8(locale);
        try
        {
            _composeTable = xkb_compose_table_new_from_locale(_xkbContext, bytes, 0);
        }
        finally
        {
            Marshal.FreeCoTaskMem((nint)bytes);
        }
    }

    // ---- the data device ---------------------------------------------------------------------------------------

    void WlDataDevice.IEvents.DataOffer(nint proxy, nint id) => _newOffers.Add(new WaylandDataOffer(_wayland, id));

    void WlDataDevice.IEvents.Selection(nint proxy, nint id)
    {
        _selection?.Destroy();
        _selection = TakeOffer(id);
    }

    /// <summary>The offer the data device introduced as <paramref name="id"/>; null for none.</summary>
    private WaylandDataOffer? TakeOffer(nint id)
    {
        WaylandDataOffer? taken = null;
        for (var i = _newOffers.Count - 1; i >= 0; i--)
        {
            if (_newOffers[i].Proxy != id) continue;
            taken = _newOffers[i];
            _newOffers.RemoveAt(i);
        }
        return taken;
    }

    // ---- views -------------------------------------------------------------------------------------------------

    /// <summary>The app's view whose surface is <paramref name="surface"/>, if any.</summary>
    public LinuxView? ViewOf(nint surface)
    {
        foreach (var view in _wayland.Platform.Views)
        {
            if (view.Surface == surface) return view;
        }
        return null;
    }

    private bool Usable(LinuxView view) => !view.IsClosed && !_wayland.Platform.Failed;

    /// <summary>Whether input goes to the view: it is usable, and no dialog of it is up (which takes the window's input).</summary>
    private bool TakesInput(LinuxView view) => Usable(view) && !view.IsDialogUp;

    /// <summary>A view is closing: input stops going to it.</summary>
    public void OnViewClosing(LinuxView view)
    {
        _textInput?.OnViewClosing(view);
        _dropTarget?.OnViewClosing(view);
        if (_pointerView == view) _pointerView = null;
        if (_keyboardView != view) return;
        _keyboardView = null;
        _keysDown.Clear();
        StopRepeat();
    }

    // ---- releasing ---------------------------------------------------------------------------------------------

    private void ReleasePointer()
    {
        if (_cursorDevice != 0) WpCursorShapeDeviceV1.Destroy(_cursorDevice);
        _cursorDevice = 0;
        if (_pointerView is { } view && Usable(view)) view.Pointer.Cancel(LinuxClock.Now);
        _pointerView = null;
        if (WaylandProxies.VersionOf(_pointer) >= WlPointer.ReleaseSince) WlPointer.Release(_pointer);
        else WaylandProxies.Destroy(_pointer);
        _pointer = 0;
    }

    private void ReleaseKeyboard()
    {
        var view = _keyboardView;
        _keyboardView = null;
        StopRepeat();
        if (view is not null && Usable(view))
        {
            ReleaseKeysHeld(view);
            if (!view.IsClosed) view.OnKeyboardFocus(false);
        }
        if (WaylandProxies.VersionOf(_keyboard) >= WlKeyboard.ReleaseSince) WlKeyboard.Release(_keyboard);
        else WaylandProxies.Destroy(_keyboard);
        _keyboard = 0;
    }

    public void Dispose()
    {
        if (_seat == 0) return;
        _repeatTimer?.Dispose();
        _repeatTimer = null;
        if (_pointer != 0) ReleasePointer();
        if (_cursorSurface != 0) WlSurface.Destroy(_cursorSurface);
        _cursorSurface = 0;
        if (_keyboard != 0) ReleaseKeyboard();
        _textInput?.Dispose();
        _textInput = null;
        _xkb?.Dispose();
        _xkb = null;
        if (_composeTable != 0) xkb_compose_table_unref(_composeTable);
        if (_xkbContext != 0) xkb_context_unref(_xkbContext);
        _composeTable = _xkbContext = 0;
        _selection?.Destroy();
        _dropTarget?.Dispose();
        foreach (var offer in _newOffers) offer.Destroy();
        _newOffers.Clear();
        _selection = null;
        ReleasePrimaryDevice();
        if (_dataDevice != 0)
        {
            if (WaylandProxies.VersionOf(_dataDevice) >= WlDataDevice.ReleaseSince) WlDataDevice.Release(_dataDevice);
            else WaylandProxies.Destroy(_dataDevice);
            _dataDevice = 0;
        }
        if (_version >= WlSeat.ReleaseSince) WlSeat.Release(_seat);
        else WaylandProxies.Destroy(_seat);
        _seat = 0;
    }

    /// <summary>
    /// Counts presses in a row: one more than the last if it is the same button, within the double-click time of it
    /// and its distance around it; otherwise one.
    /// </summary>
    private struct PressCounter
    {
        private PointerButtons _button;
        private TimeSpan _time;
        private Point _at;

        public int Count { get; private set; }

        public int Press(PointerButtons button, Point at, TimeSpan time, TimeSpan doubleClickTime, float distance)
        {
            var inRow = Count > 0 && button == _button && time - _time <= doubleClickTime
                && MathF.Abs(at.X - _at.X) <= distance && MathF.Abs(at.Y - _at.Y) <= distance;
            Count = inRow ? Count + 1 : 1;
            (_button, _time, _at) = (button, time, at);
            return Count;
        }
    }
}
