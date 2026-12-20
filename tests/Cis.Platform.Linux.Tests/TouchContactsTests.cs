using Cis.Testing;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// A touch screen's fingers as pointers (<see cref="TouchContacts{TTarget}"/>): fed the protocol's event sequences,
/// frames and all, as <c>wl_touch</c> sends them, without a compositor.
/// </summary>
public sealed class TouchContactsTests
{
    private static readonly TimeSpan s_tapTime = TimeSpan.FromMilliseconds(400);
    private const float TapDistance = 5;

    private sealed class Window(string name)
    {
        public override string ToString() => name;
    }

    private readonly record struct Told(Window Target, PointerEvent Event, TouchClaim Claim);

    private readonly record struct Claimed(Window Target, PointerEvent Event, uint Serial, bool Primary);

    private sealed class Sink : ITouchSink<Window>
    {
        /// <summary>What the contacts' coming down was asked of the sink.</summary>
        public readonly List<Claimed> Claims = [];

        /// <summary>What the windows were told: the content's contacts coming down, and what took them moving, lifting, cancelled.</summary>
        public readonly List<Told> Told = [];

        /// <summary>What a contact coming down is taken by; the content's unless said.</summary>
        public Func<Window, PointerEvent, bool, TouchClaim> Claim = (_, _, _) => TouchClaim.Content;

        public Action<Window, PointerEvent>? OnTold;

        TouchClaim ITouchSink<Window>.Claim(Window target, uint serial, in PointerEvent e, bool primary)
        {
            Claims.Add(new Claimed(target, e, serial, primary));
            return Claim(target, e, primary);
        }

        public void Followed(Window target, TouchClaim claim, in PointerEvent e)
        {
            Told.Add(new Told(target, e, claim));
            OnTold?.Invoke(target, e);
        }

        public string Describe() => string.Join("; ", Told.Select(t => $"{t.Target} {t.Event.Kind} {t.Event.PointerId - TouchContacts<Window>.PointerIdBase}"));
    }

    private readonly Window _a = new("a");
    private readonly Window _b = new("b");
    private readonly Sink _sink = new();
    private readonly TouchContacts<Window> _touches;

    public TouchContactsTests() => _touches = new TouchContacts<Window>(_sink, s_tapTime, TapDistance);

