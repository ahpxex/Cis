namespace Cis.Platform.Linux;

/// <summary>What a tablet's tool is, as its type (<c>zwp_tablet_tool_v2.type</c>) says, for what its contact presses.</summary>
internal enum TabletToolKind : byte
{
    /// <summary>A pen, pencil, brush, airbrush or finger: a pen whose tip in contact is <see cref="PointerButtons.Primary"/>.</summary>
    Pen,

    /// <summary>A pen's eraser end (or an eraser): a pen whose contact is <see cref="PointerButtons.Eraser"/>.</summary>
    Eraser,

    /// <summary>A mouse-shaped tool on the tablet (a puck, a lens): a mouse at absolute positions.</summary>
    Mouse,
}

/// <summary>Where <see cref="TabletToolInput{TTarget}"/> delivers a tool's input: the seat, which routes it to the windows.</summary>
/// <remarks>The calls are those of the <see cref="PointerTracker"/> a window follows its pointer with.</remarks>
internal interface IPenSink<TTarget>
    where TTarget : class
{
    void Entered(TTarget target, PointerType type, Point position, KeyModifiers modifiers, TimeSpan time);

    void Exited(TTarget target, Point position, KeyModifiers modifiers, TimeSpan time);

    /// <summary><paramref name="button"/> went down, as the tool's <paramref name="serial"/>.</summary>
    void Pressed(TTarget target, PointerType type, uint serial, PointerButtons button, Point position, KeyModifiers modifiers, float pressure, TimeSpan time);

    void Released(TTarget target, PointerType type, PointerButtons button, Point position, KeyModifiers modifiers, TimeSpan time);

    void Moved(TTarget target, PointerType type, Point position, KeyModifiers modifiers, float pressure, TimeSpan time);

    /// <summary>The tool left with buttons it will release elsewhere: they are cancelled.</summary>
    void Cancelled(TTarget target, TimeSpan time);
}

