namespace Cis.Platform;

/// <summary>
/// Turns a backend's mouse (or pen) callbacks into a pointer event stream that keeps the platform's promises: a pointer
/// enters before it moves or presses, it does not leave while a button is held (systems report leaving the view
/// mid-drag; the leave is delivered once the last button is released outside), and Up reports a button that went
/// Down.
/// </summary>
/// <remarks>It follows one pointer at a time, as a desktop has one mouse; touches, several at once, are not its kind.</remarks>
internal sealed class PointerTracker(IViewHandler handler)
{
    /// <summary>The pointer id of the mouse (and trackpad); there is one per system.</summary>
    public const long MousePointerId = 1;

    /// <summary>The pointer id of a graphics tablet's pen.</summary>
    public const long PenPointerId = 2;

    private PointerButtons _buttons;
    private bool _hovering;
    private bool _leavePending;
    private PointerType _type;
    private Point _position;

    public PointerButtons Buttons => _buttons;

    public bool IsHovering => _hovering;

    public void Entered(Point position, KeyModifiers modifiers, TimeSpan timestamp, PointerType type = PointerType.Mouse)
    {
        // Back inside before the drag ended: the pointer never left.
        _leavePending = false;
        if (!_hovering) Send(PointerEventKind.Enter, type, position, PointerButtons.None, modifiers, 0, timestamp);
    }

    public void Exited(Point position, KeyModifiers modifiers, TimeSpan timestamp)
    {
        if (!_hovering) return;
        if (_buttons != PointerButtons.None)
        {
            _leavePending = true;
            return;
        }
        Send(PointerEventKind.Leave, _type, position, PointerButtons.None, modifiers, 0, timestamp);
    }

    public void Moved(Point position, PointerType type, KeyModifiers modifiers, float pressure, TimeSpan timestamp)
    {
        if (!_hovering) Send(PointerEventKind.Enter, type, position, PointerButtons.None, modifiers, 0, timestamp);
        Send(PointerEventKind.Move, type, position, PointerButtons.None, modifiers, Pressure(type, pressure), timestamp);
    }

    public void Pressed(PointerButtons button, Point position, PointerType type, KeyModifiers modifiers, float pressure, TimeSpan timestamp,
        int clickCount)
    {
        if (button == PointerButtons.None || (_buttons & button) != 0) return;
        if (!_hovering) Send(PointerEventKind.Enter, type, position, PointerButtons.None, modifiers, 0, timestamp);
        _buttons |= button;
        Send(PointerEventKind.Down, type, position, button, modifiers, Pressure(type, pressure), timestamp, Math.Max(clickCount, 1));
    }

    public void Released(PointerButtons button, Point position, PointerType type, KeyModifiers modifiers, TimeSpan timestamp, int clickCount)
    {
        if ((_buttons & button) == 0) return;
        _buttons &= ~button;
        Send(PointerEventKind.Up, type, position, button, modifiers, 0, timestamp, Math.Max(clickCount, 1));
        if (_buttons == PointerButtons.None && _leavePending)
        {
            _leavePending = false;
            Send(PointerEventKind.Leave, type, position, PointerButtons.None, modifiers, 0, timestamp);
        }
    }

    /// <summary>
    /// The system took the pointer away mid-press (the window lost focus to a system dialog): held buttons are
    /// cancelled and a pending leave delivered.
    /// </summary>
    public void Cancel(TimeSpan timestamp)
    {
        if (_buttons == PointerButtons.None) return;
        _buttons = PointerButtons.None;
        Send(PointerEventKind.Cancel, _type, _position, PointerButtons.None, KeyModifiers.None, 0, timestamp);
        if (_leavePending)
        {
            _leavePending = false;
            Send(PointerEventKind.Leave, _type, _position, PointerButtons.None, KeyModifiers.None, 0, timestamp);
        }
    }

    // Devices without pressure report 0.5 while pressed (see PointerEvent).
    private float Pressure(PointerType type, float pressure) =>
        type == PointerType.Pen ? Math.Clamp(pressure, 0, 1) : _buttons != PointerButtons.None ? 0.5f : 0;

    private void Send(PointerEventKind kind, PointerType type, Point position, PointerButtons changed, KeyModifiers modifiers,
        float pressure, TimeSpan timestamp, int clickCount = 0)
    {
        if (kind == PointerEventKind.Enter) _hovering = true;
        else if (kind == PointerEventKind.Leave) _hovering = false;
        _type = type;
        _position = position;
        var id = type == PointerType.Pen ? PenPointerId : MousePointerId;
        var e = new PointerEvent(kind, type, id, position, _buttons, changed, modifiers, pressure, timestamp, clickCount);
        handler.OnPointer(e);
    }
}
