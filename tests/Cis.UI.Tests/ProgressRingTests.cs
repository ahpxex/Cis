using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>How a progress ring shows and reads its fraction, and how an indeterminate one goes round.</summary>
public class ProgressRingTests
{
    private static (UIHarness Ui, ProgressRing Ring) Open(ProgressRing ring, bool checkFrames = true)
    {
        ring.HorizontalAlignment = Alignment.Start;
        ring.VerticalAlignment = Alignment.Start;
        ring.Margin = new Thickness(10);
        var ui = new UIHarness(new Box(ring) { Background = Colors.White }, new Size(120, 80), checkFrames: checkFrames);
        ui.Platform.RenderFrames();
        return (ui, ring);
    }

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
    public void It_is_its_diameter_across_and_reads_its_fraction_or_busy()
    {
        var (ui, ring) = Open(new ProgressRing { Value = 0.3, AccessibilityLabel = "Upload" });
        using var _ = ui;
        Assert.Equal(new Size(20, 20), ring.Bounds.Size);
        var node = Node(ui);
        Assert.Equal(AccessibilityRole.ProgressIndicator, node.Role);
        Assert.Equal("Upload", node.Label);
        Assert.Equal(new AccessibilityRange(0.3, 0, 1), node.Range);

        ring.Diameter = 32;
        ring.IsIndeterminate = true;
        Tick(ui);
        Assert.Equal(new Size(32, 32), ring.Bounds.Size);
        Assert.Equal(AccessibilityRole.BusyIndicator, Node(ui).Role);
        Assert.Throws<ArgumentOutOfRangeException>(() => ring.Diameter = 0);
    }

    [Fact]
    public void Going_round_keeps_time_with_the_frames_damages_only_the_ring_and_stops_with_it()
    {
        var (ui, ring) = Open(new ProgressRing { IsIndeterminate = true, AccessibilityLabel = "Working" });
        using var _ = ui;
        var area = ring.BoundsInWindow;
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(1, Tick(ui));
            Assert.True(ui.View.LastDamage is { } damage && area.Inflate(2).Contains(damage), $"frame {i} damaged {ui.View.LastDamage}");
        }
        ring.IsIndeterminate = false;
        Assert.Equal(1, Tick(ui));
        Assert.Equal(0, Tick(ui));

        // Hidden, it asks for no frames.
        ring.IsIndeterminate = true;
        Assert.Equal(1, Tick(ui));
        ring.IsVisible = false;
        Assert.Equal(1, Tick(ui));
        Assert.Equal(0, Tick(ui));
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Progress_rings_show_their_fraction_the_turn_and_disabled_in_both_themes(string scheme)
    {
        var theme = scheme == "dark" ? Theme.Dark : Theme.Light;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Padding = 12, Background = theme.Background };
        row.Theme = theme;
        foreach (var value in (double[])[0, 0.02, 0.3, 0.75, 1]) row.Add(new ProgressRing { Value = value, AccessibilityLabel = "Ring" });
        row.Add(new ProgressRing { IsIndeterminate = true, AccessibilityLabel = "Busy" });
        row.Add(new ProgressRing { IsIndeterminate = true, Diameter = 32, AccessibilityLabel = "Big" });
        row.Add(new ProgressRing { Value = 0.5, IsEnabled = false, AccessibilityLabel = "Disabled" });
        row.HorizontalAlignment = Alignment.Start;
        row.VerticalAlignment = Alignment.Start;
        using var ui = new UIHarness(row, new Size(300, 60));
        // A quarter of a turn on, two fifths of the way through a breath.
        ui.Platform.AdvanceTime(ProgressRing.BreathPeriod * 5.4);
        ui.Platform.RenderFrames();
        ui.Platform.RenderFrames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"progress-rings-{scheme}");
    }

    [Fact]
    public void The_control_function_follows_signals()
    {
        var fraction = new Signal<double>(0.25);
        var unknown = new Signal<bool>(false);
        var size = new Signal<float>(24);
        ProgressRing? ring = null;
        using var ui = new UIHarness(Window("Test", size: new Size(120, 80), content: () =>
            ring = ProgressRing(value: fraction, indeterminate: unknown, diameter: size, valueText: v => $"{v * 4:0} of 4", accessibilityLabel: "Copying",
                horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start)));
        ui.Frames();
        Assert.Equal("1 of 4", ring!.AccessibilityValue);
        Assert.Equal(24, ring.Bounds.Width);
        fraction.Value = 0.75;
        size.Value = 16;
        ui.Frames();
        Assert.Equal("3 of 4", ring.AccessibilityValue);
        Assert.Equal(16, ring.Bounds.Width);
        unknown.Value = true;
        Assert.True(ring.IsAnimating);
        Assert.Equal(1, Tick(ui));
        unknown.Value = false;
        Tick(ui);
        Assert.Equal(0, ui.Frames());
    }

    [Fact]
    public void Going_round_allocates_nothing()
    {
        var (ui, _) = Open(new ProgressRing { IsIndeterminate = true, Diameter = 32 }, checkFrames: false);
        using var __ = ui;
        void Spin()
        {
            for (var i = 0; i < 30; i++) Tick(ui);
        }
        for (var i = 0; i < 10; i++) Spin();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Spin));
    }
}
