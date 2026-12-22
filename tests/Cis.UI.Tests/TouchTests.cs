using System.Numerics;
using Cis.Platform;
using Cis.Testing;

namespace Cis.UI.Tests;

/// <summary>
/// How the window turns a touch screen's fingers into what a trackpad sends: a drag scrolls what is under it and coasts
/// on after it, a tap still clicks, what takes drags itself keeps them, and two fingers pinch and turn.
/// </summary>
public class TouchTests
{
    // Touch contacts' ids, as the Linux and Windows backends number them.
    private const long Finger = 0x10000;
    private const long Second = 0x10001;
    private const long Third = 0x10002;

    private static readonly TimeSpan s_step = TimeSpan.FromMilliseconds(10);

    private static void Touch(UIHarness ui, PointerEventKind kind, float x, float y, long id = Finger)
    {
        var buttons = kind is PointerEventKind.Up or PointerEventKind.Cancel ? PointerButtons.None : PointerButtons.Primary;
        var changed = kind is PointerEventKind.Down or PointerEventKind.Up ? PointerButtons.Primary : PointerButtons.None;
        ui.Pointer(kind, x, y, buttons, changed, id, PointerType.Touch);
    }

    private static void Down(UIHarness ui, float x, float y, long id = Finger) => Touch(ui, PointerEventKind.Down, x, y, id);

    private static void Up(UIHarness ui, float x, float y, long id = Finger) => Touch(ui, PointerEventKind.Up, x, y, id);

    /// <summary>Moves a finger, <see cref="s_step"/> after its last event.</summary>
    private static void Move(UIHarness ui, float x, float y, long id = Finger)
    {
        ui.Platform.AdvanceTime(s_step);
        Touch(ui, PointerEventKind.Move, x, y, id);
    }

    /// <summary>A scroll view 100 tall over a stack of rows 30 tall (with what <paramref name="row"/> makes for each), in a window 200 by 150.</summary>
    private static (UIHarness Ui, ScrollView Scroll) OpenList(Func<int, Element> row, int rows = 10, bool checkFrames = true)
    {
        var stack = new StackPanel();
        for (var i = 0; i < rows; i++) stack.Add(row(i));
        var scroll = new ScrollView(stack) { Height = 100, VerticalAlignment = Alignment.Start };
        var ui = new UIHarness(scroll, new Size(200, 150), checkFrames: checkFrames);
        ui.Frames();
        return (ui, scroll);
    }

    private static TestBox Row(int i, List<string> log) =>
        new TestBox(50, 30) { Background = i % 2 == 0 ? Colors.Red : Colors.Blue }.Listen(log, $"row {i}");

