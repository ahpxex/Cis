using Cis.Platform;

namespace Cis.UI.Tests;

/// <summary>What a window says about why it asks for frames (<see cref="Window.DescribeFrameRequests"/>).</summary>
public class FrameRequestTests
{
    [Fact]
    public void An_idle_window_asks_for_nothing_and_says_so()
    {
        using var ui = new UIHarness(new StackPanel { new Label("Still") }, new Size(200, 100));
        ui.Frames();

        Assert.Equal("The window asks for no frame.\n", ui.Window.DescribeFrameRequests());
    }

    [Fact]
    public void An_element_that_changed_since_the_last_frame_is_named_with_its_path()
    {
        var box = new TestBox(20, 20) { AccessibilityLabel = "Swatch" };
        using var ui = new UIHarness(new StackPanel { new Label("Above"), box }, new Size(200, 100));
        ui.Frames();

        box.Fill = Colors.Red;

        var text = ui.Window.DescribeFrameRequests();
        Assert.StartsWith("The window asks for a frame.\n", text);
        Assert.Contains("The next frame was asked for because StackPanel > TestBox \"Swatch\"[1] changed", text);
        ui.Frames();
        Assert.Equal("The window asks for no frame.\n", ui.Window.DescribeFrameRequests());
    }

    [Fact]
    public void An_element_that_changed_and_then_left_is_let_go()
    {
        using var ui = new UIHarness(new Label("Before"), new Size(200, 100));
        var gone = DrawChangeAndReplace(ui);

        // The content changing is the last reason given; the box isn't kept to be named.
        Assert.Contains("The next frame was asked for because its content changed", ui.Window.DescribeFrameRequests());
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(gone.IsAlive, "The box that left is still alive");
    }

    /// <summary>
    /// Draws a box, hides the view (which then has no frames that would clear what the window keeps), changes the box
    /// and replaces it; returns it. Not inlined, so that no local of the test keeps the box alive.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference DrawChangeAndReplace(UIHarness ui)
    {
        var box = new TestBox(20, 20);
        ui.Window.Content = box;
        ui.Frames();
        ui.View.SetVisible(false);
        box.Fill = Colors.Red;
        ui.Window.Content = new Label("After");
        return new WeakReference(box);
    }

    [Fact]
    public void A_window_that_keeps_asking_names_what_animates_and_the_handlers_run_every_frame()
    {
        var bar = new ProgressBar { IsIndeterminate = true, AccessibilityLabel = "Loading" };
        var clock = new Clock { IsRunning = true, AccessibilityLabel = "Ticker" };
        using var ui = new UIHarness(new StackPanel { bar, clock }, new Size(300, 100));
        Action<FrameTiming> own = _ => { };
        ui.Window.Rendering += own;

        var failure = Assert.Throws<InvalidOperationException>(() => ui.Frames());

        Assert.StartsWith("The window kept asking for frames", failure.Message);
        Assert.Contains("Animating where drawn, so asking for every frame:\n  StackPanel > ProgressBar \"Loading\"[0]\n", failure.Message);
        Assert.Contains("Rendering handlers, run every frame", failure.Message);
        Assert.Contains("  StackPanel > Clock \"Ticker\"[1]\n", failure.Message);
        Assert.Contains($"  a handler in {typeof(FrameRequestTests).FullName}\n", failure.Message);
        Assert.Contains("The next frame was asked for because RequestFrame was called", failure.Message);
    }

    [Fact]
    public void A_layout_that_keeps_invalidating_itself_is_named()
    {
        var restless = new TestBox(10, 10) { AccessibilityLabel = "Restless" };
        restless.MeasureWith = () =>
        {
            restless.InvalidateMeasure();
            return new Size(10, 10);
        };
        using var ui = new UIHarness(new StackPanel { new Label("Calm"), restless }, new Size(200, 100), auditLayout: false, firstFrames: false);

        var failure = Assert.Throws<InvalidOperationException>(() => ui.Frames());

        Assert.Contains("The last frame's layout kept invalidating itself for 8 passes; still to lay out: StackPanel > TestBox \"Restless\"[1].", failure.Message);
    }
}
