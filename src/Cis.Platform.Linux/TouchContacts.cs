namespace Cis.Platform.Linux;

/// <summary>What takes a touch contact that came down on a window.</summary>
internal enum TouchClaim : byte
{
    /// <summary>Nothing: the window takes no input now (it is closing, a dialog of it is up). The contact is followed only to know when it ends.</summary>
    None,

    /// <summary>The window's content: the contact is a pointer of its handler's until it lifts or is cancelled.</summary>
    Content,

    /// <summary>The window's own frame (its title bar or edges), which moves or resizes the window; the handler doesn't see it.</summary>
    Frame,
}

/// <summary>Where <see cref="TouchContacts{TTarget}"/> delivers the contacts: the seat, which routes them to the windows.</summary>
internal interface ITouchSink<TTarget>
    where TTarget : class
{
    /// <summary>
    /// A contact came down on <paramref name="target"/> as the touch <paramref name="serial"/> (<paramref name="e"/>,
    /// a <see cref="PointerEventKind.Down"/>; <paramref name="primary"/> when no other contact was down): what takes it.
    /// The frame acts on it here; the content is told of it next, through <see cref="Followed"/>, once it is recorded as
    /// the content's (so a handler that takes the window's input as it is told has the contact cancelled).
    /// </summary>
    TouchClaim Claim(TTarget target, uint serial, in PointerEvent e, bool primary);

    /// <summary>
    /// A contact <paramref name="claim"/> took (<see cref="TouchClaim.Content"/> or <see cref="TouchClaim.Frame"/>) came
    /// down (the content's only), moved, lifted or was cancelled (<paramref name="e"/>'s kind).
    /// </summary>
    void Followed(TTarget target, TouchClaim claim, in PointerEvent e);
}