    [Fact]
    public void A_finger_dragged_over_a_list_scrolls_it_with_the_content_under_the_finger_and_presses_nothing()
    {
        var log = new List<string>();
        var (ui, scroll) = OpenList(i => Row(i, log));
        using var _ = ui;
        Down(ui, 50, 80);
        // Held back: the row under the finger hears nothing yet.
        Assert.Empty(log);
        // Past the threshold (4) by 16: the content moves by that much, not jumping by the threshold.
        Move(ui, 50, 60);
        ui.Frames();
        Assert.Equal(new Point(0, 16), scroll.Offset);
        // From there on, exactly with the finger, both ways.
        Move(ui, 50, 30);
        Move(ui, 50, 40);
        ui.Frames();
        Assert.Equal(new Point(0, 36), scroll.Offset);
        // Rested before lifting: nothing to throw, so it stays where the finger left it.
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(200));
        Up(ui, 50, 40);
        ui.Settle();
        Assert.Equal(new Point(0, 36), scroll.Offset);
        // The rows saw only the scroll pass on its way to the scroll view: no press, move or release.
        Assert.DoesNotContain(log, entry => entry.EndsWith(" down", StringComparison.Ordinal) || entry.EndsWith(" up", StringComparison.Ordinal) ||
            entry.EndsWith(" move", StringComparison.Ordinal));
        Assert.Contains("row 2 scroll", log);
    }

    [Fact]
    public void A_scroll_thrown_by_a_finger_coasts_on_slowing_and_reaches_the_end_or_stops()
    {
        var surface = new Surface();
        using var ui = new UIHarness(surface, new Size(200, 150));
        ui.Frames();
        Down(ui, 100, 120);
        for (var y = 110; y >= 60; y -= 10) Move(ui, 100, y);
        Up(ui, 100, 60);
        ui.Settle(1000 / 60.0);
        var scrolls = surface.Scrolls;
        // The finger's scroll: began, changed, ended, the content following the finger.
        var finger = scrolls.Where(s => !s.Momentum).ToList();
        Assert.Equal(GesturePhase.Began, finger[0].Phase);
        Assert.All(finger.Skip(1).SkipLast(1), s => Assert.Equal(GesturePhase.Changed, s.Phase));
        Assert.Equal(GesturePhase.Ended, finger[^1].Phase);
        Assert.Equal(Vector2.Zero, finger[^1].Delta);
        Assert.Equal(56, finger.Sum(s => s.Delta.Y), 3);
        Assert.All(finger, s => Assert.Equal(0, s.Delta.X));
        // Then its momentum, from a finger moving 1000 units a second: began, changed and ended, each step smaller.
        var momentum = scrolls.Where(s => s.Momentum).ToList();
        Assert.True(momentum.Count > 10, $"{momentum.Count} momentum steps.");
        Assert.Equal(GesturePhase.Began, momentum[0].Phase);
        Assert.All(momentum.Skip(1).SkipLast(1), s => Assert.Equal(GesturePhase.Changed, s.Phase));
        Assert.Equal(GesturePhase.Ended, momentum[^1].Phase);
        for (var i = 1; i < momentum.Count - 1; i++) Assert.True(momentum[i].Delta.Y <= momentum[i - 1].Delta.Y, $"Step {i} grew.");
        // GTK's friction coasts about speed × τ (250) on, a little less as it stops short of resting.
        var coasted = momentum.Sum(s => s.Delta.Y);
        Assert.InRange(coasted, 200, 260);
        Assert.False(ui.View.IsFrameRequested, ui.Window.DescribeFrameRequests());
    }

    [Fact]
    public void A_fling_stops_at_the_end_of_the_list_and_a_touch_stops_it_without_tapping()
    {
        var log = new List<string>();
        var (ui, scroll) = OpenList(i => Row(i, log), rows: 40);
        using var _ = ui;
        Down(ui, 50, 90);
        for (var y = 80; y >= 30; y -= 10) Move(ui, 50, y);
        Up(ui, 50, 30);
        for (var i = 0; i < 5; i++) ui.Session.Frame();
        var coasting = scroll.Offset.Y;
        Assert.True(coasting > 46, $"At {coasting}.");
        // A finger on the list stops it where it is, and lifting it taps nothing.
        Down(ui, 50, 50);
        for (var i = 0; i < 5; i++) ui.Session.Frame();
        Assert.Equal(coasting, scroll.Offset.Y);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(50));
        Up(ui, 50, 50);
        ui.Settle();
        Assert.Equal(coasting, scroll.Offset.Y);
        Assert.DoesNotContain(log, entry => entry.EndsWith(" down", StringComparison.Ordinal) || entry.EndsWith(" up", StringComparison.Ordinal));
        // Thrown hard near the end, it stops there, asking for no more frames than its last.
        scroll.Offset = new Point(0, scroll.MaxOffset.Y - 60);
        ui.Frames();
        Down(ui, 50, 95);
        for (var y = 75; y >= 15; y -= 20) Move(ui, 50, y);
        Up(ui, 50, 15);
        ui.Settle(1000 / 60.0);
        Assert.Equal(scroll.MaxOffset, scroll.Offset);
    }

    [Fact]
    public void A_tap_on_a_button_in_a_list_clicks_it_and_a_drag_from_it_scrolls_cancelling_its_press()
    {
        var clicks = new int[10];
        var buttons = new Button[10];
        var (ui, scroll) = OpenList(i =>
        {
            buttons[i] = new Button($"Item {i}") { Height = 30, Padding = new Thickness(12, 4) };
            buttons[i].Click += () => clicks[i]++;
            return buttons[i];
        });
        using var _ = ui;
        // A tap, quicker than the press delay: pressed and released as it lifts.
        Down(ui, 50, 45);
        Assert.False(buttons[1].IsPressed);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(60));
        Up(ui, 50, 45);
        ui.Frames();
        Assert.Equal(1, clicks[1]);
        // Held past the delay, the button shows pressed; a finger slipping within the threshold keeps it so.
        Down(ui, 50, 45);
        ui.Platform.AdvanceTime(Window.TouchPressDelay);
        ui.Frames();
        Assert.True(buttons[1].IsPressed);
        Move(ui, 52, 43);
        Assert.True(buttons[1].IsPressed);
        // Moved on, it is a scroll: the press is cancelled, and lifting clicks nothing.
        Move(ui, 50, 20);
        ui.Frames();
        Assert.False(buttons[1].IsPressed);
        Assert.Equal(new Point(0, 21), scroll.Offset);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(200));
        Up(ui, 50, 20);
        ui.Settle();
        Assert.Equal(1, clicks.Sum());
        // A quick drag from a button scrolls without ever pressing it.
        Down(ui, 50, 80);
        Move(ui, 50, 60);
        Assert.All(buttons, button => Assert.False(button.IsPressed));
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(200));
        Up(ui, 50, 60);
        ui.Settle();
        Assert.Equal(1, clicks.Sum());
    }

    [Fact]
    public void Where_nothing_scrolls_a_touch_reaches_the_elements_at_once()
    {
        var log = new List<string>();
        var clicks = 0;
        var button = new Button("Go") { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        button.Click += () => clicks++;
        // A scroll view whose content fits: nothing to scroll.
        var (ui, scroll) = OpenList(i => i == 0 ? button : Row(i, log), rows: 3);
        using var _ = ui;
        Assert.Equal(Point.Zero, scroll.MaxOffset);
        Down(ui, 50, 45);
        Assert.Equal(["row 1 down"], log);
        Move(ui, 50, 20);
        Assert.Equal(["row 1 down", "row 1 move"], log);
        Up(ui, 50, 20);
        Assert.Equal(["row 1 down", "row 1 move", "row 1 up"], log);
        Down(ui, 10, 10);
        Assert.True(button.IsPressed);
        Up(ui, 10, 10);
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void A_slider_in_a_list_takes_drags_along_it_and_a_drag_across_it_scrolls_the_list()
    {
        var sliders = new Slider[10];
        var (ui, scroll) = OpenList(i => sliders[i] = new Slider { Height = 30, Width = 100 + Slider.ThumbSize, HorizontalAlignment = Alignment.Start });
        using var _ = ui;
        var slider = sliders[1];
        var track = slider.BoundsInWindow;
        var left = track.Left + (Slider.ThumbSize / 2);
        // Along it: the slider's, from where the finger went down, though it went down a little later.
        Down(ui, left + 20, track.Center.Y);
        Move(ui, left + 50, track.Center.Y);
        ui.Frames();
        Assert.Equal(Point.Zero, scroll.Offset);
        Assert.Equal(0.5, slider.Value, 3);
        Move(ui, left + 100, track.Center.Y + 10);
        Up(ui, left + 100, track.Center.Y + 10);
        ui.Settle();
        Assert.Equal(Point.Zero, scroll.Offset);
        Assert.Equal(1, slider.Value, 3);
        // Across it: the list scrolls and the slider keeps its value.
        Down(ui, left + 20, track.Center.Y);
        Move(ui, left + 22, track.Center.Y - 20);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(200));
        Up(ui, left + 22, track.Center.Y - 20);
        ui.Settle();
        Assert.Equal(new Point(0, 16), scroll.Offset);
        Assert.Equal(1, slider.Value, 3);
    }

    [Fact]
    public void A_text_box_in_a_list_scrolls_with_a_quick_drag_and_selects_with_a_drag_after_a_hold()
    {
        var boxes = new TextBox[10];
        var (ui, scroll) = OpenList(i => boxes[i] = new TextBox("hello world, and more") { Height = 30 });
        using var _ = ui;
        var box = boxes[1];
        var bounds = box.BoundsInWindow;
        // Quick: it scrolls, and the box neither takes focus nor selects.
        Down(ui, bounds.Left + 12, bounds.Center.Y);
        Move(ui, bounds.Left + 12, bounds.Center.Y - 20);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(200));
        Up(ui, bounds.Left + 12, bounds.Center.Y - 20);
        ui.Settle();
        Assert.Equal(new Point(0, 16), scroll.Offset);
        Assert.False(box.IsFocused);
        // Held still first: the drag selects, and the list stays.
        bounds = box.BoundsInWindow;
        Down(ui, bounds.Left + 12, bounds.Center.Y);
        ui.Platform.AdvanceTime(Window.TouchHoldTime);
        ui.Frames();
        Assert.True(box.IsFocused);
        Move(ui, bounds.Left + 80, bounds.Center.Y - 10);
        Move(ui, bounds.Left + 100, bounds.Center.Y - 10);
        Up(ui, bounds.Left + 100, bounds.Center.Y - 10);
        ui.Settle();
        Assert.Equal(new Point(0, 16), scroll.Offset);
        Assert.False(box.Selection.IsEmpty, $"Selected {box.Selection}.");
    }

    [Fact]
    public void Two_fingers_pinch_and_turn_as_a_trackpad_does_and_lifting_one_ends_both()
    {
        var surface = new Surface();
        using var ui = new UIHarness(surface, new Size(200, 150));
        ui.Frames();
        // 80 apart, side by side.
        Down(ui, 60, 75);
        Down(ui, 140, 75, Second);
        // Spread to 160 apart, in two steps: the scale is the span's ratio, from where they went down.
        Move(ui, 180, 75, Second);
        Move(ui, 20, 75);
        var magnify = surface.Gestures.Where(g => g.Kind == GestureKind.Magnify).ToList();
        Assert.Equal([GesturePhase.Began, GesturePhase.Changed], magnify.Select(g => g.Phase));
        Assert.Equal(2, magnify.Aggregate(1f, (scale, g) => scale * (1 + g.Delta)), 4);
        Assert.DoesNotContain(surface.Gestures, g => g.Kind == GestureKind.Rotate);
        // Turned a quarter counterclockwise about their middle (100, 75), keeping their distance.
        Move(ui, 100, 155);
        Move(ui, 100, -5, Second);
        var rotate = surface.Gestures.Where(g => g.Kind == GestureKind.Rotate).ToList();
        Assert.Equal(GesturePhase.Began, rotate[0].Phase);
        Assert.Equal(-MathF.PI / 2, rotate.Sum(g => g.Delta), 4);
        Assert.Equal(2, surface.Gestures.Where(g => g.Kind == GestureKind.Magnify).Aggregate(1f, (scale, g) => scale * (1 + g.Delta)), 4);
        // Their middle went from where they started following it (120, 75) to (100, 75): the content went with it.
        Assert.Equal(new Vector2(20, 0), surface.Scrolls.Aggregate(Vector2.Zero, (sum, s) => sum + s.Delta));
        var scrolls = surface.Scrolls.Count;
        // One lifted: both end; the other scrolls on alone, from where it is.
        Up(ui, 100, -5, Second);
        Assert.Equal(GesturePhase.Ended, surface.Gestures.Last(g => g.Kind == GestureKind.Magnify).Phase);
        Assert.Equal(GesturePhase.Ended, surface.Gestures.Last(g => g.Kind == GestureKind.Rotate).Phase);
        var gestures = surface.Gestures.Count;
        Move(ui, 100, 145);
        Assert.Equal(gestures, surface.Gestures.Count);
        Assert.Equal(scrolls + 1, surface.Scrolls.Count);
        Assert.Equal(new Vector2(0, 10), surface.Scrolls[^1].Delta);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(200));
        Up(ui, 100, 145);
        ui.Settle();
        Assert.Equal(GesturePhase.Ended, surface.Scrolls[^1].Phase);
        Assert.DoesNotContain(surface.Scrolls, s => s.Momentum);
        Assert.Empty(surface.Presses);
    }

    [Fact]
    public void Two_fingers_moving_together_scroll_by_their_middle_and_a_third_reaches_nothing()
    {
        var surface = new Surface();
        using var ui = new UIHarness(surface, new Size(200, 150));
        ui.Frames();
        Down(ui, 60, 100);
        Down(ui, 140, 100, Second);
        // Up together, a step each in turn, never turning or spreading by the threshold.
        void Lift(int from, int to)
        {
            for (var k = from; k <= to; k++)
            {
                Move(ui, 60, 100 - (5 * k));
                Move(ui, 140, 100 - (5 * k), Second);
            }
        }
        Lift(1, 4);
        // The first step started the gesture from where their middle was (97.5); it went on to 80.
        Assert.Equal(17.5f, surface.Scrolls.Sum(s => s.Delta.Y), 3);
        Assert.Empty(surface.Gestures);
        Down(ui, 100, 50, Third);
        Move(ui, 100, 20, Third);
        Up(ui, 100, 20, Third);
        Assert.Equal(17.5f, surface.Scrolls.Sum(s => s.Delta.Y), 3);
        Lift(5, 8);
        Assert.Equal(37.5f, surface.Scrolls.Sum(s => s.Delta.Y), 3);
        Assert.Empty(surface.Gestures);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(200));
        Up(ui, 60, 60);
        Up(ui, 140, 60, Second);
        ui.Settle();
        Assert.Empty(surface.Presses);
    }

    [Fact]
    public void Fingers_on_what_doesnt_scroll_reach_the_elements_each_with_its_own_id()
    {
        var surface = new Surface { Pans = false, Pinches = false };
        using var ui = new UIHarness(surface, new Size(200, 150));
        ui.Frames();
        Down(ui, 60, 75);
        Down(ui, 140, 75, Second);
        Move(ui, 20, 75);
        Move(ui, 180, 75, Second);
        Up(ui, 20, 75);
        Up(ui, 180, 75, Second);
        Assert.Equal(["down 65536", "down 65537", "move 65536", "move 65537", "up 65536", "up 65537"], surface.Presses);
        Assert.Empty(surface.Scrolls);
        Assert.Empty(surface.Gestures);
    }

    [Fact]
    public void Following_a_finger_and_its_momentum_allocates_nothing()
    {
        Allocations.SkipUnlessOptimized();
        var (ui, scroll) = OpenList(i => new TestBox(50, 30), rows: 200, checkFrames: false);
        using var _ = ui;
        scroll.Offset = new Point(0, 2000);
        ui.Frames();
        var y = 80f;
        Down(ui, 50, y);
        Move(ui, 50, y -= 10);
        void Drag()
        {
            for (var i = 0; i < 20; i++)
            {
                Move(ui, 50, y += i % 2 == 0 ? 3 : -3);
                ui.Session.Frame();
            }
        }
        Drag();
        Assert.Equal(0, Allocations.Measure(Drag));
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(200));
        Up(ui, 50, y);
        ui.Settle();
        // A fling's frames, each measurement from one thrown afresh.
        void Throw()
        {
            Down(ui, 50, 80);
            for (var i = 1; i <= 5; i++) Move(ui, 50, 80 - (10 * i));
            Up(ui, 50, 30);
            ui.Session.Frame();
        }
        void Coast()
        {
            for (var i = 0; i < 10; i++) ui.Session.Frame();
        }
        Throw();
        Coast();
        Assert.Equal(0, Allocations.Measure(Coast, setup: Throw));
    }

    /// <summary>Something that scrolls and zooms with touch (by default), recording what it is sent.</summary>
    private sealed class Surface : Element
    {
        public Surface() => Background = Colors.White;

        public bool Pans { get; init; } = true;

        public bool Pinches { get; init; } = true;

        public List<(GesturePhase Phase, bool Momentum, Vector2 Delta)> Scrolls { get; } = [];

        public List<(GestureKind Kind, GesturePhase Phase, float Delta)> Gestures { get; } = [];

        public List<string> Presses { get; } = [];

        protected internal override bool TakesTouchPan(Orientation axis) => Pans;

        protected internal override bool TakesTouchGesture(GestureKind kind) => Pinches;

        protected internal override void OnScroll(ScrollEventArgs e)
        {
            Scrolls.Add((e.Phase, e.IsMomentum, e.Delta));
            e.Handled = true;
        }

        protected internal override void OnGesture(GestureEventArgs e)
        {
            Gestures.Add((e.Kind, e.Phase, e.Delta));
            e.Handled = true;
        }

        protected internal override void OnPointerDown(PointerEventArgs e) => Presses.Add($"down {e.PointerId}");

        protected internal override void OnPointerMove(PointerEventArgs e)
        {
            if (e.Buttons != PointerButtons.None) Presses.Add($"move {e.PointerId}");
        }

        protected internal override void OnPointerUp(PointerEventArgs e) => Presses.Add($"up {e.PointerId}");
    }
}
