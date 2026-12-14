using System.Numerics;
using Cis.Platform;
using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>How a scroll view moves its content: by wheel and trackpad, by its thumb, and to show what gets focus.</summary>
public class ScrollTests
{
    private static ScrollEvent Wheel(float x, float y, float dy, float dx = 0, ScrollUnit unit = ScrollUnit.Logical) =>
        new(new Point(x, y), new Vector2(dx, dy), unit, GesturePhase.None, false, KeyModifiers.None, TimeSpan.Zero);

    /// <summary>A scroll view 100 tall over a stack of ten 30-tall rows, each filled so it is hit.</summary>
    private static (UIHarness Ui, ScrollView Scroll, TestBox[] Rows) Open(int rows = 10)
    {
        var boxes = new TestBox[rows];
        var stack = new StackPanel();
        for (var i = 0; i < rows; i++)
        {
            boxes[i] = new TestBox(50, 30) { Background = i % 2 == 0 ? Colors.Red : Colors.Blue, Focusable = true };
            stack.Add(boxes[i]);
        }
        var scroll = new ScrollView(stack) { Height = 100, VerticalAlignment = Alignment.Start };
        var ui = new UIHarness(scroll, new Size(200, 150));
        ui.Frames();
        return (ui, scroll, boxes);
    }

    /// <summary>An element asked to be shown and then moved before the frame is shown where it went.</summary>
    [Fact]
    public void An_element_moved_after_asking_to_be_brought_into_view_is_shown_where_it_went()
    {
        var (ui, scroll, rows) = Open();
        using var __ = ui;
        var stack = (StackPanel)scroll.Content!;
        var row = rows[1];
        row.BringIntoView();
        stack.Remove(row);
        stack.Add(row);
        ui.Frames();
        // The last of ten 30-tall rows, in a view 100 tall: scrolled to the end.
        Assert.Equal(new Point(0, 200), scroll.Offset);
    }

    [Fact]
    public void Following_the_end_a_scroll_view_at_the_bottom_stays_there_as_its_content_grows()
    {
        var (ui, scroll, _) = Open(rows: 2);
        using var __ = ui;
        scroll.FollowsEnd = true;
        var stack = (StackPanel)scroll.Content!;
        stack.Add(new TestBox(50, 30));
        stack.Add(new TestBox(50, 30));
        ui.Frames();
        Assert.Equal(new Point(0, 20), scroll.Offset);
        // Scrolled up by the wheel, it stays; at the bottom again, it follows.
        ui.View.SendScroll(Wheel(50, 50, -10));
        ui.Frames();
        stack.Add(new TestBox(50, 30));
        ui.Frames();
        Assert.Equal(new Point(0, 10), scroll.Offset);
        ui.View.SendScroll(Wheel(50, 50, 1000));
        stack.Add(new TestBox(50, 30));
        ui.Frames();
        Assert.Equal(new Point(0, 80), scroll.Offset);
    }

    [Fact]
    public void Scrolling_moves_the_content_and_stops_at_its_ends()
    {
        var (ui, scroll, rows) = Open();
        using var _ = ui;
        Assert.Equal(new Size(200, 300), scroll.Extent);
        Assert.Equal(new Point(0, 200), scroll.MaxOffset);

        ui.View.SendScroll(Wheel(50, 50, 45));
        ui.Frames();
        Assert.Equal(new Point(0, 45), scroll.Offset);
        Assert.Equal(new Rect(0, 30 - 45, 200, 30), rows[1].BoundsInWindow);
        // What is hit follows.
        Assert.Same(rows[3], ui.Window.HitTest(new Point(10, 50)));

        // Wheel lines are LineHeight tall; it stops at the end.
        ui.View.SendScroll(Wheel(50, 50, 10, unit: ScrollUnit.Line));
        ui.Frames();
        Assert.Equal(new Point(0, 200), scroll.Offset);
        ui.View.SendScroll(Wheel(50, 50, -1000));
        Assert.Equal(Point.Zero, scroll.Offset);
        // It doesn't scroll across.
        ui.View.SendScroll(Wheel(50, 50, 0, dx: 30));
        Assert.Equal(Point.Zero, scroll.Offset);
        // Outside the viewport, nothing to scroll.
        ui.View.SendScroll(Wheel(50, 130, 30));
        Assert.Equal(Point.Zero, scroll.Offset);
    }