/// <summary>
/// One tool of a graphics tablet (<c>zwp_tablet_tool_v2</c>) as the pen the platform's pointer events describe, as
/// macOS and Windows report theirs.
/// </summary>
/// <remarks>
/// <para>
/// A tool's events come in frames (<c>zwp_tablet_tool_v2.frame</c>), each one hardware state: they are gathered and
/// delivered when the frame ends, at the frame's position and time. Coming into proximity over a window
/// (<c>proximity_in</c>) the pen enters it and hovers, going out of proximity or off the window it leaves; its tip in
/// contact (<c>down</c>, <c>up</c>) is <see cref="PointerButtons.Primary"/>, an eraser's
/// <see cref="PointerButtons.Eraser"/>; its barrel buttons are buttons of their own, held in contact or hovering, as
/// GTK maps them: the first (<c>BTN_STYLUS</c>) <see cref="PointerButtons.Secondary"/>, the second (<c>BTN_STYLUS2</c>)
/// <see cref="PointerButtons.Middle"/>, the third (<c>BTN_STYLUS3</c>) <see cref="PointerButtons.Back"/>. A mouse-shaped
/// tool's buttons are the mouse's, and it is a mouse.
/// </para>
/// <para>
/// Pressure is the tool's, 0 to 1, while the tip is in contact (a tool without a pressure axis reports 0.5 then), and
/// 0 hovering, where the protocol may report some below the contact threshold. A frame that presses or releases
/// carries its position in that event; one that only moves or changes the pressure in contact is a move; one with
/// nothing new is none. The tool's tilt, distance, rotation, slider and wheel aren't carried: the platform's pointer
/// events have nothing for them.
/// </para>
/// <para>
/// The compositor releases a tool's buttons before it leaves proximity; one that leaves a window for another with
/// buttons held releases them over the other, so the window it left has them cancelled.
/// </para>
/// </remarks>
internal sealed class TabletToolInput<TTarget>(IPenSink<TTarget> sink)
    where TTarget : class
{
    // The tool's buttons' event codes (linux/input-event-codes.h).
    private const uint BTN_LEFT = 0x110, BTN_RIGHT = 0x111, BTN_MIDDLE = 0x112, BTN_SIDE = 0x113, BTN_EXTRA = 0x114;
    private const uint BTN_FORWARD = 0x115, BTN_BACK = 0x116;
    private const uint BTN_STYLUS3 = 0x149, BTN_STYLUS = 0x14b, BTN_STYLUS2 = 0x14c;

    /// <summary>The largest pressure the protocol reports.</summary>
    public const float MaximumPressure = 65535;

    private enum Change : byte
    {
        ProximityIn,
        ProximityOut,
        Down,
        Up,
        Button,
    }

    private record struct Pending(Change Change, TTarget? Target, uint Serial, PointerButtons Button, bool Pressed);

    // The frame's changes in order, the next to deliver and the end of the frame being delivered; its axes are folded
    // in as they come.
    private readonly List<Pending> _frame = [];
    private int _next;
    private int _frameEnd;
    private Point? _framePosition;
    private float? _framePressure;

    private TTarget? _target;
    private bool _inProximity;
    private Point _position;
    private bool _contact;
    private float _rawPressure;
    private float _deliveredPressure;
    private PointerButtons _held;

    /// <summary>The tool's kind, from its description (<c>type</c>).</summary>
    public TabletToolKind Kind { get; set; }

    /// <summary>Whether the tool has a pressure axis, from its description (<c>capability</c>).</summary>
    public bool HasPressure { get; set; }

    /// <summary>The window the tool is over, as delivered; null out of proximity, or over none of the app's.</summary>
    public TTarget? Target => _target;

    /// <summary>The buttons held, as delivered.</summary>
    public PointerButtons Held => _held;

    private PointerType Type => Kind == TabletToolKind.Mouse ? PointerType.Mouse : PointerType.Pen;

    /// <summary>The tool came into proximity over <paramref name="target"/> (null: a surface not the app's window's), as <paramref name="serial"/>.</summary>
    public void ProximityIn(uint serial, TTarget? target) => _frame.Add(new Pending(Change.ProximityIn, target, serial, default, false));

    public void ProximityOut() => _frame.Add(new Pending(Change.ProximityOut, null, 0, default, false));

    /// <summary>The tip came into contact, as <paramref name="serial"/>.</summary>
    public void Down(uint serial) => _frame.Add(new Pending(Change.Down, null, serial, default, false));

    public void Up() => _frame.Add(new Pending(Change.Up, null, 0, default, false));

    public void Motion(Point position) => _framePosition = position;

    /// <summary>The pressure axis, 0 to <see cref="MaximumPressure"/>.</summary>
    public void Pressure(uint pressure) => _framePressure = pressure;

    /// <summary>The button of event code <paramref name="code"/> went down or up, as <paramref name="serial"/>.</summary>
    public void Button(uint serial, uint code, bool pressed)
    {
        var button = ButtonOf(code);
        if (button != PointerButtons.None) _frame.Add(new Pending(Change.Button, null, serial, button, pressed));
    }

    /// <summary>The button a tool's button of event code <paramref name="code"/> is; none for one it has no meaning for.</summary>
    internal static PointerButtons ButtonOf(uint code) => code switch
    {
        BTN_STYLUS => PointerButtons.Secondary,
        BTN_STYLUS2 => PointerButtons.Middle,
        BTN_STYLUS3 => PointerButtons.Back,
        BTN_LEFT => PointerButtons.Primary,
        BTN_RIGHT => PointerButtons.Secondary,
        BTN_MIDDLE => PointerButtons.Middle,
        BTN_SIDE or BTN_BACK => PointerButtons.Back,
        BTN_EXTRA or BTN_FORWARD => PointerButtons.Forward,
        _ => PointerButtons.None,
    };

    /// <summary>The frame ended at <paramref name="time"/>: its changes are delivered, with the keyboard's <paramref name="modifiers"/>.</summary>
    public void Frame(TimeSpan time, KeyModifiers modifiers)
    {
        var arrived = _framePosition;
        var moved = false;
        if (_framePressure is { } pressure) _rawPressure = pressure;
        _framePosition = null;
        _framePressure = null;
        var pressedOrReleased = false;
        var proximity = false;
        // A frame ended within this one's delivery (a handler dispatching again) goes on from where it is.
        _frameEnd = _frame.Count;
        while (_next < _frameEnd)
        {
            var change = _frame[_next++];
            // The frame's position is the tool's on the window it is over after the frame: leaving the last one, it
            // was still where it was.
            if (change.Change != Change.ProximityOut) moved |= Arrive(ref arrived);
            switch (change.Change)
            {
                case Change.ProximityIn:
                    // Onto another window without leaving the last: it left that one first.
                    if (_inProximity) Leave(modifiers, time);
                    _inProximity = true;
                    _target = change.Target;
                    proximity = true;
                    if (_target is { } entered) sink.Entered(entered, Type, _position, modifiers, time);
                    break;
                case Change.ProximityOut:
                    if (_inProximity) Leave(modifiers, time);
                    proximity = true;
                    break;
                case Change.Down:
                    _contact = true;
                    pressedOrReleased |= Press(Kind == TabletToolKind.Eraser ? PointerButtons.Eraser : PointerButtons.Primary, change.Serial, modifiers, time);
                    break;
                case Change.Up:
                    _contact = false;
                    pressedOrReleased |= Release(Kind == TabletToolKind.Eraser ? PointerButtons.Eraser : PointerButtons.Primary, modifiers, time);
                    break;
                case Change.Button:
                    pressedOrReleased |= change.Pressed ? Press(change.Button, change.Serial, modifiers, time) : Release(change.Button, modifiers, time);
                    break;
            }
        }
        moved |= Arrive(ref arrived);
        if (_next >= _frame.Count)
        {
            _frame.Clear();
            _next = _frameEnd = 0;
        }
        if (pressedOrReleased || proximity || !_inProximity || _target is not { } target) return;
        // Only a change is a move: of place, or of pressure in contact.
        var current = CurrentPressure;
        if (!moved && current == _deliveredPressure) return;
        _deliveredPressure = current;
        sink.Moved(target, Type, _position, modifiers, current, time);
    }

    /// <summary>Moves the tool to the frame's position, if it has one: whether that moved it.</summary>
    private bool Arrive(ref Point? arrived)
    {
        if (arrived is not { } position) return false;
        arrived = null;
        if (position == _position) return false;
        _position = position;
        return true;
    }

    /// <summary>The tool is gone (<c>removed</c>) at <paramref name="now"/>: if it was still in proximity, it leaves.</summary>
    public void Removed(TimeSpan now)
    {
        _frame.Clear();
        _next = _frameEnd = 0;
        _framePosition = null;
        _framePressure = null;
        if (_inProximity) Leave(KeyModifiers.None, now);
        _contact = false;
    }

    /// <summary><paramref name="target"/> is gone (its window closed): the tool is followed on untold until it comes over another.</summary>
    public void Forget(TTarget target)
    {
        if (_target != target) return;
        _target = null;
        _held = PointerButtons.None;
    }

    /// <summary>The pressure now: the tool's in contact (0.5 for one without pressure), 0 hovering.</summary>
    private float CurrentPressure => !_contact ? 0 : HasPressure ? Math.Clamp(_rawPressure / MaximumPressure, 0, 1) : 0.5f;

    private bool Press(PointerButtons button, uint serial, KeyModifiers modifiers, TimeSpan time)
    {
        if ((_held & button) != 0) return false;
        _held |= button;
        var pressure = CurrentPressure;
        _deliveredPressure = pressure;
        if (_target is { } target) sink.Pressed(target, Type, serial, button, _position, modifiers, pressure, time);
        return true;
    }

    private bool Release(PointerButtons button, KeyModifiers modifiers, TimeSpan time)
    {
        if ((_held & button) == 0) return false;
        _held &= ~button;
        _deliveredPressure = CurrentPressure;
        if (_target is { } target) sink.Released(target, Type, button, _position, modifiers, time);
        return true;
    }

    /// <summary>Out of proximity of the window: buttons still held (released elsewhere) are cancelled, and it leaves.</summary>
    private void Leave(KeyModifiers modifiers, TimeSpan time)
    {
        var target = _target;
        var held = _held;
        _inProximity = false;
        _target = null;
        _held = PointerButtons.None;
        _deliveredPressure = 0;
        if (target is null) return;
        if (held != PointerButtons.None) sink.Cancelled(target, time);
        sink.Exited(target, _position, modifiers, time);
    }
}
