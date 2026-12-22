using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;

namespace Cis.UI.Tests;

/// <summary>How a virtualized list makes, recycles and lays out only the rows in view, whatever its length.</summary>
public class VirtualListTests
{
    /// <summary>A list 300 tall of 30-tall rows that record the item each shows; rows count their work.</summary>
    private static (UIHarness Ui, VirtualList List, List<TestBox> Rows) Open(int count, bool checkFrames = true)
    {
        var rows = new List<TestBox>();
        var list = new VirtualList(index =>
        {
            var row = new TestBox(10, 30);
            row.Bind(() => index.Value, i => row.Fill = i % 2 == 0 ? Colors.Red : Colors.Blue);
            row.Background = Colors.White;
            row.MeasureWith = () => new Size(10, 30 + index.Value % 3);
            rows.Add(row);
            return row;
        })
        { Count = count, RowHeight = 30, Height = 300, VerticalAlignment = Alignment.Start };
        var ui = new UIHarness(list, new Size(200, 320), checkFrames: checkFrames);
        ui.Frames();
        return (ui, list, rows);
    }

    private static int ShownIndex(TestBox row) => (int)MathF.Round(row.BoundsInWindow.Y + ((VirtualList)row.Parent!.Parent!).Offset.Y) / 30;

    [Fact]
    public void Only_the_rows_in_view_are_made_and_each_shows_the_item_where_it_is()
    {
        var (ui, list, rows) = Open(10_000);
        using var _ = ui;
        Assert.Equal(10, list.RowCount);
        Assert.Equal(new Size(200, 300_000), list.Extent);
        Assert.Equal(Enumerable.Range(0, 10), rows.Select(ShownIndex).Order());
        Assert.All(rows, r => Assert.Equal(ShownIndex(r) % 2 == 0 ? Colors.Red : Colors.Blue, r.Fill));

        // Part way into a row: one more row is in view.
        list.Offset = new Point(0, 15);
        ui.Frames();
        Assert.Equal(11, list.RowCount);
        list.Offset = new Point(0, 150_000);
        ui.Frames();
        // Rows are recycled, not made.
        Assert.Equal(11, list.RowCount);
        Assert.Equal(Enumerable.Range(5000, 10), rows.Where(r => r.IsVisible).Select(ShownIndex).Order());
        Assert.All(rows.Where(r => r.IsVisible), r => Assert.Equal(ShownIndex(r) % 2 == 0 ? Colors.Red : Colors.Blue, r.Fill));
        Assert.Same(rows.Single(r => r.IsVisible && ShownIndex(r) == 5003), ui.Window.HitTest(new Point(10, 100)));
    }

    [Fact]
    public void Scrolling_gives_new_items_only_to_rows_that_left_the_view()
    {
        var (ui, list, rows) = Open(10_000);
        using var _ = ui;
        list.Offset = new Point(0, 10);
        ui.Frames();
        var before = rows.Select(r => (r.Measures, r.Renders)).ToArray();
        // Within the same rows: nothing laid out or drawn.
        list.Offset = new Point(0, 20);
        Assert.Equal(1, ui.Frames());
        Assert.Equal(before, rows.Select(r => (r.Measures, r.Renders)).ToArray());
        // One row's height further: the row that left is given the item coming in, and only it is redone.
        list.Offset = new Point(0, 50);
        ui.Frames();
        var changed = rows.Select((r, i) => (r.Measures, r.Renders) != before[i]).Count(c => c);
        Assert.Equal(1, changed);
    }

    [Theory]
    [InlineData(23)]
    [InlineData(290)]
    public void A_scroll_frame_does_the_same_work_at_ten_thousand_items_as_at_a_hundred_thousand(float step)
    {
        (int Measured, int Arranged, int Rendered, int Made) Work(int count)
        {
            var (ui, list, rows) = Open(count);
            using var _ = ui;
            for (var i = 0; i < 10; i++)
            {
                list.ScrollBy(0, step);
                ui.Frames();
            }
            var (m, a, r, made) = (rows.Sum(x => x.Measures), rows.Sum(x => x.Arranges), rows.Sum(x => x.Renders), list.RowCount);
            for (var i = 0; i < 20; i++)
            {
                list.ScrollBy(0, step);
                ui.Frames();
            }
            return (rows.Sum(x => x.Measures) - m, rows.Sum(x => x.Arranges) - a, rows.Sum(x => x.Renders) - r, list.RowCount - made);
        }

        var small = Work(10_000);
        var large = Work(100_000);
        Assert.Equal(small, large);
        Assert.Equal(0, small.Made);
        // Each frame redoes at most the rows in view.
        Assert.InRange(small.Measured, 1, 20 * 11);
    }

