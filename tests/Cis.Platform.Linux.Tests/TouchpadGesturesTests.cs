using System.Numerics;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// A touchpad's gestures as the platform's (<see cref="TouchpadGestures{TTarget}"/>): fed the sequences
/// <c>zwp_pointer_gestures_v1</c> sends, without a compositor.
/// </summary>
public sealed class TouchpadGesturesTests
{
    private sealed class Window(string name)
    {
        public override string ToString() => name;
    }

    private sealed class Sink : IGestureSink<Window>
    {
        public readonly List<string> Told = [];
        public readonly List<GestureEvent> Gestures = [];
        public readonly List<ScrollEvent> Scrolls = [];

        public void FingersDown(Window target) => Told.Add($"{target} fingers");

        public void Gesture(Window target, in GestureEvent e)
        {
            Gestures.Add(e);
            Told.Add($"{target} {e.Kind} {e.Phase}");
        }

        public void Scroll(Window target, in ScrollEvent e)
        {
            Scrolls.Add(e);
            Told.Add($"{target} scroll {e.Phase}");
        }
    }

    private readonly Window _a = new("a");
    private readonly Sink _sink = new();
    private readonly TouchpadGestures<Window> _gestures;

    public TouchpadGesturesTests() => _gestures = new TouchpadGestures<Window>(_sink);

