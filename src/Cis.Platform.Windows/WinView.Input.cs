using System.Numerics;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>The window's input: the mouse, the wheel, keys and typed text (touch and pens in <c>WinView.Pointer.cs</c>).</summary>
/// <remarks>
/// <para>
/// The mouse comes as the classic mouse messages. The window takes the mouse while a button is held (<c>SetCapture</c>),
/// so a drag goes on outside it; leaving is heard by asking for <c>WM_MOUSELEAVE</c> once the pointer is inside, and the
/// <see cref="PointerTracker"/> holds a leave back until the last button is released. Losing the capture to another
/// window mid-drag cancels the press. Presses in a row are counted here (<see cref="PressCounter"/>).
/// </para>
/// <para>
/// Keys are routed as the platform promises: a key goes to the handler, and if unused there to the text input client
/// as the editing command the PC key bindings make of it (or, without a client, to the handler as the Edit menu's
/// command). Typed text comes from the characters the system translates keys into (<c>WM_CHAR</c>), which carry the
/// layout's dead keys and the default input method's results; a key something used types nothing, and control
/// characters (which keys like Backspace and Ctrl+letters make) are never text. While the input method processes a
/// key (<c>VK_PROCESSKEY</c>) the key is its alone; a character typed by other means (<c>VK_PACKET</c>, as on-screen
/// keyboards and automation type) is only its character. Input methods of the text services framework compose inside
/// the text itself, through the view's text store (<see cref="WinTextStore"/>): their keys too come as
/// <c>VK_PROCESSKEY</c>, and what they commit and compose as the store's edits, not as characters.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinView
{
    private ITextInputClient? _textInput;
    private TextInputOptions _textInputOptions;
    // Whether the characters the last key down makes are dropped: something used the key.
    private bool _dropCharacters;
    // The first half of a surrogate pair typed, waiting for its second.
    private char _highSurrogate;
    // The virtual key of each key the handler was told went down and not yet up, by physical key; 0 for keys that are up.
    private readonly int[] _keysDown = new int[Enum.GetValues<Key>().Length];
    // Whether WM_MOUSELEAVE is asked for: the pointer is inside the window as far as it knows.
    private bool _trackingLeave;
    // Whether the mouse leaving the title bar's strip is tracked: the strip's moves are delivered too (WinView.Frame.cs).
    private bool _trackingNonClientLeave;
    // Where the pointer last was (the mouse's, the pen's or automation's), and where the mouse itself last was.
    private Point _lastPointer;
    private Point _lastMouse;
    // The mouse's (and the pen's) presses in a row.
    private PressCounter _presses;

    // The view's text store, through which the text services framework's input methods edit (null where TSF couldn't start).
    private WinTextStore? _textStore;

    /// <summary>The view's text store (for tests); null where the text services didn't start.</summary>
    internal WinTextStore? TextStore => _textStore;

    public void SetTextInput(ITextInputClient? client, TextInputOptions options = default)
    {
        _textInput = client;
        _textInputOptions = options;
        _highSurrogate = '\0';
        if (!_closed) _textStore?.Attach(client, options);
    }

    public void NotifyTextInputChanged(TextInputChanges changes)
    {
        if (!_closed) _textStore?.Changed(changes);
    }

    /// <summary>Makes the view's text store, once its window is made, where the platform started the text services.</summary>
    private void StartTextServices()
    {
        if (_platform.TextServices is { } services) _textStore = WinTextStore.Create(services, this);
    }

    /// <summary>Handles an input message; false for any other message, which goes on.</summary>
    private bool HandleInput(uint message, nuint wParam, nint lParam, out nint result)
    {
        result = 0;
        if (_closed || _platform.Failed) return false;
        switch (message)
        {
            case WM_MOUSEMOVE:
                // Locked, the pointer goes nowhere: how far the mouse moved comes as raw input.
                if (_pointerLock != PointerLock.Locked) OnMouseMove(lParam);
                return true;
            case WM_INPUT:
                OnRawInput(lParam);
                // Left to the system as well, which frees the input's data.
                return false;
            case WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN:
                OnButton(ButtonOf(message, wParam), down: true, lParam);
                // The X buttons' messages say they were handled with TRUE.
                result = message == WM_XBUTTONDOWN ? 1 : 0;
                return true;
            case WM_LBUTTONUP or WM_RBUTTONUP or WM_MBUTTONUP or WM_XBUTTONUP:
                OnButton(ButtonOf(message, wParam), down: false, lParam);
                result = message == WM_XBUTTONUP ? 1 : 0;
                return true;
            case WM_POINTERDOWN or WM_POINTERUPDATE or WM_POINTERUP or WM_POINTERENTER or WM_POINTERLEAVE or WM_POINTERCAPTURECHANGED:
                return HandlePointer(message, wParam);
            case WM_MOUSELEAVE:
                _trackingLeave = false;
                // Into the title bar's strip, where moves are delivered too, the pointer stays over the view.
                if (!IsOverDeliveredFrame()) _pointer.Exited(_lastPointer, KeyCodes.Modifiers(), MessageTime);
                return true;
            case WM_CAPTURECHANGED:
                // Another window took the mouse mid-press (a menu, a drag of the system's): the press is cancelled.
                if (lParam != Handle && _pointer.Buttons != PointerButtons.None) _pointer.Cancel(MessageTime);
                return true;
            case WM_MOUSEWHEEL or WM_MOUSEHWHEEL:
                OnWheel(message == WM_MOUSEHWHEEL, wParam, lParam);
                return true;
            case WM_KEYDOWN or WM_SYSKEYDOWN:
                return OnKeyDown(message, wParam, lParam);
            case WM_KEYUP or WM_SYSKEYUP:
                {
                    // A key's characters come before its release: any after it are not the key's.
                    _dropCharacters = false;
                    if ((int)wParam is VK_PROCESSKEY or VK_PACKET) return false;
                    var e = KeyEventOf(KeyEventKind.Up, wParam, lParam);
                    _keysDown[(int)e.PhysicalKey] = 0;
                    // A key up nothing uses goes on to the system (Alt's release opens the window menu otherwise).
                    return _handler.OnKey(e) || message == WM_KEYUP;
                }
            case WM_CHAR:
                OnCharacter((char)wParam);
                return true;
            case WM_SYSCHAR:
                // Alt plus a key: a mnemonic, never text. One the handler left goes to the system, which beeps.
                return _dropCharacters;
            case WM_SYSCOMMAND when (wParam & 0xFFF0) == SC_KEYMENU && lParam == 0:
                // Alt or F10 alone opens the window's menu bar, which has none: the app's menus are drawn by the app.
                return true;
            default:
                return false;
        }
    }

    private const uint WM_SYSCOMMAND = 0x0112;
    private const nuint SC_KEYMENU = 0xF100;
    private const nuint SC_MAXIMIZE = 0xF030;
    private const nuint SC_RESTORE = 0xF120;

    private static TimeSpan MessageTime => WinClock.FromMessageTime(GetMessageTime());

    private Point PointOf(nint lParam)
    {
        var scale = Scale;
        return new Point(SignedLow(lParam) / scale, SignedHigh(lParam) / scale);
    }

    private static PointerButtons ButtonOf(uint message, nuint wParam) => message switch
    {
        WM_LBUTTONDOWN or WM_LBUTTONUP => PointerButtons.Primary,
        WM_RBUTTONDOWN or WM_RBUTTONUP => PointerButtons.Secondary,
        WM_MBUTTONDOWN or WM_MBUTTONUP => PointerButtons.Middle,
        _ => ((wParam >> 16) & 0xFFFF) == XBUTTON1 ? PointerButtons.Back : PointerButtons.Forward,
    };

    /// <summary>Has Windows say when the mouse leaves the client area, or (<paramref name="nonClient"/>) the frame's parts whose moves are delivered.</summary>
    private void TrackLeave(bool nonClient = false)
    {
        if (nonClient ? _trackingNonClientLeave : _trackingLeave) return;
        var track = new TRACKMOUSEEVENT
        {
            cbSize = (uint)sizeof(TRACKMOUSEEVENT),
            dwFlags = TME_LEAVE | (nonClient ? TME_NONCLIENT : 0),
            hwndTrack = Handle,
        };
        var tracking = TrackMouseEvent(&track) != 0;
        if (nonClient) _trackingNonClientLeave = tracking;
        else _trackingLeave = tracking;
    }

    private void OnMouseMove(nint lParam)
    {
        var position = PointOf(lParam);
        TrackLeave();
        if (!_pointer.IsHovering) _pointer.Entered(position, KeyCodes.Modifiers(), MessageTime);
        // Windows repeats the last move when nothing moved (a window appearing under the pointer, a timer of the
        // system's): only real movement is reported. The mouse's own last place tells it, as automation moves the
        // pointer without the mouse (a repeat mid-drag would otherwise pull the drag back to where the mouse rests).
        if (_pointer.IsHovering && position == _lastMouse) return;
        _lastPointer = _lastMouse = position;
        var time = MessageTime;
        // A move with the primary button held may start a drag (StartDrag).
        if ((_pointer.Buttons & PointerButtons.Primary) == 0)
        {
            _pointer.Moved(position, PointerType.Mouse, KeyCodes.Modifiers(), 0, time);
            return;
        }
        BeginDragFrom(position);
        var handled = false;
        try
        {
            _pointer.Moved(position, PointerType.Mouse, KeyCodes.Modifiers(), 0, time);
            handled = true;
        }
        finally
        {
            EndDragFrom(time, handled);
        }
    }

    private void OnButton(PointerButtons button, bool down, nint lParam)
    {
        var position = PointOf(lParam);
        _lastPointer = _lastMouse = position;
        var time = MessageTime;
        var modifiers = KeyCodes.Modifiers();
        if (down)
        {
            TrackLeave();
            var count = _presses.Press(button, new POINT { X = SignedLow(lParam), Y = SignedHigh(lParam) }, time, DoubleClickRect(), DoubleClickTime);
            if (_pointer.Buttons == PointerButtons.None) _ = SetCapture(Handle);
            // A press of the primary button may start a drag (StartDrag).
            if (button != PointerButtons.Primary)
            {
                _pointer.Pressed(button, position, PointerType.Mouse, modifiers, 0, time, count);
                return;
            }
            BeginDragFrom(position);
            var handled = false;
            try
            {
                _pointer.Pressed(button, position, PointerType.Mouse, modifiers, 0, time, count);
                handled = true;
            }
            finally
            {
                EndDragFrom(time, handled);
            }
        }
        else
        {
            _pointer.Released(button, position, PointerType.Mouse, modifiers, time, _presses.Count);
            if (_pointer.Buttons == PointerButtons.None && GetCapture() == Handle) _ = ReleaseCapture();
        }
    }

    /// <summary>
    /// A wheel turned: by lines, the user's number of lines per notch (Mouse settings), a notch being 120 of the delta;
    /// a precision touchpad's smaller deltas are fractions of a notch. Windows counts a turn away from the user as
    /// positive, which scrolls toward the start of the content: the platform's delta, positive toward the end, is its
    /// negative. A horizontal wheel's positive is to the right, toward the end already.
    /// </summary>
    private void OnWheel(bool horizontal, nuint wParam, nint lParam)
    {
        // The position is on the screen, unlike other mouse messages'.
        var point = new POINT { X = SignedLow(lParam), Y = SignedHigh(lParam) };
        _ = ScreenToClient(Handle, &point);
        var scale = Scale;
        var position = new Point(point.X / scale, point.Y / scale);
        var notches = SignedHigh((nint)wParam) / (float)WHEEL_DELTA;
        uint lines = 3;
        _ = SystemParametersInfoW(horizontal ? SPI_GETWHEELSCROLLCHARS : SPI_GETWHEELSCROLLLINES, 0, &lines, 0);
        // WHEEL_PAGESCROLL (uint.MaxValue) asks for a page a notch: a screenful of lines stands for it.
        var perNotch = lines == uint.MaxValue ? MathF.Max(1, _metrics.Size.Height / 20) : lines;
        var delta = horizontal ? new Vector2(notches * perNotch, 0) : new Vector2(0, -notches * perNotch);
        _handler.OnScroll(new ScrollEvent(position, delta, ScrollUnit.Line, GesturePhase.None, false, KeyCodes.Modifiers(), MessageTime));
    }

    private static KeyEvent KeyEventOf(KeyEventKind kind, nuint wParam, nint lParam)
    {
        var layout = GetKeyboardLayout(0);
        var physical = KeyCodes.Physical(KeyCodes.ScanCode(lParam, (int)wParam, layout));
        var logical = KeyCodes.Logical(physical, (int)wParam, layout);
        // Bit 30: the key was down before this message, so this one repeats it.
        var repeat = kind == KeyEventKind.Down && (lParam & (1 << 30)) != 0;
        return new KeyEvent(kind, logical, physical, KeyCodes.Modifiers(), repeat, MessageTime);
    }

    private bool OnKeyDown(uint message, nuint wParam, nint lParam)
    {
        _dropCharacters = false;
        _highSurrogate = '\0';
        // The input method is taking the key, or the key is a character typed by other means (an on-screen keyboard,
        // automation; VK_PACKET): it is not the app's, and its characters are text.
        if ((int)wParam is VK_PROCESSKEY or VK_PACKET) return false;
        var e = KeyEventOf(KeyEventKind.Down, wParam, lParam);
        if (e.PhysicalKey != Key.Unidentified) _keysDown[(int)e.PhysicalKey] = (int)wParam;
        var used = _handler.OnKey(e) || (!_closed && (PerformBinding(e) || ToggleFullScreenByKey(e)));
        _dropCharacters = used;
        // A key with Alt nothing used goes on to the system: Alt+F4 closes, Alt+Space opens the window menu.
        return used || message == WM_KEYDOWN;
    }

    /// <summary>
    /// Tells the handler of the keys it was told went down that were let go while their release came to something else:
    /// the system's modal loops (its window menu, which Alt and Space open, and moving or resizing the window) take the
    /// keys pressed and let go meanwhile, and another window has them while the view hasn't the keyboard. Asked as such
    /// a loop ends and as the view gets the keyboard back; a key the thread's key state says is still down stays down.
    /// </summary>
    private void ReleaseKeysLetGo()
    {
        for (var key = 0; key < _keysDown.Length; key++)
        {
            var virtualKey = _keysDown[key];
            if (virtualKey == 0 || GetKeyState(virtualKey) < 0) continue;
            _keysDown[key] = 0;
            _handler.OnKey(new KeyEvent(KeyEventKind.Up, (Key)key, (Key)key, KeyCodes.Modifiers(), false, MessageTime));
            if (_closed) return;
        }
    }

    /// <summary>
    /// A key the handler left: the text input client's editing command it is bound to, or without a client, the Edit
    /// menu's command, if the handler takes it.
    /// </summary>
    private bool PerformBinding(in KeyEvent e)
    {
        if (TextKeyBindings.Lookup(e, KeyBindingStyle.Pc) is not { } command) return false;
        if (_textInput is { } client) return client.OnCommand(command);
        return EditCommands.Of(command.Kind) is { } edit && _handler.OnEditCommand(edit, perform: false) && _handler.OnEditCommand(edit, perform: true);
    }

    /// <summary>A character the system made of keys: typed into the text input client, unless it isn't text.</summary>
    private void OnCharacter(char c)
    {
        if (_dropCharacters) return;
        if (char.IsHighSurrogate(c))
        {
            _highSurrogate = c;
            return;
        }
        string text;
        if (char.IsLowSurrogate(c))
        {
            if (_highSurrogate == '\0') return;
            text = new string([_highSurrogate, c]);
            _highSurrogate = '\0';
        }
        else
        {
            _highSurrogate = '\0';
            // Control characters are keys' (Backspace, Enter, Tab, Escape, Ctrl+letters), handled as keys.
            if (char.IsControl(c)) return;
            text = c.ToString();
        }
        if (_textInput is { } client && !_textInputOptions.IsReadOnly) client.CommitText(text);
    }
}