    /// <summary>
    /// Content disposed by whatever else held it leaves the scroll view, as from any parent: the view shows nothing and
    /// lays out without it, and can be given other content.
    /// </summary>
    [Fact]
    public void Disposed_content_leaves_the_scroll_view()
    {
        var (ui, scroll, _) = Open();
        using var _ = ui;
        var stack = scroll.Content!;
        stack.Dispose();
        Assert.Null(scroll.Content);
        ui.Frames();
        Assert.Equal(Point.Zero, scroll.MaxOffset);

        scroll.Content = new TestBox(50, 400);
        ui.Frames();
        Assert.Equal(400, scroll.Extent.Height);
    }

    [Fact]
    public void Scrolling_lays_nothing_out_and_draws_nothing_again()
    {
        var (ui, scroll, rows) = Open();
        using var _ = ui;
        var before = rows.Select(r => (r.Measures, r.Arranges, r.Renders)).ToArray();
        for (var i = 0; i < 5; i++)
        {
            scroll.ScrollBy(0, 13);
            Assert.Equal(1, ui.Frames());
        }
        Assert.Equal(before, rows.Select(r => (r.Measures, r.Arranges, r.Renders)).ToArray());
    }

    [Fact]
    public void Content_is_scrolled_on_device_pixels()
    {
        var (ui, scroll, rows) = Open();
        using var _ = ui;
        ui.View.SetMetrics(ui.View.Metrics with { Scale = 2 });
        ui.Frames();
        scroll.Offset = new Point(0, 10.3f);
        ui.Frames();
        Assert.Equal(10.3f, scroll.Offset.Y);
        Assert.Equal(-10.5f, rows[0].BoundsInWindow.Y);
    }

