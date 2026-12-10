using System.Numerics;
using Cis.Platform;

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
}
