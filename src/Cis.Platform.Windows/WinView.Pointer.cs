using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>Touch and pens, which come as pointer messages (<c>WM_POINTER</c>).</summary>
/// <remarks>
/// <para>
/// Windows sends touch and pen input to every window as pointer messages, and turns those a window leaves to
/// <c>DefWindowProc</c> into mouse messages; the view handles them all, so none comes twice. The mouse and a precision
/// touchpad keep to the mouse messages (they would come as pointer messages only once a process called
/// <c>EnableMouseInPointer</c>, which it can't undo and which changes what other code in the process gets).
/// </para>
/// <para>
/// A pen is the one pointer the <see cref="PointerTracker"/> follows with the mouse, as on macOS: it hovers (entering
/// when it comes into range over the window, leaving when it goes out of range or off the window), its tip in contact
/// is <see cref="PointerButtons.Primary"/>, the tip with the barrel button held (which Windows reports instead of the
/// tip) <see cref="PointerButtons.Secondary"/>, and the eraser end in contact <see cref="PointerButtons.Eraser"/>; its
/// presses are counted with the mouse's. Each finger is a pointer of its own from touching down to lifting
/// (<see cref="TouchPointerIdBase"/> plus the system's id, which it reuses for later contacts), with no hovering; the
/// primary finger's taps are counted by the same double-click time and rectangle. A contact the system takes away (it
/// reports one cancelled, or another window takes its capture) and those still down when the window loses the keyboard
/// to another are cancelled, as the mouse's press is.
/// </para>
/// <para>
/// Positions are finer than a pixel where the digitizer says how its area maps onto the screen
/// (<c>GetPointerDeviceRects</c>): a pen draws between pixels. A mapping that disagrees with the pixel the system itself
/// gives (a rotated display, whose digitizer isn't rotated with it; a synthetic device) is not used. Times are the
/// input's own performance counter, the backend's one clock.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinView
{
    /// <summary>What a touch contact's pointer id starts from: the system's id is added, apart from the mouse's and the pen's.</summary>
    internal const long TouchPointerIdBase = 0x1_0000;

    // The touch contacts down, each a pointer from Down until Up or Cancel.
    private readonly List<Contact> _touches = [];
    private PressCounter _taps;

    /// <summary>Handles a pointer message of a pen or touch; false for one of another kind, which goes on.</summary>
    private bool HandlePointer(uint message, nuint wParam)
    {
        var id = PointerIdOf(wParam);
        if (message == WM_POINTERCAPTURECHANGED)
        {
            // The pointer went to another window mid-contact: the system took it away.
            if (IndexOfTouch(id) >= 0) CancelTouch(id, WinClock.Now);
            else if (_penInContact) CancelPen(WinClock.Now);
            return true;
        }
        uint type;
        if (GetPointerType(id, &type) == 0) return false;
        switch (type)
        {
            case PT_PEN when WinDragSession.Current is { } drag:
                // OLE's drag loop follows mouse messages alone, and its drag cancelled the pen's press here: left to
                // DefWindowProc, the pen's messages become those mouse messages, as in any app that leaves them alone,
                // so the drag follows the pen and the tip lifting drops it.
                drag.PenMessagesLeft++;
                return false;
            case PT_PEN:
                OnPen(message, id);
                return true;
            case PT_TOUCH:
                OnTouch(message, id);
                return true;
            default:
                return false;
        }
    }

    // Whether the pen's tip or eraser touches: its buttons are in the tracker's.
    private bool _penInContact;
    // The pressure the pen's last event reported, so a report of nothing new is no move.
    private float _penPressure;

    private void OnPen(uint message, uint id)
    {
        POINTER_PEN_INFO info;
        if (GetPointerPenInfo(id, &info) == 0) return;
        ref readonly var pointer = ref info.pointerInfo;
        var position = PositionOf(in pointer);
        var time = TimeOf(in pointer);
        var modifiers = KeyCodes.Modifiers();
        if (message == WM_POINTERLEAVE)
        {
            // Out of range, or off the window while hovering (a leave in contact is held back by the tracker).
            _pointer.Exited(position, modifiers, time);
            return;
        }
        if (message == WM_POINTERENTER)
        {
            // Into range over the window, or onto it while hovering: an update at the same place follows.
            _lastPointer = position;
            _pointer.Entered(position, modifiers, time, PointerType.Pen);
            return;
        }
        if ((pointer.pointerFlags & POINTER_FLAG_CANCELED) != 0)
        {
            CancelPen(time);
            return;
        }
        var contact = (pointer.pointerFlags & POINTER_FLAG_INCONTACT) != 0;
        var pressure = (info.penMask & PEN_MASK_PRESSURE) != 0 ? info.pressure / (float)MaxPointerPressure : contact ? 0.5f : 0;
        var buttons = PenButtons(pointer.pointerFlags, info.penFlags);
        const PointerButtons PenButtonMask = PointerButtons.Primary | PointerButtons.Secondary | PointerButtons.Eraser;
        var held = _pointer.Buttons & PenButtonMask;
        var released = held & ~buttons;
        var pressed = buttons & ~held;
        foreach (var button in (ReadOnlySpan<PointerButtons>)[PointerButtons.Primary, PointerButtons.Secondary, PointerButtons.Eraser])
        {
            if ((released & button) != 0) _pointer.Released(button, position, PointerType.Pen, modifiers, time, _presses.Count);
        }
        foreach (var button in (ReadOnlySpan<PointerButtons>)[PointerButtons.Primary, PointerButtons.Secondary, PointerButtons.Eraser])
        {
            if ((pressed & button) == 0) continue;
            var count = _presses.Press(button, pointer.ptPixelLocation, time, DoubleClickRect(), DoubleClickTime);
            if (button != PointerButtons.Primary)
            {
                _pointer.Pressed(button, position, PointerType.Pen, modifiers, pressure, time, count);
                continue;
            }
            // The pen's tip pressed may start a drag (StartDrag).
            BeginDragFrom(position);
            var pressHandled = false;
            try
            {
                _pointer.Pressed(button, position, PointerType.Pen, modifiers, pressure, time, count);
                pressHandled = true;
            }
            finally
            {
                EndDragFrom(time, pressHandled);
            }
        }
        _penInContact = (_pointer.Buttons & PenButtonMask) != 0;
        // An update out of range is the pen going (a leave follows); one with nothing new is no move.
        var moved = message == WM_POINTERUPDATE && released == PointerButtons.None && pressed == PointerButtons.None
            && (pointer.pointerFlags & POINTER_FLAG_INRANGE) != 0
            && (!_pointer.IsHovering || position != _lastPointer || pressure != _penPressure);
        _lastPointer = position;
        _penPressure = pressure;
        if (!moved) return;
        if ((_pointer.Buttons & PointerButtons.Primary) == 0)
        {
            _pointer.Moved(position, PointerType.Pen, modifiers, pressure, time);
            return;
        }
        BeginDragFrom(position);
        var handled = false;
        try
        {
            _pointer.Moved(position, PointerType.Pen, modifiers, pressure, time);
            handled = true;
        }
        finally
        {
            EndDragFrom(time, handled);
        }
    }

    /// <summary>
    /// The pen's buttons as Windows reports them: in contact, the eraser end (the eraser flag), else the tip with the
    /// barrel button held (the second button, which Windows reports instead of the first), else the tip.
    /// </summary>
    internal static PointerButtons PenButtons(uint pointerFlags, uint penFlags)
    {
        if ((pointerFlags & POINTER_FLAG_INCONTACT) == 0) return PointerButtons.None;
        if ((penFlags & PEN_FLAG_ERASER) != 0) return PointerButtons.Eraser;
        return (pointerFlags & POINTER_FLAG_SECONDBUTTON) != 0 ? PointerButtons.Secondary : PointerButtons.Primary;
    }

    private void CancelPen(TimeSpan time)
    {
        _penInContact = false;
        _pointer.Cancel(time);
    }

    private void OnTouch(uint message, uint id)
    {
        POINTER_TOUCH_INFO info;
        if (GetPointerTouchInfo(id, &info) == 0) return;
        ref readonly var pointer = ref info.pointerInfo;
        var time = TimeOf(in pointer);
        var index = IndexOfTouch(id);
        var down = index >= 0;
        if ((pointer.pointerFlags & POINTER_FLAG_CANCELED) != 0)
        {
            if (down) CancelTouch(id, time);
            return;
        }
        var position = PositionOf(in pointer);
        // A digitizer says it has pressure and reports none in contact (as synthetic ones do): it has none to report.
        var pressure = (info.touchMask & TOUCH_MASK_PRESSURE) != 0 && info.pressure > 0 ? info.pressure / (float)MaxPointerPressure : 0.5f;
        var pointerId = TouchPointerIdBase + id;
        var modifiers = KeyCodes.Modifiers();
        switch (message)
        {
            case WM_POINTERDOWN when !down:
                {
                    _touches.Add(new Contact(id, position, pressure));
                    // Only the primary contact (the first finger down) makes taps in a row; others are single.
                    var count = (pointer.pointerFlags & POINTER_FLAG_PRIMARY) != 0
                        ? _taps.Press(PointerButtons.Primary, pointer.ptPixelLocation, time, DoubleClickRect(), DoubleClickTime)
                        : 1;
                    _handler.OnPointer(new PointerEvent(PointerEventKind.Down, PointerType.Touch, pointerId, position, PointerButtons.Primary,
                        PointerButtons.Primary, modifiers, pressure, time, count));
                    break;
                }
            case WM_POINTERUPDATE when down && (pointer.pointerFlags & POINTER_FLAG_INCONTACT) != 0:
                // A digitizer reports a still finger again and again: only a change is a move.
                if (_touches[index].Position == position && _touches[index].Pressure == pressure) break;
                _touches[index] = new Contact(id, position, pressure);
                _handler.OnPointer(new PointerEvent(PointerEventKind.Move, PointerType.Touch, pointerId, position, PointerButtons.Primary,
                    PointerButtons.None, modifiers, pressure, time, 0));
                break;
            case WM_POINTERUP when down:
                {
                    _touches.RemoveAt(index);
                    var count = (pointer.pointerFlags & POINTER_FLAG_PRIMARY) != 0 ? Math.Max(_taps.Count, 1) : 1;
                    _handler.OnPointer(new PointerEvent(PointerEventKind.Up, PointerType.Touch, pointerId, position, PointerButtons.None,
                        PointerButtons.Primary, modifiers, 0, time, count));
                    break;
                }
        }
    }

    private void CancelTouch(uint id, TimeSpan time)
    {
        var index = IndexOfTouch(id);
        if (index < 0) return;
        _touches.RemoveAt(index);
        _handler.OnPointer(new PointerEvent(PointerEventKind.Cancel, PointerType.Touch, TouchPointerIdBase + id, default, PointerButtons.None,
            PointerButtons.None, KeyModifiers.None, 0, time, 0));
    }

    /// <summary>Cancels every contact still down: the window lost the keyboard to another, or is closing.</summary>
    private void CancelTouches(TimeSpan time)
    {
        while (_touches.Count > 0 && !_closed && !_platform.Failed) CancelTouch(_touches[^1].Id, time);
        _touches.Clear();
    }

    private int IndexOfTouch(uint id)
    {
        for (var i = 0; i < _touches.Count; i++)
        {
            if (_touches[i].Id == id) return i;
        }
        return -1;
    }

    /// <summary>A touch contact down: the system's id, and where and how hard it last was.</summary>
    private readonly record struct Contact(uint Id, Point Position, float Pressure);

    /// <summary>
    /// Where a pointer is, in the view's logical units: the screen position the digitizer's HIMETRIC location maps to,
    /// finer than a pixel, where that agrees with the system's pixel; that pixel otherwise.
    /// </summary>
    private Point PositionOf(in POINTER_INFO pointer)
    {
        double x = pointer.ptPixelLocation.X, y = pointer.ptPixelLocation.Y;
        RECT device, display;
        if (GetPointerDeviceRects(pointer.sourceDevice, &device, &display) != 0
            && device.Width > 0 && device.Height > 0 && display.Width > 0 && display.Height > 0)
        {
            var fineX = display.Left + (pointer.ptHimetricLocation.X - device.Left) * (double)display.Width / device.Width;
            var fineY = display.Top + (pointer.ptHimetricLocation.Y - device.Top) * (double)display.Height / device.Height;
            if (Math.Abs(fineX - x) <= 1 && Math.Abs(fineY - y) <= 1) (x, y) = (fineX, fineY);
        }
        var origin = default(POINT);
        _ = ClientToScreen(Handle, &origin);
        var scale = Scale;
        return new Point((float)((x - origin.X) / scale), (float)((y - origin.Y) / scale));
    }

    /// <summary>When the input happened: its performance counter, or the message's time where it has none.</summary>
    private static TimeSpan TimeOf(in POINTER_INFO pointer) =>
        pointer.PerformanceCount != 0 ? WinClock.FromCounter((long)pointer.PerformanceCount) : MessageTime;

    private static TimeSpan DoubleClickTime => TimeSpan.FromMilliseconds(GetDoubleClickTime());

    /// <summary>The system's double-click rectangle at the window's DPI, in pixels.</summary>
    private (int Width, int Height) DoubleClickRect() =>
        (GetSystemMetricsForDpi(SM_CXDOUBLECLK, _dpi), GetSystemMetricsForDpi(SM_CYDOUBLECLK, _dpi));
}

/// <summary>
/// Counts presses in a row: one more than the last if it is the same button, within the system's double-click time of
/// it and its double-click rectangle around it; otherwise one. Windows counts only two (and only for the mouse, with a
/// class style the backend doesn't set).
/// </summary>
internal struct PressCounter
{
    private PointerButtons _button;
    private TimeSpan _time;
    private POINT _at;

    /// <summary>Which press in a row the last was; 0 before the first.</summary>
    public int Count { get; private set; }

    public int Press(PointerButtons button, POINT at, TimeSpan time, (int Width, int Height) rect, TimeSpan doubleClickTime)
    {
        var inRow = Count > 0 && button == _button && time - _time <= doubleClickTime
            && Math.Abs(at.X - _at.X) <= rect.Width / 2 && Math.Abs(at.Y - _at.Y) <= rect.Height / 2;
        Count = inRow ? Count + 1 : 1;
        (_button, _time, _at) = (button, time, at);
        return Count;
    }
}