/// <summary>
/// A seat's touch screen (<c>wl_touch</c>) as pointer events: each finger a pointer of <see cref="PointerType.Touch"/>
/// from coming down to lifting or being cancelled, as on Windows.
/// </summary>
/// <remarks>
/// <para>
/// The compositor groups a touch screen's events in frames (<c>wl_touch.frame</c>): the contacts that came down,
/// moved and lifted in one hardware scan. They are delivered when the frame ends, in the order they came, so the
/// handler sees every finger of a scan together; a contact that moved more than once in a frame moves once, to where
/// it ended, and one reported again where it was doesn't move.
/// </para>
/// <para>
/// A contact's pointer id is <see cref="PointerIdBase"/> plus the compositor's id, which it reuses for later contacts
/// (each a pointer of its own from Down to Up). Its buttons are <see cref="PointerButtons.Primary"/> while down, its
/// pressure 0.5 (<c>wl_touch</c> reports none), it lifts where it last was (<c>wl_touch.up</c> has no position), and
/// it has no hovering, Enter or Leave. The primary contact is the one that came down while no other was (as GTK takes
/// the one emulating the pointer, and Windows its primary contact); only its taps are counted in a row, by the same time
/// and distance as the mouse's presses, so a double tap is a double click. The shape and orientation of a contact
/// (<c>wl_touch.shape</c>, <c>orientation</c>) aren't carried: the platform's pointer events have nothing for them.
/// </para>
/// <para>
/// When the compositor takes the touches for a gesture of its own (<c>wl_touch.cancel</c>), every contact down is
/// cancelled where it last was, and what came of the unfinished frame is dropped. A handler may end contacts as it is
/// told of one (closing its window, taking its input with a dialog, which cancels them), or dispatch the connection's
/// events again: the frame's events are still delivered in order, each once.
/// </para>
/// </remarks>
internal sealed class TouchContacts<TTarget>(ITouchSink<TTarget> sink, TimeSpan tapTime, float tapDistance)
    where TTarget : class
{
    /// <summary>What a contact's pointer id starts from: the compositor's id is added, apart from the mouse's and the pen's.</summary>
    public const long PointerIdBase = 0x1_0000;

    /// <summary>The pressure of a contact down: the touch screen reports none (see <see cref="PointerEvent.Pressure"/>).</summary>
    public const float ContactPressure = 0.5f;

    private enum Kind : byte
    {
        Down,
        Motion,
        Up,
    }

    private record struct Pending(Kind Kind, int Id, TTarget? Target, uint Serial, Point Position, TimeSpan Time);

    private record struct Contact(int Id, TTarget? Target, TouchClaim Claim, Point Position, bool Primary);

    private readonly List<Pending> _pending = [];
    // The next pending event to deliver, and the end of the frame being delivered: a frame delivered within another's
    // delivery (a handler dispatching again) goes on from where it is.
    private int _next;
    private int _frameEnd;
    private readonly List<Contact> _contacts = [];
    private PressCounter _taps;

    /// <summary>The contacts down, as delivered.</summary>
    public int Count => _contacts.Count;

    /// <summary>A contact <paramref name="id"/> came down at <paramref name="position"/> on <paramref name="target"/> (null: not a window of the app's).</summary>
    public void Down(uint serial, TimeSpan time, TTarget? target, int id, Point position) =>
        _pending.Add(new Pending(Kind.Down, id, target, serial, position, time));

    /// <summary>The contact <paramref name="id"/> moved to <paramref name="position"/>, on the surface it came down on.</summary>
    public void Motion(TimeSpan time, int id, Point position)
    {
        // Moved again in the same frame, with nothing else of it since: one move, to where it ended.
        for (var i = _pending.Count - 1; i >= _next; i--)
        {
            if (_pending[i].Id != id) continue;
            if (_pending[i].Kind == Kind.Motion)
            {
                _pending[i] = _pending[i] with { Position = position, Time = time };
                return;
            }
            break;
        }
        _pending.Add(new Pending(Kind.Motion, id, null, 0, position, time));
    }

    /// <summary>The contact <paramref name="id"/> lifted.</summary>
    public void Up(uint serial, TimeSpan time, int id) => _pending.Add(new Pending(Kind.Up, id, null, serial, default, time));

    /// <summary>The frame ended: its contacts are delivered, with the keyboard's <paramref name="modifiers"/>.</summary>
    public void Frame(KeyModifiers modifiers)
    {
        _frameEnd = _pending.Count;
        while (_next < _frameEnd)
        {
            var pending = _pending[_next++];
            switch (pending.Kind)
            {
                case Kind.Down:
                    DeliverDown(pending, modifiers);
                    break;
                case Kind.Motion:
                    DeliverMotion(pending, modifiers);
                    break;
                case Kind.Up:
                    DeliverUp(pending, modifiers);
                    break;
            }
        }
        // Everything came out (a nested delivery may have taken the rest): the buffer starts again.
        if (_next >= _pending.Count)
        {
            _pending.Clear();
            _next = _frameEnd = 0;
        }
    }

    /// <summary>
    /// The compositor took the touches (<c>wl_touch.cancel</c>), or the seat lost its touch screen: every contact down
    /// is cancelled where it last was, and the unfinished frame is dropped.
    /// </summary>
    public void Cancel(TimeSpan now)
    {
        _pending.Clear();
        _next = _frameEnd = 0;
        while (_contacts.Count > 0)
        {
            var contact = _contacts[^1];
            _contacts.RemoveAt(_contacts.Count - 1);
            Tell(contact, PointerEventKind.Cancel, contact.Position, KeyModifiers.None, now, 0);
        }
    }

    /// <summary>
    /// <paramref name="target"/> stopped taking input (a dialog of it came up): its contacts are cancelled, and followed
    /// on untold until they lift.
    /// </summary>
    public void CancelOn(TTarget target, TimeSpan now)
    {
        for (var i = 0; i < _contacts.Count; i++)
        {
            var contact = _contacts[i];
            if (contact.Target != target || contact.Claim == TouchClaim.None) continue;
            _contacts[i] = contact with { Claim = TouchClaim.None };
            Tell(contact, PointerEventKind.Cancel, contact.Position, KeyModifiers.None, now, 0);
            // The handler may have changed the contacts: start over (those cancelled are told no more).
            i = -1;
        }
    }

    /// <summary><paramref name="target"/> is gone (its window closed): its contacts and those coming are followed on untold.</summary>
    public void Forget(TTarget target)
    {
        for (var i = 0; i < _contacts.Count; i++)
        {
            if (_contacts[i].Target == target) _contacts[i] = _contacts[i] with { Target = null, Claim = TouchClaim.None };
        }
        for (var i = _next; i < _pending.Count; i++)
        {
            if (_pending[i].Target == target) _pending[i] = _pending[i] with { Target = null };
        }
    }

    private void DeliverDown(in Pending pending, KeyModifiers modifiers)
    {
        // The id came down again without lifting (an up the compositor never sent): the old contact ends first.
        if (IndexOf(pending.Id) is var old and >= 0)
        {
            var stale = _contacts[old];
            _contacts.RemoveAt(old);
            Tell(stale, PointerEventKind.Cancel, stale.Position, modifiers, pending.Time, 0);
        }
        var primary = _contacts.Count == 0;
        var count = primary ? _taps.Press(PointerButtons.Primary, pending.Position, pending.Time, tapTime, tapDistance) : 1;
        _contacts.Add(new Contact(pending.Id, pending.Target, TouchClaim.None, pending.Position, primary));
        if (pending.Target is not { } target) return;
        var e = new PointerEvent(PointerEventKind.Down, PointerType.Touch, PointerIdBase + pending.Id, pending.Position, PointerButtons.Primary,
            PointerButtons.Primary, modifiers, ContactPressure, pending.Time, count);
        var claim = sink.Claim(target, pending.Serial, e, primary);
        // What the frame did may have ended the contact (the window closed): only one still down, and still the
        // window's, is claimed.
        if (claim == TouchClaim.None || IndexOf(pending.Id) is not (var index and >= 0) || _contacts[index].Target != target) return;
        _contacts[index] = _contacts[index] with { Claim = claim };
        if (claim == TouchClaim.Content) sink.Followed(target, claim, e);
    }

    private void DeliverMotion(in Pending pending, KeyModifiers modifiers)
    {
        if (IndexOf(pending.Id) is not (var index and >= 0)) return;
        var contact = _contacts[index];
        // Reported again where it was: no move.
        if (contact.Position == pending.Position) return;
        _contacts[index] = contact with { Position = pending.Position };
        Tell(contact, PointerEventKind.Move, pending.Position, modifiers, pending.Time, 0);
    }

    private void DeliverUp(in Pending pending, KeyModifiers modifiers)
    {
        if (IndexOf(pending.Id) is not (var index and >= 0)) return;
        var contact = _contacts[index];
        _contacts.RemoveAt(index);
        Tell(contact, PointerEventKind.Up, contact.Position, modifiers, pending.Time, contact.Primary ? Math.Max(_taps.Count, 1) : 1);
    }

    /// <summary>Tells the sink of a move, lift or cancel of <paramref name="contact"/>, if something took it.</summary>
    private void Tell(in Contact contact, PointerEventKind kind, Point position, KeyModifiers modifiers, TimeSpan time, int clickCount)
    {
        if (contact.Claim == TouchClaim.None || contact.Target is not { } target) return;
        var down = kind == PointerEventKind.Move;
        var e = new PointerEvent(kind, PointerType.Touch, PointerIdBase + contact.Id, position, down ? PointerButtons.Primary : PointerButtons.None,
            kind == PointerEventKind.Up ? PointerButtons.Primary : PointerButtons.None, modifiers, down ? ContactPressure : 0, time, clickCount);
        sink.Followed(target, contact.Claim, e);
    }

    private int IndexOf(int id)
    {
        for (var i = 0; i < _contacts.Count; i++)
        {
            if (_contacts[i].Id == id) return i;
        }
        return -1;
    }
}
