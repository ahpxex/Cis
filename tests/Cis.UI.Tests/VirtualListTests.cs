using System.Diagnostics;
using Cis.Graphics;
using Cis.Platform;
using Cis.Testing;

namespace Cis.UI.Tests;

/// <summary>How a virtualized list makes, recycles and lays out only the rows in view, whatever its length.</summary>
public class VirtualListTests(ITestOutputHelper output)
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

    [Fact]
    public void Flinging_through_rows_of_text_allocates_nothing()
    {
        // The strings are the app's: made once, so what is measured is the list's and the labels' own work.
        var texts = Enumerable.Range(0, 1000).Select(i => $"Item {i}: {new string('x', i % 23)} and some more words").ToArray();
        var list = new VirtualList(index => new Box
        {
            new Label().Text(() => texts[index.Value]).Align(Alignment.Start, Alignment.Center),
        }.Padding(12, 0))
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
        Assert.Equal(0, Allocations.Measure(Fling));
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

    /// <summary>
    /// The window's own work per frame (layout, rebinding rows of text, composing the scene; not rendering it) while
    /// a list of ten thousand labeled rows scrolls: slowly, then flinging a screen at a time.
    /// </summary>
    [Fact]
    public void Scrolling_a_list_of_ten_thousand_labeled_rows_keeps_within_the_frame_budget()
    {
        const float MedianBudgetMs = 2;
        const float SlowBudgetMs = 6;
        var labels = new List<Label>();
        var list = new VirtualList(index =>
        {
            var label = new Label().Text(() => $"Item {index.Value}: some text for the row").Align(Alignment.Start, Alignment.Center);
            labels.Add(label);
            return new Box { label }.Padding(12, 0);
        })
        { Count = 10_000, RowHeight = 32 };
        using var ui = new UIHarness(list, new Size(400, 700), checkFrames: false);
        ui.Frames();
        var handler = (IViewHandler)ui.Window;
        var scene = new Scene();
        var frames = new List<double>();
        var stopwatch = new Stopwatch();
        for (var round = 0; round < 2; round++)
        {
            frames.Clear();
            list.Offset = Point.Zero;
            for (var i = 0; i < 300; i++)
            {
                // A third of the frames fling a screen; the rest scroll a few rows.
                list.ScrollBy(0, i % 3 == 0 ? 700 : 37);
                stopwatch.Restart();
                handler.OnFrame(scene, new FrameTiming(TimeSpan.Zero, TimeSpan.FromMilliseconds(16)));
                frames.Add(stopwatch.Elapsed.TotalMilliseconds);
            }
        }
        // The frames timed did all the work: each row in view shows its item, laid out and drawn.
        Assert.All(labels.Where(l => l.Parent!.IsVisible), l =>
        {
            Assert.Equal($"Item {(int)((l.BoundsInWindow.Y + list.Offset.Y) / 32)}: some text for the row", l.Text);
            Assert.Equal(l.Text.Length, l.Layout!.Lines[^1].End);
        });
        frames.Sort();
        var median = frames[frames.Count / 2];
        var slow = frames[frames.Count * 95 / 100];
        output.WriteLine($"Frame: median {median:F3} ms, 95th percentile {slow:F3} ms, slowest {frames[^1]:F3} ms");
        Assert.True(median < MedianBudgetMs, $"Median frame {median:F3} ms is over {MedianBudgetMs} ms.");
        Assert.True(slow < SlowBudgetMs, $"95th percentile frame {slow:F3} ms is over {SlowBudgetMs} ms.");
    }
}