    /// <summary>Scrolling, and giving rows new items (which lays them out and draws them again), allocates nothing.</summary>
    [Fact]
    public void Scroll_frames_that_give_rows_new_items_allocate_nothing()
    {
        var (ui, list, _) = Open(10_000, checkFrames: false);
        using var __ = ui;
        void Scroll()
        {
            for (var i = 0; i < 30; i++)
            {
                list.ScrollBy(0, i % 2 == 0 ? 47 : -13);
                ui.Platform.RenderFrames();
            }
        }
        Scroll();
        Assert.Equal(0, Allocations.Measure(Scroll));
    }

    /// <summary>
    /// A row disposed by whatever else held it (rows belong to the list, but anything can dispose an element) leaves the
    /// list, which makes another to show its item.
    /// </summary>
    [Fact]
    public void A_disposed_row_is_replaced_by_a_new_one()
    {
        var (ui, list, rows) = Open(10_000);
        using var _ = ui;
        var gone = rows.Single(r => ShownIndex(r) == 4);
        gone.Dispose();
        ui.Frames();
        var shown = rows.Where(r => !r.IsDisposed && r.IsVisible).ToList();
        Assert.Equal(Enumerable.Range(0, 10), shown.Select(ShownIndex).Order());
        Assert.Equal(11, rows.Count);

        list.Offset = new Point(0, 3000);
        ui.Frames();
        Assert.Equal(Enumerable.Range(100, 10), rows.Where(r => !r.IsDisposed && r.IsVisible).Select(ShownIndex).Order());
    }