    private static TimeSpan Ms(double milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

    [Fact]
    public void A_pinch_is_a_magnification_by_its_change_of_scale_and_a_rotation_by_its_turn()
    {
        _gestures.PinchBegin(_a, new Point(100, 80), KeyModifiers.None, Ms(0));
        _gestures.PinchUpdate(0, 0, 1.5, 0, KeyModifiers.None, Ms(8));
        _gestures.PinchUpdate(0, 0, 1.8, 10, KeyModifiers.Control, Ms(16));
        _gestures.PinchUpdate(0, 0, 1.8, -4, KeyModifiers.None, Ms(24));
        _gestures.PinchEnd(cancelled: false, KeyModifiers.None, Ms(32));

        Assert.Equal(
            ["a fingers", "a Magnify Began", "a Magnify Changed", "a Rotate Began", "a Rotate Changed", "a Magnify Ended", "a Rotate Ended"],
            _sink.Told);
        var g = _sink.Gestures;
        Assert.Equal(0.5f, g[0].Delta, 1e-6f);
        // Zooming by each in turn multiplies to the pinch's scale: 1.5 then 1.8 / 1.5.
        Assert.Equal(0.2f, g[1].Delta, 1e-6f);
        Assert.Equal(1.8f, (1 + g[0].Delta) * (1 + g[1].Delta), 1e-5f);
        // Degrees clockwise to radians clockwise.
        Assert.Equal(MathF.PI / 18, g[2].Delta, 1e-6f);
        Assert.Equal(-4 * MathF.PI / 180, g[3].Delta, 1e-6f);
        Assert.Equal((0f, 0f), (g[4].Delta, g[5].Delta));
        Assert.Equal((KeyModifiers.Control, Ms(16)), (g[1].Modifiers, g[1].Timestamp));
        Assert.False(_gestures.IsPinching);
    }

    [Fact]
    public void A_pinch_is_where_the_pointer_was_moved_by_the_fingers()
    {
        _gestures.PinchBegin(_a, new Point(100, 80), KeyModifiers.None, Ms(0));
        _gestures.PinchUpdate(3, -2, 1.1, 0, KeyModifiers.None, Ms(8));
        _gestures.PinchUpdate(2, 1, 1.2, 5, KeyModifiers.None, Ms(16));
        _gestures.PinchEnd(cancelled: false, KeyModifiers.None, Ms(24));
        Assert.Equal(
            [new Point(103, 78), new Point(105, 79), new Point(105, 79), new Point(105, 79), new Point(105, 79)],
            _sink.Gestures.Select(e => e.Position));
    }

    [Fact]
    public void A_cancelled_pinch_cancels_what_it_began()
    {
        _gestures.PinchBegin(_a, new Point(10, 10), KeyModifiers.None, Ms(0));
        _gestures.PinchUpdate(0, 0, 0.9, 0, KeyModifiers.None, Ms(8));
        _gestures.PinchEnd(cancelled: true, KeyModifiers.None, Ms(16));
        Assert.Equal(["a fingers", "a Magnify Began", "a Magnify Cancelled"], _sink.Told);
    }

    [Fact]
    public void A_pinch_that_changed_nothing_tells_nothing_but_that_the_fingers_came()
    {
        _gestures.PinchBegin(_a, new Point(10, 10), KeyModifiers.None, Ms(0));
        _gestures.PinchUpdate(1, 1, 1, 0, KeyModifiers.None, Ms(8));
        // A scale the compositor can't mean is no change.
        _gestures.PinchUpdate(0, 0, 0, double.NaN, KeyModifiers.None, Ms(16));
        _gestures.PinchEnd(cancelled: false, KeyModifiers.None, Ms(24));
        Assert.Equal(["a fingers"], _sink.Told);
    }

    [Fact]
    public void A_pinch_over_none_of_the_apps_windows_or_a_closed_one_is_told_to_none()
    {
        _gestures.PinchBegin(null, new Point(10, 10), KeyModifiers.None, Ms(0));
        _gestures.PinchUpdate(0, 0, 2, 30, KeyModifiers.None, Ms(8));
        _gestures.PinchEnd(cancelled: false, KeyModifiers.None, Ms(16));
        Assert.Empty(_sink.Told);

        _gestures.PinchBegin(_a, new Point(10, 10), KeyModifiers.None, Ms(20));
        _gestures.PinchUpdate(0, 0, 2, 0, KeyModifiers.None, Ms(28));
        _gestures.Forget(_a);
        _gestures.PinchUpdate(0, 0, 3, 30, KeyModifiers.None, Ms(36));
        _gestures.PinchEnd(cancelled: false, KeyModifiers.None, Ms(44));
        Assert.Equal(["a fingers", "a Magnify Began"], _sink.Told);
    }

    [Fact]
    public void Two_fingers_resting_are_a_scroll_that_may_begin_cancelled_when_they_lift_still()
    {
        _gestures.HoldBegin(_a, 2, new Point(40, 30), KeyModifiers.None, Ms(0));
        _gestures.HoldEnd(cancelled: false, KeyModifiers.None, Ms(300));
        Assert.Equal(["a fingers", "a scroll MayBegin", "a scroll Cancelled"], _sink.Told);
        Assert.All(_sink.Scrolls, e => Assert.Equal((new Point(40, 30), Vector2.Zero, ScrollUnit.Logical, false), (e.Position, e.Delta, e.Unit, e.IsMomentum)));
    }

    [Fact]
    public void Two_resting_fingers_that_move_into_a_scroll_began_it()
    {
        _gestures.HoldBegin(_a, 2, new Point(40, 30), KeyModifiers.None, Ms(0));
        // The fingers move: the hold is cancelled, and the scroll's first frame comes.
        _gestures.HoldEnd(cancelled: true, KeyModifiers.None, Ms(100));
        _gestures.ScrollBegins();
        _gestures.PointerFrame(KeyModifiers.None, Ms(100));
        _gestures.PointerFrame(KeyModifiers.None, Ms(108));
        Assert.Equal(["a fingers", "a scroll MayBegin"], _sink.Told);
    }

    [Fact]
    public void Two_resting_fingers_that_move_into_something_else_cancel_the_scroll()
    {
        _gestures.HoldBegin(_a, 2, new Point(40, 30), KeyModifiers.None, Ms(0));
        _gestures.HoldEnd(cancelled: true, KeyModifiers.None, Ms(100));
        // One finger lifted and the other moves the pointer: its frame begins no scroll.
        _gestures.PointerFrame(KeyModifiers.None, Ms(100));
        Assert.Equal(["a fingers", "a scroll MayBegin", "a scroll Cancelled"], _sink.Told);

        // Or they spread into a pinch.
        _sink.Told.Clear();
        _gestures.HoldBegin(_a, 2, new Point(40, 30), KeyModifiers.None, Ms(200));
        _gestures.HoldEnd(cancelled: true, KeyModifiers.None, Ms(300));
        _gestures.PinchBegin(_a, new Point(40, 30), KeyModifiers.None, Ms(300));
        Assert.Equal(["a fingers", "a scroll MayBegin", "a scroll Cancelled", "a fingers"], _sink.Told);
    }

    [Fact]
    public void One_resting_finger_stops_the_momentum_and_more_than_two_nothing()
    {
        _gestures.HoldBegin(_a, 1, new Point(40, 30), KeyModifiers.None, Ms(0));
        _gestures.HoldEnd(cancelled: false, KeyModifiers.None, Ms(100));
        _gestures.HoldBegin(_a, 3, new Point(40, 30), KeyModifiers.None, Ms(200));
        _gestures.HoldEnd(cancelled: false, KeyModifiers.None, Ms(300));
        Assert.Equal(["a fingers"], _sink.Told);
    }

    [Fact]
    public void A_swipe_stops_the_momentum_and_is_not_delivered()
    {
        _gestures.HoldBegin(_a, 2, new Point(40, 30), KeyModifiers.None, Ms(0));
        _gestures.HoldEnd(cancelled: true, KeyModifiers.None, Ms(50));
        _gestures.SwipeBegin(_a, KeyModifiers.None, Ms(50));
        Assert.Equal(["a fingers", "a scroll MayBegin", "a scroll Cancelled", "a fingers"], _sink.Told);
        _gestures.SwipeBegin(null, KeyModifiers.None, Ms(100));
        Assert.Equal(4, _sink.Told.Count);
    }

    [Fact]
    public void A_closed_window_is_not_told_its_scroll_was_cancelled()
    {
        _gestures.HoldBegin(_a, 2, new Point(40, 30), KeyModifiers.None, Ms(0));
        _gestures.Forget(_a);
        _gestures.HoldEnd(cancelled: false, KeyModifiers.None, Ms(100));
        Assert.Equal(["a fingers", "a scroll MayBegin"], _sink.Told);
    }
}