    private static TimeSpan Ms(double milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

    [Fact]
    public void A_tap_is_a_press_and_a_release_of_a_touch_pointer_of_its_own()
    {
        _touches.Down(17, Ms(10), _a, 3, new Point(40, 50));
        _touches.Frame(KeyModifiers.Shift);
        _touches.Up(18, Ms(60), 3);
        _touches.Frame(KeyModifiers.None);

        Assert.Equal(2, _sink.Told.Count);
        var claimed = Assert.Single(_sink.Claims);
        Assert.Equal((17u, true), (claimed.Serial, claimed.Primary));
        var down = _sink.Told[0];
        Assert.Same(_a, down.Target);
        Assert.Equal(claimed.Event, down.Event);
        Assert.Equal(new PointerEvent(PointerEventKind.Down, PointerType.Touch, TouchContacts<Window>.PointerIdBase + 3, new Point(40, 50),
            PointerButtons.Primary, PointerButtons.Primary, KeyModifiers.Shift, 0.5f, Ms(10), 1), down.Event);
        var up = _sink.Told[1];
        Assert.Equal(TouchClaim.Content, up.Claim);
        // A lift has no position of its own: where the finger last was.
        Assert.Equal(new PointerEvent(PointerEventKind.Up, PointerType.Touch, TouchContacts<Window>.PointerIdBase + 3, new Point(40, 50),
            PointerButtons.None, PointerButtons.Primary, KeyModifiers.None, 0, Ms(60), 1), up.Event);
        Assert.Equal(0, _touches.Count);
    }

    [Fact]
    public void Nothing_is_delivered_until_the_frame_ends()
    {
        _touches.Down(1, Ms(0), _a, 0, new Point(1, 1));
        _touches.Motion(Ms(5), 0, new Point(2, 2));
        Assert.Empty(_sink.Told);
        _touches.Frame(KeyModifiers.None);
        Assert.Equal([PointerEventKind.Down, PointerEventKind.Move], _sink.Told.Select(t => t.Event.Kind));
    }

    [Fact]
    public void Fingers_of_one_scan_come_in_order_and_only_the_first_down_is_primary()
    {
        _touches.Down(1, Ms(0), _a, 0, new Point(10, 10));
        _touches.Down(2, Ms(0), _a, 1, new Point(100, 10));
        _touches.Frame(KeyModifiers.None);
        _touches.Motion(Ms(8), 0, new Point(12, 10));
        _touches.Motion(Ms(8), 1, new Point(98, 10));
        _touches.Frame(KeyModifiers.None);
        _touches.Up(3, Ms(16), 0);
        _touches.Frame(KeyModifiers.None);
        // The first lifted: a finger coming down now isn't primary, as one is still down.
        _touches.Down(4, Ms(20), _a, 2, new Point(50, 50));
        _touches.Frame(KeyModifiers.None);

        Assert.Equal("a Down 0; a Down 1; a Move 0; a Move 1; a Up 0; a Down 2", _sink.Describe());
        Assert.Equal([true, false, false], _sink.Claims.Select(c => c.Primary));
        var moves = _sink.Told.Where(t => t.Event.Kind == PointerEventKind.Move).Select(t => t.Event).ToList();
        Assert.All(moves, e => Assert.Equal((PointerButtons.Primary, 0.5f), (e.Buttons, e.Pressure)));
        Assert.Equal([new Point(12, 10), new Point(98, 10)], moves.Select(e => e.Position));
        Assert.Equal(2, _touches.Count);
    }

    [Fact]
    public void A_finger_moved_twice_in_a_frame_moves_once_and_one_reported_where_it_was_not_at_all()
    {
        _touches.Down(1, Ms(0), _a, 0, new Point(10, 10));
        _touches.Frame(KeyModifiers.None);
        _touches.Motion(Ms(4), 0, new Point(11, 10));
        _touches.Motion(Ms(6), 0, new Point(13, 12));
        _touches.Frame(KeyModifiers.None);
        _touches.Motion(Ms(10), 0, new Point(13, 12));
        _touches.Frame(KeyModifiers.None);

        var moves = _sink.Told.Where(t => t.Event.Kind == PointerEventKind.Move).ToList();
        var move = Assert.Single(moves);
        Assert.Equal(new Point(13, 12), move.Event.Position);
        Assert.Equal(Ms(6), move.Event.Timestamp);
    }

    [Fact]
    public void Taps_of_the_primary_finger_in_a_row_count_as_clicks_and_others_are_single()
    {
        void Tap(double at, int id, Point where)
        {
            _touches.Down(1, Ms(at), _a, id, where);
            _touches.Frame(KeyModifiers.None);
            _touches.Up(2, Ms(at + 50), id);
            _touches.Frame(KeyModifiers.None);
        }
        Tap(0, 0, new Point(20, 20));
        Tap(200, 0, new Point(23, 18));
        Tap(400, 0, new Point(21, 21));
        // Too far from the last: a new row.
        Tap(600, 0, new Point(60, 20));
        // Too late after the last: a new row.
        Tap(1500, 0, new Point(60, 20));

        var downs = _sink.Told.Where(t => t.Event.Kind == PointerEventKind.Down).Select(t => t.Event.ClickCount);
        var ups = _sink.Told.Where(t => t.Event.Kind == PointerEventKind.Up).Select(t => t.Event.ClickCount);
        Assert.Equal([1, 2, 3, 1, 1], downs);
        Assert.Equal([1, 2, 3, 1, 1], ups);

        // A second finger's taps, while the first is down, aren't counted in a row.
        _sink.Told.Clear();
        _touches.Down(1, Ms(2000), _a, 0, new Point(20, 20));
        _touches.Frame(KeyModifiers.None);
        Tap(2010, 1, new Point(80, 80));
        Tap(2100, 1, new Point(80, 80));
        Assert.Equal([1, 1, 1], _sink.Told.Where(t => t.Event.Kind == PointerEventKind.Down).Select(t => t.Event.ClickCount));
    }

    [Fact]
    public void A_cancel_ends_every_finger_where_it_was_and_drops_the_unfinished_frame()
    {
        _touches.Down(1, Ms(0), _a, 0, new Point(10, 10));
        _touches.Down(2, Ms(0), _b, 1, new Point(30, 30));
        _touches.Frame(KeyModifiers.None);
        _touches.Motion(Ms(5), 0, new Point(15, 10));
        _touches.Frame(KeyModifiers.None);
        // The compositor takes the touches for its own gesture in the middle of a scan.
        _touches.Motion(Ms(10), 1, new Point(35, 30));
        _touches.Down(3, Ms(10), _a, 2, new Point(70, 70));
        _sink.Told.Clear();
        _touches.Cancel(Ms(12));

        Assert.Equal(2, _sink.Told.Count);
        Assert.All(_sink.Told, t => Assert.Equal(PointerEventKind.Cancel, t.Event.Kind));
        Assert.Equal(
            [(_b, new Point(30, 30)), (_a, new Point(15, 10))],
            _sink.Told.Select(t => (t.Target, t.Event.Position)));
        Assert.All(_sink.Told, t => Assert.Equal((PointerButtons.None, PointerButtons.None, 0f), (t.Event.Buttons, t.Event.ChangedButton, t.Event.Pressure)));
        Assert.Equal(0, _touches.Count);

        // No further events come of that touch session; an id may be reused for a new finger.
        _sink.Told.Clear();
        _touches.Up(4, Ms(20), 0);
        _touches.Frame(KeyModifiers.None);
        Assert.Empty(_sink.Told);
        _touches.Down(5, Ms(30), _a, 0, new Point(5, 5));
        _touches.Frame(KeyModifiers.None);
        Assert.Equal("a Down 0", _sink.Describe());
        Assert.True(_sink.Claims[^1].Primary);
    }

    [Fact]
    public void A_finger_the_frame_took_follows_to_the_frame_and_one_nothing_took_is_not_followed()
    {
        _sink.Claim = (_, _, primary) => primary ? TouchClaim.Frame : TouchClaim.None;
        _touches.Down(1, Ms(0), _a, 0, new Point(10, 5));
        _touches.Down(1, Ms(0), _a, 1, new Point(50, 5));
        _touches.Frame(KeyModifiers.None);
        _touches.Motion(Ms(8), 0, new Point(30, 5));
        _touches.Motion(Ms(8), 1, new Point(70, 5));
        _touches.Frame(KeyModifiers.None);
        _touches.Up(2, Ms(16), 0);
        _touches.Up(3, Ms(16), 1);
        _touches.Frame(KeyModifiers.None);

        // The frame acted on the primary finger as it was claimed; the content isn't told of it, nor of the other at all.
        Assert.Equal(2, _sink.Claims.Count);
        Assert.Equal("a Move 0; a Up 0", _sink.Describe());
        Assert.All(_sink.Told, t => Assert.Equal(TouchClaim.Frame, t.Claim));
    }

    [Fact]
    public void A_window_whose_input_is_taken_has_its_fingers_cancelled_and_told_no_more()
    {
        _touches.Down(1, Ms(0), _a, 0, new Point(10, 10));
        _touches.Down(2, Ms(0), _b, 1, new Point(20, 20));
        _touches.Frame(KeyModifiers.None);
        _sink.Told.Clear();

        _touches.CancelOn(_a, Ms(5));
        Assert.Equal("a Cancel 0", _sink.Describe());

        _touches.Motion(Ms(8), 0, new Point(12, 10));
        _touches.Motion(Ms(8), 1, new Point(22, 20));
        _touches.Up(3, Ms(12), 0);
        _touches.Frame(KeyModifiers.None);
        Assert.Equal("a Cancel 0; b Move 1", _sink.Describe());
        // The finger on b is still down: one coming down isn't primary.
        _touches.Down(4, Ms(20), _a, 2, new Point(5, 5));
        _touches.Frame(KeyModifiers.None);
        Assert.False(_sink.Claims[^1].Primary);
    }

    [Fact]
    public void A_closed_window_is_told_nothing_of_its_fingers_even_those_of_the_unfinished_frame()
    {
        _touches.Down(1, Ms(0), _a, 0, new Point(10, 10));
        _touches.Frame(KeyModifiers.None);
        _touches.Down(2, Ms(5), _a, 1, new Point(30, 30));
        _touches.Down(3, Ms(5), _b, 2, new Point(60, 60));
        _sink.Told.Clear();

        _touches.Forget(_a);
        _touches.Frame(KeyModifiers.None);
        _touches.Motion(Ms(8), 0, new Point(11, 10));
        _touches.Up(4, Ms(10), 1);
        _touches.Frame(KeyModifiers.None);
        _touches.Cancel(Ms(20));

        Assert.Equal("b Down 2; b Cancel 2", _sink.Describe());
        // The forgotten fingers were still down: b's wasn't the first.
        Assert.False(_sink.Claims[^1].Primary);
    }

    [Fact]
    public void A_finger_on_no_window_of_the_apps_is_followed_untold()
    {
        _touches.Down(1, Ms(0), null, 0, new Point(10, 10));
        _touches.Frame(KeyModifiers.None);
        _touches.Down(2, Ms(5), _a, 1, new Point(30, 30));
        _touches.Frame(KeyModifiers.None);
        _touches.Up(3, Ms(10), 0);
        _touches.Frame(KeyModifiers.None);
        Assert.Equal("a Down 1", _sink.Describe());
        Assert.False(Assert.Single(_sink.Claims).Primary);
    }

    [Fact]
    public void An_id_that_comes_down_again_without_lifting_ends_the_old_finger_first()
    {
        _touches.Down(1, Ms(0), _a, 4, new Point(10, 10));
        _touches.Frame(KeyModifiers.None);
        _touches.Down(2, Ms(5), _a, 4, new Point(40, 40));
        _touches.Frame(KeyModifiers.None);
        Assert.Equal("a Down 4; a Cancel 4; a Down 4", _sink.Describe());
        Assert.Equal(new Point(10, 10), _sink.Told[1].Event.Position);
        Assert.True(_sink.Claims[^1].Primary);
        Assert.Equal(1, _touches.Count);
    }

    [Fact]
    public void A_frame_delivered_while_another_is_being_delivered_keeps_the_order_and_delivers_each_once()
    {
        // The handler of the first finger dispatches the connection again, which ends the next frame.
        _sink.OnTold = (_, e) =>
        {
            if (e.Kind != PointerEventKind.Down || e.PointerId != TouchContacts<Window>.PointerIdBase) return;
            _touches.Motion(Ms(8), 0, new Point(11, 10));
            _touches.Frame(KeyModifiers.None);
        };
        _touches.Down(1, Ms(0), _a, 0, new Point(10, 10));
        _touches.Down(2, Ms(0), _a, 1, new Point(20, 10));
        _touches.Frame(KeyModifiers.None);
        Assert.Equal("a Down 0; a Down 1; a Move 0", _sink.Describe());

        _touches.Up(3, Ms(16), 1);
        _touches.Frame(KeyModifiers.None);
        Assert.Equal("a Down 0; a Down 1; a Move 0; a Up 1", _sink.Describe());
    }

    [Fact]
    public void A_handler_that_cancels_the_touches_while_a_frame_is_delivered_ends_the_frame_there()
    {
        _sink.OnTold = (_, e) =>
        {
            if (e.Kind == PointerEventKind.Down) _touches.Cancel(Ms(1));
        };
        _touches.Down(1, Ms(0), _a, 0, new Point(10, 10));
        _touches.Down(2, Ms(0), _a, 1, new Point(20, 10));
        _touches.Frame(KeyModifiers.None);
        Assert.Equal("a Down 0; a Cancel 0", _sink.Describe());
        Assert.Equal(0, _touches.Count);
    }

    [Fact]
    public void A_handler_that_takes_its_windows_input_as_a_finger_comes_down_has_that_finger_cancelled()
    {
        // A press handler opens a dialog, which cancels the window's fingers.
        _sink.OnTold = (target, e) =>
        {
            if (e.Kind == PointerEventKind.Down) _touches.CancelOn(target, Ms(1));
        };
        _touches.Down(1, Ms(0), _a, 0, new Point(10, 10));
        _touches.Frame(KeyModifiers.None);
        _touches.Up(2, Ms(30), 0);
        _touches.Frame(KeyModifiers.None);
        Assert.Equal("a Down 0; a Cancel 0", _sink.Describe());
    }

    [Fact]
    public void Steady_frames_of_moving_fingers_allocate_nothing()
    {
        var sink = new CountingSink();
        var touches = new TouchContacts<Window>(sink, s_tapTime, TapDistance);
        touches.Down(1, Ms(0), _a, 0, new Point(0, 0));
        touches.Down(1, Ms(0), _a, 1, new Point(100, 0));
        touches.Frame(KeyModifiers.None);
        var x = 0f;
        void Scan()
        {
            for (var i = 0; i < 100; i++)
            {
                x += 1;
                touches.Motion(Ms(x), 0, new Point(x, 0));
                touches.Motion(Ms(x), 1, new Point(100 + x, 0));
                touches.Frame(KeyModifiers.None);
            }
        }
        Scan();
        Assert.Equal(0, Allocations.Measure(Scan));
        Assert.True(sink.Moves > 0);
    }

    private sealed class CountingSink : ITouchSink<Window>
    {
        public int Moves;

        public TouchClaim Claim(Window target, uint serial, in PointerEvent e, bool primary) => TouchClaim.Content;

        public void Followed(Window target, TouchClaim claim, in PointerEvent e) => Moves++;
    }
}
