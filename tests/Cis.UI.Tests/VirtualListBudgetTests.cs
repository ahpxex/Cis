using System.Diagnostics;
using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI.Tests;

/// <summary>
/// Tests that time frames, and so must not run alongside others: the collection keeps this assembly's other tests off,
/// and the <c>Category=Timed</c> trait lets a run keep other test assemblies off too (CI times them in a step of
/// their own, one assembly at a time).
/// </summary>
[CollectionDefinition(nameof(Timed), DisableParallelization = true)]
public sealed class Timed;

/// <summary>The frame-time budget of a long virtualized list (the window's own work, timed alone).</summary>
[Collection(nameof(Timed))]
[Trait("Category", "Timed")]
public class VirtualListBudgetTests(ITestOutputHelper output)
{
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
            var label = new Label { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Center }
                .With(() => $"Item {index.Value}: some text for the row", static (l, v) => l.Text = v);
            labels.Add(label);
            return new Box(label) { Padding = new Thickness(12, 0) };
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
#if DEBUG
        // Unoptimized code takes several times as long and varies with the machine's load: the work above is checked,
        // its time only in optimized builds.
        Assert.Skip("Frame budgets are timed in optimized builds: dotnet test -c Release.");
#endif
        Assert.True(median < MedianBudgetMs, $"Median frame {median:F3} ms is over {MedianBudgetMs} ms.");
        Assert.True(slow < SlowBudgetMs, $"95th percentile frame {slow:F3} ms is over {SlowBudgetMs} ms.");
    }
}