    [Fact]
    public void Flinging_through_rows_of_text_allocates_nothing()
    {
        // The strings are the app's: made once, so what is measured is the list's and the labels' own work.
        var texts = Enumerable.Range(0, 1000).Select(i => $"Item {i}: {new string('x', i % 23)} and some more words").ToArray();
        var list = new VirtualList(index => new Box(
            new Label { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Center }.With(() => texts[index.Value], static (l, v) => l.Text = v))
        {
            Padding = new Thickness(12, 0),
        })
        { Count = texts.Length, RowHeight = 32 };
        using var ui = new UIHarness(list, new Size(300, 400), checkFrames: false);
        ui.Frames();
        void Fling()
        {
            list.Offset = Point.Zero;
            ui.Platform.RenderFrames();
            for (var i = 0; i < 40; i++)
            {
                list.ScrollBy(0, i % 4 == 0 ? 400 : 45);
                ui.Platform.RenderFrames();
            }
        }
        Fling();
        Fling();
        Allocations.SkipUnlessOptimized();
        var allocated = Allocations.Measure(Fling);
        if (allocated == 0) return;
        // Seen twice on CI (1152 bytes, on macOS and on Windows, all attempts alike) and never on a developer's machine:
        // the failure says which step allocated and whether the JIT compiled on this thread meanwhile, to find it.
        long scrolling = 0, frames = 0;
        var jitted = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
        list.Offset = Point.Zero;
        ui.Platform.RenderFrames();
        for (var i = 0; i < 40; i++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            list.ScrollBy(0, i % 4 == 0 ? 400 : 45);
            var scrolled = GC.GetAllocatedBytesForCurrentThread();
            ui.Platform.RenderFrames();
            scrolling += scrolled - before;
            frames += GC.GetAllocatedBytesForCurrentThread() - scrolled;
        }
        jitted = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true) - jitted;
        Assert.Fail($"Flinging allocated {allocated} bytes at the fewest of the attempts. Again, step by step: {scrolling} " +
            $"in scrolling, {frames} in frames, {jitted} methods compiled on this thread meanwhile.");
    }

    [Fact]
    public void Changing_the_count_hides_rows_past_the_end_and_shows_them_again()
    {
        var (ui, list, rows) = Open(10_000);
        using var _ = ui;
        list.Offset = new Point(0, 600);
        ui.Frames();
        list.Count = 5;
        ui.Frames();
        Assert.Equal(Point.Zero, list.Offset);
        Assert.Equal(5, rows.Count(r => r.IsVisible));
        Assert.Equal(Enumerable.Range(0, 5), rows.Where(r => r.IsVisible).Select(ShownIndex).Order());
        list.Count = 100;
        ui.Frames();
        Assert.Equal(10, rows.Count(r => r.IsVisible));
        Assert.Equal(10, list.RowCount);
        list.ScrollToIndex(50);
        ui.Frames();
        Assert.Equal((50 + 1) * 30 - 300, list.Offset.Y);
        Assert.Contains(rows, r => r.IsVisible && ShownIndex(r) == 50);
    }

    [Fact]
    public void Following_the_end_a_list_at_the_bottom_stays_there_as_items_come_and_one_scrolled_up_stays_put()
    {
        var (ui, list, rows) = Open(5);
        using var _ = ui;
        list.FollowsEnd = true;
        ui.Frames();
        // Items that fit count as at the bottom: as they run past the view, the last stays in view.
        list.Count = 40;
        ui.Frames();
        Assert.Equal(40 * 30 - 300, list.Offset.Y);
        Assert.Contains(rows, r => r.IsVisible && ShownIndex(r) == 39);
        list.Count = 41;
        ui.Frames();
        Assert.Equal(41 * 30 - 300, list.Offset.Y);
        Assert.Contains(rows, r => r.IsVisible && ShownIndex(r) == 40);

        // Scrolled up, it stays where the user put it.
        list.Offset = new Point(0, 120);
        ui.Frames();
        list.Count = 60;
        ui.Frames();
        Assert.Equal(120, list.Offset.Y);

        // Back at the bottom, it follows again.
        list.Offset = new Point(0, float.MaxValue);
        ui.Frames();
        list.Count = 70;
        ui.Frames();
        Assert.Equal(70 * 30 - 300, list.Offset.Y);

        // Without it, a list at the bottom stays at the offset it had.
        list.FollowsEnd = false;
        list.Count = 80;
        ui.Frames();
        Assert.Equal(70 * 30 - 300, list.Offset.Y);
    }

    [Fact]
    public void A_wheel_over_the_list_scrolls_it_and_a_still_pointer_hovers_the_row_brought_under_it()
    {
        var (ui, list, rows) = Open(10_000);
        using var _ = ui;
        ui.Move(10, 45);
        var hovered = rows.Single(r => r.IsPointerOver);
        Assert.Equal(1, ShownIndex(hovered));
        ui.View.SendScroll(new ScrollEvent(new Point(10, 45), new System.Numerics.Vector2(0, 3), ScrollUnit.Line, GesturePhase.None, false, KeyModifiers.None, TimeSpan.Zero));
        ui.Frames();
        Assert.Equal(120, list.Offset.Y);
        Assert.Equal(5, ShownIndex(rows.Single(r => r.IsPointerOver)));
    }

    [Fact]
    public void Rows_belong_to_the_list_and_go_with_it()
    {
        var (ui, list, rows) = Open(100);
        using var _ = ui;
        list.Dispose();
        Assert.All(rows, r => Assert.True(r.IsDisposed));
    }

    /// <summary>A grid of 30-tall tiles at least 40 wide, 10 apart, 300 tall; tiles record the item each shows.</summary>
    private static (UIHarness Ui, VirtualList List, Dictionary<TestBox, IReadOnlySignal<int>> Tiles) OpenGrid(int count, float width)
    {
        var tiles = new Dictionary<TestBox, IReadOnlySignal<int>>();
        var list = new VirtualList(index =>
        {
            var tile = new TestBox(10, 30) { Fill = Colors.Red };
            tiles.Add(tile, index);
            return tile;
        })
        { Count = count, RowHeight = 30, ItemWidth = 40, ColumnSpacing = 10, Width = width, Height = 300, HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var ui = new UIHarness(list, new Size(400, 320));
        ui.Frames();
        return (ui, list, tiles);
    }

    [Fact]
    public void Given_an_item_width_the_list_puts_as_many_items_in_a_row_as_fit_sharing_the_width_left_over()
    {
        var (ui, list, tiles) = OpenGrid(1000, 210);
        using var _ = ui;
        // (210 + 10) / (40 + 10) = 4 to a row, each (210 - 3 × 10) / 4 = 45 wide: ten rows in view.
        Assert.Equal(4, list.Columns);
        Assert.Equal(new Size(210, 250 * 30), list.Extent);
        Assert.Equal(40, list.RowCount);
        foreach (var (tile, index) in tiles)
        {
            var i = index.Value;
            Assert.Equal(new Rect(i % 4 * 55, i / 4 * 30, 45, 30), tile.Bounds);
        }

        // Scrolled as little as shows the item 401: its row (100) at the bottom, and only whole rows are made.
        list.ScrollToIndex(401);
        Assert.Equal(new Point(0, (101 * 30) - 300), list.Offset);
        ui.Frames();
        Assert.Equal(Enumerable.Range(400 - (9 * 4), 40), tiles.Where(t => t.Key.IsVisible).Select(t => t.Value.Value).Order());
        Assert.Equal(40, list.RowCount);

        // The last row, part full.
        list.Count = 1001;
        ui.Frames();
        Assert.Equal(251 * 30, list.Extent.Height);
        Assert.Same(ui.Window.HitTest(new Point(5, list.Extent.Height - list.Offset.Y - 5)) is TestBox t ? t : null,
            tiles.Keys.SingleOrDefault(t => t.IsVisible && tiles[t].Value == 1000));
    }

    [Fact]
    public void When_the_width_changes_how_many_fit_the_item_at_the_top_stays_at_the_top()
    {
        var (ui, list, tiles) = OpenGrid(1000, 200);
        using var _ = ui;
        // Item 400's row (100), ten into it.
        list.Offset = new Point(0, (100 * 30) + 10);
        ui.Frames();
        int TopItem() => tiles.Where(t => t.Key.IsVisible).Select(t => t.Value.Value).Min();
        Assert.Equal(400, TopItem());

        // Two to a row now: item 400 is in row 200, still ten into it.
        list.Width = 100;
        ui.Frames();
        Assert.Equal(2, list.Columns);
        Assert.Equal(new Point(0, (200 * 30) + 10), list.Offset);
        Assert.Equal(400, TopItem());

        // Seven to a row: item 400 is in row 57, which starts with item 399; that row is at the top.
        list.Width = 350;
        ui.Frames();
        Assert.Equal(7, list.Columns);
        Assert.Equal(new Point(0, (57 * 30) + 10), list.Offset);
        Assert.Equal(399, TopItem());
        Assert.All(tiles.Where(t => t.Key.IsVisible), t => Assert.Equal(t.Value.Value / 7 * 30, t.Key.Bounds.Y));
    }

    [Fact]
    public void A_list_too_narrow_for_one_item_still_shows_one_to_a_row()
    {
        var (ui, list, tiles) = OpenGrid(5, 30);
        using var _ = ui;
        Assert.Equal(1, list.Columns);
        Assert.Equal(new Size(30, 150), list.Extent);
        Assert.All(tiles, t => Assert.Equal(new Rect(0, t.Value.Value * 30, 30, 30), t.Key.Bounds));
    }

    [Fact]
    public void Without_a_row_height_the_rows_are_as_tall_as_they_ask_for_at_the_width_they_get()
    {
        // Rows 10 tall, but 25 for the item said to be tall.
        var tall = new Signal<int>(-1);
        var rows = new List<TestBox>();
        var list = new VirtualList(index =>
        {
            var row = new TestBox();
            row.MeasureWith = () => new Size(20, index.Value == tall.Value ? 25 : 10);
            rows.Add(row);
            return row;
        })
        { Count = 100, RowHeight = float.NaN, ItemWidth = 60, ColumnSpacing = 0, Height = 200, VerticalAlignment = Alignment.Start };
        using var ui = new UIHarness(list, new Size(120, 220));
        ui.Frames();
        // Two to a row, each 10 tall: 50 rows of 10.
        Assert.Equal(new Size(120, 500), list.Extent);
        Assert.All(rows.Where(r => r.IsVisible), r => Assert.Equal(10, r.Bounds.Height));

        // A row that asks for more grows them all.
        tall.Value = 3;
        ui.Frames();
        Assert.Equal(new Size(120, 50 * 25), list.Extent);
        Assert.All(rows.Where(r => r.IsVisible), r => Assert.Equal(25, r.Bounds.Height));
        list.ScrollToIndex(99);
        ui.Frames();
        Assert.Equal(50 * 25, list.Offset.Y + list.ViewportSize.Height);

        // Measured again (the list's width changed), they are as tall as those made ask for.
        tall.Value = -1;
        ui.View.Resize(new Size(180, 220));
        ui.Frames();
        Assert.Equal(3, list.Columns);
        Assert.Equal(new Size(180, 34 * 10), list.Extent);
    }

    [Fact]
    public void Rows_laid_out_narrower_than_measured_that_ask_for_more_are_laid_out_at_that_and_layout_comes_to_rest()
    {
        // 100.2 wide at twice the scale, the list is measured at 100.2 and laid out at 100, its edges on pixels: rows
        // that wrap onto a second line below 100.1 ask for 20 where they are measured and 40 where they are laid out.
        var rows = new List<WrappingRow>();
        var list = new VirtualList(_ =>
        {
            var row = new WrappingRow(100.1f);
            rows.Add(row);
            return row;
        })
        { Count = 20, RowHeight = float.NaN };
        using var ui = new UIHarness(list, new Size(100.2f, 200), new HeadlessOptions { Scale = 2 });
        ui.Frames();
        Assert.Equal(100, list.ViewportSize.Width);
        Assert.Equal(20 * 40, list.Extent.Height);
        Assert.All(rows.Where(r => r.IsVisible), r => Assert.Equal(40, r.Bounds.Height));
    }

    [Fact]
    public void Scrolling_across_rows_are_laid_out_at_their_least_width_and_scroll_sideways_without_new_items()
    {
        var (ui, list, rows) = Open(1000);
        using var _ = ui;
        list.HorizontalScroll = true;
        list.MinRowWidth = 500;
        ui.Frames();
        Assert.Equal(new Size(500, 30_000), list.Extent);
        Assert.Equal(new Point(300, 29_700), list.MaxOffset);
        Assert.All(rows.Where(r => r.IsVisible), r => Assert.Equal(500, r.Bounds.Width));
        var before = rows.Select(r => (r.Measures, r.Arranges, r.Renders)).ToArray();
        // Sideways, the rows only move: none is given another item, laid out or drawn again.
        Assert.True(list.ScrollBy(120, 0));
        Assert.Equal(1, ui.Frames());
        Assert.Equal(before, rows.Select(r => (r.Measures, r.Arranges, r.Renders)).ToArray());
        Assert.Equal(-120, rows.First(r => r.IsVisible).BoundsInWindow.X);
        // A wheel across scrolls it too.
        ui.View.SendScroll(new ScrollEvent(new Point(100, 100), new System.Numerics.Vector2(-40, 0), ScrollUnit.Logical, GesturePhase.None, false, KeyModifiers.None, TimeSpan.Zero));
        ui.Frames();
        Assert.Equal(80, list.Offset.X);

        // A view wider than the least width lays the rows out as wide as it, with nothing to scroll across.
        ui.View.Resize(new Size(600, 320));
        ui.Frames();
        Assert.Equal(600, list.Extent.Width);
        Assert.Equal(0, list.Offset.X);
        Assert.All(rows.Where(r => r.IsVisible), r => Assert.Equal(600, r.Bounds.Width));

        // Not scrolling across, the least width counts for nothing: the rows are as wide as the view.
        ui.View.Resize(new Size(200, 320));
        list.HorizontalScroll = false;
        ui.Frames();
        Assert.Equal(200, list.Extent.Width);
        Assert.All(rows.Where(r => r.IsVisible), r => Assert.Equal(200, r.Bounds.Width));
    }

    [Fact]
    public void A_list_scrolling_across_given_unlimited_width_asks_for_its_rows_least_width()
    {
        var list = new VirtualList(_ => new TestBox(10, 30)) { Count = 50, RowHeight = 30, HorizontalScroll = true, MinRowWidth = 250, Height = 300 };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Add(list);
        using var ui = new UIHarness(row, new Size(400, 320));
        ui.Frames();
        Assert.Equal(250, list.Bounds.Width);
        Assert.Equal(250, list.Extent.Width);
        list.MinRowWidth = 300;
        ui.Frames();
        Assert.Equal(300, list.Bounds.Width);
        Assert.Throws<ArgumentOutOfRangeException>(() => list.MinRowWidth = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => list.MinRowWidth = float.PositiveInfinity);
    }

    /// <summary>Given a least row width, a list narrower than it keeps its rows that wide and scrolls across; without one it doesn't.</summary>
    [Fact]
    public void A_list_given_a_least_row_width_scrolls_across_when_narrower()
    {
        VirtualList? across = null;
        VirtualList? plain = null;
        using var ui = new UIHarness(Markup.Window("Lists", size: new Size(200, 300), content: () => Markup.StackPanel(content: () =>
        {
            across = Markup.VirtualList(100, _ => Markup.Label("Row"), rowHeight: 20, minRowWidth: 320, height: 100);
            plain = Markup.VirtualList(100, _ => Markup.Label("Row"), rowHeight: 20, height: 100);
        })));
        ui.Frames();
        Assert.True(across!.HorizontalScroll);
        Assert.Equal(320, across.Extent.Width);
        Assert.True(across.ScrollBy(50, 0));
        Assert.False(plain!.HorizontalScroll);
        Assert.Equal(200, plain.Extent.Width);
    }

    /// <summary>A row as text that wraps onto a second line when it gets less than <c>wraps</c> wide: 20 tall, or 40.</summary>
    private sealed class WrappingRow(float wraps) : Element
    {
        protected override Size MeasureOverride(Size available) => new(10, available.Width < wraps ? 40 : 20);
    }
}