    [Fact]
    public void A_scroll_a_scroller_cant_take_goes_on_to_the_one_around_it()
    {
        var inner = new ScrollView(new TestBox(50, 200, Colors.Red)) { Height = 50, VerticalAlignment = Alignment.Start };
        var outerStack = new StackPanel { inner, new TestBox(50, 400, Colors.Blue) };
        var outer = new ScrollView(outerStack) { Height = 100, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(outer);
        ui.Frames();

        ui.View.SendScroll(Wheel(10, 10, 100));
        Assert.Equal(new Point(0, 100), inner.Offset);
        Assert.Equal(Point.Zero, outer.Offset);
        // The inner one is at its end: the outer one takes the rest.
        ui.View.SendScroll(Wheel(10, 10, 100));
        Assert.Equal(new Point(0, 150), inner.Offset);
        Assert.Equal(Point.Zero, outer.Offset);
        ui.View.SendScroll(Wheel(10, 10, 100));
        Assert.Equal(new Point(0, 100), outer.Offset);
    }

    [Fact]
    public void A_still_pointer_hovers_what_scrolling_brings_under_it()
    {
        var (ui, scroll, rows) = Open();
        using var _ = ui;
        ui.Move(10, 10);
        Assert.True(rows[0].IsPointerOver);
        scroll.ScrollBy(0, 30);
        ui.Frames();
        Assert.False(rows[0].IsPointerOver);
        Assert.True(rows[1].IsPointerOver);
        // Pointers that left hover nothing.
        ui.Pointer(PointerEventKind.Leave, 10, 10);
        scroll.ScrollBy(0, 30);
        ui.Frames();
        Assert.All(rows, r => Assert.False(r.IsPointerOver));
    }

    [Fact]
    public void Dragging_the_thumb_scrolls_in_proportion()
    {
        var (ui, scroll, _) = Open();
        using var __ = ui;
        // The thumb is a third of the track (100 of 300 shown), at the right edge.
        var thumb = ui.Window.HitTest(new Point(195, 10));
        Assert.NotNull(thumb);
        Assert.IsNotType<TestBox>(thumb);
        var track = 100 - 4f;
        var length = thumb.Bounds.Height;
        Assert.Equal(track / 3, length, 1);
        ui.Down(195, 10);
        ui.Move(195, 10 + (track - length) / 2, buttons: PointerButtons.Primary);
        ui.Up(195, 10 + (track - length) / 2);
        ui.Frames();
        Assert.Equal(100, scroll.Offset.Y, 1);
        Assert.Equal(2 + (track - length) / 2, thumb.Bounds.Y, 1);
    }

    [Fact]
    public void Content_that_fits_fills_the_viewport_shows_no_thumb_and_scrolls_back_when_it_shrinks()
    {
        var (ui, scroll, rows) = Open();
        using var _ = ui;
        scroll.Offset = new Point(0, 200);
        ui.Frames();
        foreach (var row in rows.Skip(2)) row.IsVisible = false;
        ui.Frames();
        Assert.Equal(Point.Zero, scroll.Offset);
        Assert.Equal(new Size(200, 100), scroll.Extent);
        // No thumb at the edge: the row is hit there.
        Assert.IsType<TestBox>(ui.Window.HitTest(new Point(195, 10)));
    }

    [Fact]
    public void Focus_moved_by_the_keyboard_scrolls_into_view()
    {
        var (ui, scroll, rows) = Open();
        using var _ = ui;
        rows[4].Focus();
        ui.Press(Key.Tab);
        Assert.Same(rows[5], ui.Window.FocusedElement);
        // Row 5 spans 150..180; the viewport is 100 tall.
        Assert.Equal(80, scroll.Offset.Y);
        ui.Press(Key.Tab, KeyModifiers.Shift);
        ui.Press(Key.Tab, KeyModifiers.Shift);
        Assert.Same(rows[3], ui.Window.FocusedElement);
        Assert.Equal(80, scroll.Offset.Y);
        for (var i = 0; i < 3; i++) ui.Press(Key.Tab, KeyModifiers.Shift);
        Assert.Equal(0, scroll.Offset.Y);
    }

    /// <summary>
    /// Focus given in code is shown as Tab's is: by <see cref="Element.Focus"/>, by a focus signal (a form taking the
    /// user to what is wrong), and by <c>autoFocus</c> on an element just built, shown once it is laid out.
    /// </summary>
    [Fact]
    public void Focus_given_in_code_scrolls_into_view_even_to_an_element_just_built()
    {
        var focus = new Signal<int?>(null);
        var more = new Signal<bool>(false);
        ScrollView? scroll = null;
        var buttons = new List<Button>();
        using var ui = new UIHarness(Window("Test", size: new Size(200, 150), content: () =>
            scroll = ScrollView(height: 100, verticalAlignment: Alignment.Start, content: () =>
                StackPanel(content: () =>
                {
                    for (var i = 0; i < 10; i++)
                    {
                        var index = i;
                        buttons.Add(Button($"Row {i}", height: 40, focused: focus.Is<int?>(index)));
                    }
                    Show(() => more.Value, () => Button("Added", height: 40, autoFocus: true));
                }))));
        ui.Frames();
        Assert.Equal(0, scroll!.Offset.Y);

        // Rows are 40 tall in a viewport 100 tall: row 7 spans 280..320.
        focus.Value = 7;
        ui.Frames();
        Assert.Same(buttons[7], ui.Window.FocusedElement);
        Assert.Equal(220, scroll.Offset.Y);

        Assert.True(buttons[1].Focus());
        ui.Frames();
        Assert.Same(buttons[1], ui.Window.FocusedElement);
        Assert.Equal(40, scroll.Offset.Y);

        // Built at the end (400..440), below everything, and focused as it is built.
        more.Value = true;
        ui.Frames();
        var added = Assert.IsType<Button>(ui.Window.FocusedElement);
        Assert.DoesNotContain(added, buttons);
        Assert.Equal(340, scroll.Offset.Y);
    }

    /// <summary>
    /// An element asked to be brought into view is shown once the window is laid out, so one just built can be; the last
    /// asked for wins, and one hidden or gone by then is passed over.
    /// </summary>
    [Fact]
    public void An_element_brought_into_view_is_scrolled_to_once_laid_out()
    {
        var (ui, scroll, rows) = Open();
        using var _ = ui;
        rows[8].BringIntoView();
        Assert.Equal(Point.Zero, scroll.Offset);
        ui.Frames();
        Assert.Equal(new Point(0, 170), scroll.Offset);

        // Built and asked for before any layout: shown in the frame that lays it out.
        var added = new TestBox(50, 30) { Background = Colors.Red };
        ((StackPanel)scroll.Content!).Add(added);
        added.BringIntoView();
        ui.Frames();
        Assert.Equal(new Point(0, 230), scroll.Offset);

        // The last asked for wins; a hidden one is passed over.
        rows[1].BringIntoView();
        rows[0].BringIntoView();
        ui.Frames();
        Assert.Equal(Point.Zero, scroll.Offset);
        rows[9].IsVisible = false;
        rows[9].BringIntoView();
        ui.Frames();
        Assert.Equal(Point.Zero, scroll.Offset);
        // Not in a window, nothing to do.
        new TestBox(10, 10).BringIntoView();
    }

    /// <summary>The track set aside for a scroll bar where they always show: the thumb (6) and 2 on each side of it.</summary>
    private const float TrackWidth = 10;

    [Fact]
    public void An_overlaid_thumb_shows_while_the_content_moves_or_the_pointer_is_on_it_and_fades_after()
    {
        var (ui, scroll, _) = Open();
        using var __ = ui;
        var thumb = ui.Window.HitTest(new Point(195, 10))!;
        Assert.IsNotType<TestBox>(thumb);
        // Shown when first needed, so it can be seen that the content scrolls; then it fades, over the content.
        Assert.Equal(1, thumb.Opacity);
        Assert.Equal(200, scroll.ViewportSize.Width);
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(0.9));
        ui.Settle();
        Assert.Equal(1, thumb.Opacity);
        // After the hold it fades, as an animation does: its first frame already a refresh interval on, and halfway
        // through at half the fade's time.
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(0.1));
        ui.Platform.RenderFrames();
        var interval = ui.Platform.Options.RefreshInterval;
        Assert.Equal(1 - (float)(interval / TimeSpan.FromMilliseconds(300)), thumb.Opacity, 1e-4f);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(150) - interval);
        ui.Platform.RenderFrames();
        Assert.InRange(thumb.Opacity, 0.3f, 0.7f);
        ui.Settle();
        Assert.Equal(0, thumb.Opacity);

        // Scrolling shows it again.
        ui.View.SendScroll(Wheel(100, 50, 40));
        ui.Frames();
        Assert.Equal(40, scroll.Offset.Y);
        Assert.Equal(1, thumb.Opacity);
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(1));
        ui.Settle();
        Assert.Equal(0, thumb.Opacity);

        // The pointer coming over where it is shows it, and it stays while the pointer is on it or drags it.
        ui.Move(195, 30);
        ui.Frames();
        Assert.Equal(1, thumb.Opacity);
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(3));
        ui.Settle();
        Assert.Equal(1, thumb.Opacity);
        ui.Down(195, 30);
        ui.Move(100, 60, buttons: PointerButtons.Primary);
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(3));
        ui.Settle();
        Assert.Equal(1, thumb.Opacity);
        ui.Up(100, 60);
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(1));
        ui.Settle();
        Assert.Equal(0, thumb.Opacity);
    }

    [Fact]
    public void Where_scroll_bars_always_show_the_content_makes_room_for_a_track_only_while_it_runs_past()
    {
        var (ui, scroll, rows) = Open();
        using var __ = ui;
        var stack = (StackPanel)scroll.Content!;
        Assert.Equal(200, stack.Bounds.Width);
        ui.View.SetScrollBarStyle(ScrollBarStyle.Always);
        ui.Frames();
        Assert.Equal(ScrollBarStyle.Always, ui.Window.ScrollBarStyle);
        Assert.Equal(200 - TrackWidth, scroll.ViewportSize.Width);
        Assert.Equal(200 - TrackWidth, stack.Bounds.Width);
        // The thumb is in the track and stays.
        var thumb = ui.Window.HitTest(new Point(195, 10))!;
        Assert.IsNotType<TestBox>(thumb);
        Assert.True(thumb.Bounds.X >= 200 - TrackWidth, $"{thumb.Bounds}");
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(3));
        ui.Settle();
        Assert.Equal(1, thumb.Opacity);

        // Content that fits takes all the room; running past again, it makes room again.
        foreach (var row in rows.Skip(2)) row.IsVisible = false;
        ui.Frames();
        Assert.Equal(200, stack.Bounds.Width);
        Assert.IsType<TestBox>(ui.Window.HitTest(new Point(195, 10)));
        foreach (var row in rows) row.IsVisible = true;
        ui.Frames();
        Assert.Equal(200 - TrackWidth, stack.Bounds.Width);

        // Overlaid again: over the content, which takes all the room.
        ui.View.SetScrollBarStyle(ScrollBarStyle.Overlay);
        ui.Frames();
        Assert.Equal(200, stack.Bounds.Width);
        Assert.Equal(1, thumb.Opacity);
    }

    [Fact]
    public void A_scroll_view_sized_by_its_content_asks_for_its_track_and_text_wraps_in_the_room_left()
    {
        var text = new Label(string.Join(' ', Enumerable.Repeat("words that wrap", 30))) { Wrapping = TextWrapping.Wrap };
        var narrow = new TestBox(60, 400);
        var tall = new ScrollView(narrow) { Height = 100, HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var wrapped = new ScrollView(text) { Height = 100, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(new StackPanel { tall, wrapped }, new Size(200, 250), new Platform.Headless.HeadlessOptions { ScrollBarStyle = ScrollBarStyle.Always });
        ui.Frames();
        // Sized by what it shows, it asks for the track too, in the same frame.
        Assert.Equal(60 + TrackWidth, tall.Bounds.Width);
        Assert.Equal(60, narrow.Bounds.Width);
        // Text runs past the viewport, so it wraps in the room beside the track (the harness checks it fits there).
        Assert.Equal(200 - TrackWidth, text.Bounds.Width);
        Assert.True(wrapped.Extent.Height > 100);
    }

    [Fact]
    public void With_a_least_content_width_the_content_is_as_wide_as_the_view_and_scrolls_across_only_in_a_narrower_one()
    {
        const string Text = "Words enough to wrap at any width this test gives them, and to run far past one line.";
        var text = new Label(Text);
        var view = new ScrollView { HorizontalScroll = true, VerticalScroll = false, MinContentWidth = 300, Content = text };
        using var ui = new UIHarness(view, new Size(500, 200));
        ui.Frames();
        // Laid out at the view's width: the text wraps there, and nothing scrolls across.
        Assert.Equal(500, text.Bounds.Width);
        Assert.Equal(500, view.Extent.Width);
        Assert.True(text.Layout!.Lines.Length > 1);
        Assert.False(view.ScrollBy(50, 0));

        // Narrower than the least: laid out at it, and scrolled across.
        ui.View.Resize(new Size(200, 200));
        ui.Frames();
        Assert.Equal(300, text.Bounds.Width);
        Assert.Equal(300, view.Extent.Width);
        Assert.True(view.ScrollBy(50, 0));
        ui.Frames();
        Assert.Equal(50, view.Offset.X);

        // Without one, the content is as wide as it asks for: one long line.
        view.MinContentWidth = float.NaN;
        ui.Frames();
        Assert.Single(text.Layout!.Lines.ToArray());
        Assert.Equal(text.DesiredSize.Width, view.Extent.Width);
    }

    [Fact]
    public void Content_that_shrinks_is_as_wide_as_the_view_down_to_its_least_and_scrolls_across_only_past_that()
    {
        // A row of three labels that shrink, their words ending in an ellipsis, down to 60 each.
        var row = new Flex { Spacing = 10 };
        var labels = new Label[3];
        for (var i = 0; i < labels.Length; i++)
        {
            labels[i] = new Label($"A label of some length, number {i}") { MaxLines = 1, MinWidth = 60 };
            row.Add(labels[i]);
            row.SetShrink(labels[i], 1);
        }
        var view = new ScrollView { HorizontalScroll = true, VerticalScroll = false, ContentShrinks = true, Content = row };
        using var ui = new UIHarness(view, new Size(1000, 100));
        ui.Frames();
        // Room for all of them: each as wide as it asks, nothing to scroll.
        var wide = labels[0].Bounds.Width;
        Assert.True(wide > 150, $"a label has its own width, {wide}");
        Assert.False(view.ScrollBy(50, 0));

        // Narrower than they ask: they shrink to fit the view, which doesn't scroll.
        ui.View.Resize(new Size(400, 100));
        ui.Frames();
        Assert.Equal(400, row.Bounds.Width);
        Assert.All(labels, label => Assert.True(label.Bounds.Width < wide && label.Bounds.Width >= 60));
        Assert.Equal(400, view.Extent.Width);
        Assert.False(view.ScrollBy(50, 0));

        // Narrower than their least: laid out at it (three of 60 and two gaps of 10), and scrolled across.
        ui.View.Resize(new Size(150, 100));
        ui.Frames();
        Assert.All(labels, label => Assert.Equal(60, label.Bounds.Width));
        Assert.Equal(200, view.Extent.Width);
        Assert.True(view.ScrollBy(30, 0));
        ui.Frames();
        Assert.Equal(30, view.Offset.X);

        // Without it, the row is as wide as it asks.
        view.ContentShrinks = false;
        ui.Frames();
        Assert.Equal(row.DesiredSize.Width, view.Extent.Width);
        Assert.Equal(wide, labels[0].Bounds.Width);
    }

    [Fact]
    public void A_scroll_view_too_short_for_its_thumb_s_least_length_keeps_the_thumb_within_it()
    {
        var view = new ScrollView(new TestBox(100, 400)) { Height = 17, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(view, new Size(200, 100));
        ui.Frames();
        var thumb = view.Children.ToArray().Single(c => c.IsVisible && c.Bounds.Width < 20 && c.Bounds.Height > 0 && c.Bounds.X > 150);
        Assert.True(thumb.Bounds.Bottom <= view.Bounds.Bottom, $"the thumb, at {thumb.Bounds}, is within {view.Bounds}");
        Assert.True(view.ScrollBy(0, 50));
        ui.Frames();
        Assert.True(thumb.Bounds.Bottom <= view.Bounds.Bottom && thumb.Bounds.Y >= view.Bounds.Y, $"scrolled, the thumb, at {thumb.Bounds}, is within {view.Bounds}");

        // No room for a track at all: no thumb, and nothing outside it (the layout audit checks).
        view.Height = 0;
        ui.Frames();
        Assert.Equal(0, thumb.Bounds.Height);
    }
}
