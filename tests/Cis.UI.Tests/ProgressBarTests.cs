using System.Globalization;
using System.Runtime.CompilerServices;
using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// How a progress bar shows and reads its fraction, how an indeterminate one sweeps (and asks for frames only while it
/// is drawn), and the frames every element that animates gets.
/// </summary>
public class ProgressBarTests
{
    private static (UIHarness Ui, ProgressBar Bar) Open(ProgressBar? bar = null, bool checkFrames = true)
    {
        bar ??= new ProgressBar { AccessibilityLabel = "Download" };
        bar.Width = 200;
        bar.HorizontalAlignment = Alignment.Start;
        bar.VerticalAlignment = Alignment.Start;
        bar.Margin = new Thickness(10);
        var ui = new UIHarness(new Box(bar) { Background = Colors.White }, new Size(240, 60), checkFrames: checkFrames);
        ui.Platform.RenderFrames();
        return (ui, bar);
    }

    /// <summary>Moves the clock on by <paramref name="seconds"/> and produces the frames then asked for; returns how many.</summary>
    private static int Tick(UIHarness ui, double seconds = 1 / 60.0)
    {
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(seconds));
        var frames = ui.Platform.RenderFrames();
        if (ui.Platform.Options.CheckAccessibility) ui.View.CheckAccessibility();
        return frames;
    }

    private static IAccessibilityNode Node(UIHarness ui)
    {
        var children = new List<IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(children);
        return Assert.Single(children);
    }

    [Fact]
    public void The_value_is_a_fraction_and_reads_as_a_percentage()
    {
        var (ui, bar) = Open();
        using var _ = ui;
        var node = Node(ui);
        Assert.Equal(AccessibilityRole.ProgressIndicator, node.Role);
        Assert.Equal("Download", node.Label);
        Assert.Equal(new AccessibilityRange(0, 0, 1), node.Range);
        Assert.Equal(AccessibilityStates.None, node.States);
        Assert.Equal(AccessibilityActions.None, node.Actions);

        // The harness checks each change was told.
        bar.Value = 0.4;
        Assert.Equal(1, ui.Frames());
        Assert.Equal(0.4.ToString("P0", CultureInfo.CurrentCulture), node.Value);
        Assert.Equal(new AccessibilityRange(0.4, 0, 1), node.Range);
        bar.Value = 7;
        Assert.Equal(1, bar.Value);
        bar.Value = -1;
        Assert.Equal(0, bar.Value);
        Assert.Throws<ArgumentException>(() => bar.Value = double.NaN);
        bar.ValueText = v => $"{v * 10:0} of 10 files";
        bar.Value = 0.3;
        ui.Frames();
        Assert.Equal("3 of 10 files", node.Value);
        // A bar that doesn't move asks for no frames.
        Assert.Equal(0, ui.Frames());
        Assert.False(bar.IsAnimating);
    }

    [Fact]
    public void An_indeterminate_bar_reads_as_busy_and_another_node_stands_for_it_whenever_that_changes()
    {
        var (ui, bar) = Open(new ProgressBar { Value = 0.5, AccessibilityLabel = "Download" });
        using var _ = ui;
        var determinate = Node(ui);
        bar.IsIndeterminate = true;
        Tick(ui);
        Assert.False(determinate.IsAlive);
        var busy = Node(ui);
        Assert.Equal(AccessibilityRole.BusyIndicator, busy.Role);
        Assert.Equal("Download", busy.Label);
        Assert.Null(busy.Value);
        Assert.Null(busy.Range);
        // Its value changes untold while it sweeps: nothing reads it.
        bar.Value = 0.6;
        Tick(ui);

        bar.IsIndeterminate = false;
        Tick(ui);
        Assert.False(busy.IsAlive);
        var known = Node(ui);
        Assert.Equal(AccessibilityRole.ProgressIndicator, known.Role);
        Assert.Equal(new AccessibilityRange(0.6, 0, 1), known.Range);
    }

    [Fact]
    public void The_sweep_keeps_time_with_the_frames_and_damages_only_the_bar()
    {
        var (ui, bar) = Open(new ProgressBar { IsIndeterminate = true, AccessibilityLabel = "Working" });
        using var _ = ui;
        Assert.True(bar.IsAnimating);
        var area = bar.BoundsInWindow;
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(1, Tick(ui));
            Assert.True(ui.View.LastDamage is { } damage && area.Inflate(1).Contains(damage), $"frame {i} damaged {ui.View.LastDamage}");
        }
        // A frame at the same time as the last one draws nothing new, but the bar still asks for the next.
        Assert.Equal(1, ui.Platform.RenderFrames());
        Assert.True(ui.View.LastDamage is { IsEmpty: true });
        Assert.Equal(1, ui.Platform.RenderFrames());

        // Stopped, it asks for nothing more after the frame that draws it still.
        bar.IsIndeterminate = false;
        Assert.Equal(1, Tick(ui));
        Assert.Equal(0, Tick(ui));
        Assert.Equal(0, ui.Frames());
    }

    [Fact]
    public void A_bar_asks_for_frames_only_while_it_is_drawn()
    {
        var bar = new ProgressBar { IsIndeterminate = true, AccessibilityLabel = "Working", Width = 100 };
        var scroller = new ScrollView { Height = 40, Content = new StackPanel { bar, new TestBox(100, 200) } };
        using var ui = new UIHarness(scroller, new Size(200, 100));
        ui.Platform.RenderFrames();
        Assert.Equal(1, Tick(ui));

        // Hidden: one frame to take it away, then none.
        bar.IsVisible = false;
        Assert.Equal(1, Tick(ui));
        Assert.Equal(0, Tick(ui));
        bar.IsVisible = true;
        Assert.Equal(1, Tick(ui));
        Assert.Equal(1, Tick(ui));

        // Scrolled out of view: the same.
        scroller.Offset = new Point(0, 100);
        Assert.Equal(1, Tick(ui));
        Assert.Equal(0, Tick(ui));
        scroller.Offset = new Point(0, 0);
        Assert.Equal(1, Tick(ui));
        Assert.Equal(1, Tick(ui));

        // Under an ancestor faded out completely.
        scroller.Opacity = 0;
        Assert.Equal(1, Tick(ui));
        Assert.Equal(0, Tick(ui));
        scroller.Opacity = 1;
        Assert.Equal(1, Tick(ui));

        // In a hidden window: none, and the frames go on once it shows.
        ui.View.SetVisible(false);
        Assert.Equal(0, Tick(ui));
        ui.View.SetVisible(true);
        Assert.Equal(1, Tick(ui));
        Assert.Equal(1, Tick(ui));
    }

    [Fact]
    public void A_hidden_window_keeps_no_animated_element_that_left_its_tree_alive()
    {
        var (ui, removed) = DrawThenRemoveWhileHidden();
        using var __ = ui;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(removed.TryGetTarget(out _), "The bar that left the tree while the view was hidden is still alive");
        ui.View.SetVisible(true);
        Assert.Equal(1, Tick(ui));
        Assert.Equal(0, Tick(ui));
    }

    /// <summary>Draws a sweeping bar, hides the view and removes the bar; returns the view and the bar.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (UIHarness Ui, WeakReference<Element> Bar) DrawThenRemoveWhileHidden()
    {
        var bar = new ProgressBar { IsIndeterminate = true };
        var box = new Box(bar);
        var ui = new UIHarness(box, new Size(240, 60));
        ui.Platform.RenderFrames();
        Tick(ui);
        ui.View.SetVisible(false);
        box.Remove(bar);
        return (ui, new WeakReference<Element>(bar));
    }

    [Fact]
    public void Progress_bars_show_their_fraction_the_sweep_and_disabled_in_both_themes()
    {
        static ProgressBar Make(double value, bool indeterminate = false) =>
            new() { Value = value, IsIndeterminate = indeterminate, Width = 180, AccessibilityLabel = "Bar" };
        var dark = new StackPanel { Make(0.65), Make(0, indeterminate: true) };
        dark.Theme = Theme.Dark;
        dark.Background = Theme.Dark.Background;
        dark.Spacing = 12;
        dark.Padding = 8;
        var stack = new StackPanel
        {
            Make(0),
            Make(0.01),
            Make(0.4),
            Make(1),
            Make(0, indeterminate: true),
            new ProgressBar { Value = 0.5, IsEnabled = false, Width = 180, AccessibilityLabel = "Disabled" },
            dark,
        };
        stack.Spacing = 12;
        stack.Padding = 12;
        stack.HorizontalAlignment = Alignment.Start;
        stack.VerticalAlignment = Alignment.Start;
        using var ui = new UIHarness(stack, new Size(220, 200));
        // A fifth of the way through the sweep, and a frame later the same.
        ui.Platform.AdvanceTime(ProgressBar.SweepPeriod * 10.4);
        ui.Platform.RenderFrames();
        ui.Platform.RenderFrames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "progress-bars");
    }

    [Fact]
    public void The_control_function_follows_signals()
    {
        var fraction = new Signal<double>(0.25);
        var unknown = new Signal<bool>(false);
        ProgressBar? bar = null;
        using var ui = new UIHarness(Window("Test", size: new Size(240, 60), content: () =>
            bar = ProgressBar(value: fraction, indeterminate: unknown, valueText: v => $"{v * 4:0} of 4", accessibilityLabel: "Copying")));
        ui.Frames();
        Assert.Equal(0.25, bar!.Value);
        Assert.Equal("1 of 4", bar.AccessibilityValue);
        fraction.Value = 0.75;
        Assert.Equal(0.75, bar.Value);
        ui.Frames();
        unknown.Value = true;
        Assert.True(bar.IsIndeterminate);
        Assert.Equal(1, Tick(ui));
        unknown.Value = false;
        Tick(ui);
        Assert.Equal(0, ui.Frames());

        ProgressBar? plain = null;
        using var other = new UIHarness(Window("Test", content: () => plain = ProgressBar()));
        other.Frames();
        Assert.Equal(0, plain!.Value);
        Assert.False(plain.IsIndeterminate);
    }

    [Fact]
    public void Sweeping_allocates_nothing()
    {
        var (ui, _) = Open(new ProgressBar { IsIndeterminate = true }, checkFrames: false);
        using var __ = ui;
        void Sweep()
        {
            for (var i = 0; i < 30; i++) Tick(ui);
        }
        for (var i = 0; i < 10; i++) Sweep();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Sweep));
    }
}
