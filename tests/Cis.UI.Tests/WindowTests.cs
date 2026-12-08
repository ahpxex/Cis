using System.Runtime.CompilerServices;

namespace Cis.UI.Tests;

/// <summary>A window's life: shown and hidden, asked to close, closed; and the frames it asks for.</summary>
public class WindowTests
{
    [Fact]
    public void Hiding_and_showing_the_view_is_told_once_each_and_frames_wait_until_it_shows()
    {
        var box = new TestBox(10, 10, Colors.Red);
        using var ui = new UIHarness(box);
        ui.Frames();
        var told = new List<bool>();
        ui.Window.ShownChanged += told.Add;

        ui.View.SetVisible(false);
        Assert.False(ui.Window.IsShown);
        box.Fill = Colors.Blue;
        Assert.Equal(0, ui.Frames());
        ui.View.SetVisible(true);
        Assert.True(ui.Window.IsShown);
        Assert.Equal(1, ui.Frames());
        Assert.Equal([false, true], told);
    }

    [Fact]
    public void A_close_request_can_be_refused_and_closing_disposes_the_content_and_is_told()
    {
        var box = new TestBox(10, 10, Colors.Red);
        using var ui = new UIHarness(box);
        ui.Frames();
        var refuse = true;
        var closed = 0;
        ui.Window.Closing += request => request.Cancel = refuse;
        ui.Window.Closed += () => closed++;

        Assert.False(ui.View.RequestClose());
        Assert.True(ui.Window.IsOpen);
        Assert.False(box.IsDisposed);

        refuse = false;
        Assert.True(ui.View.RequestClose());
        Assert.False(ui.Window.IsOpen);
        Assert.True(box.IsDisposed);
        Assert.Null(ui.Window.Content);
        Assert.Equal(1, closed);
    }

    /// <summary>
    /// A window keeps the elements its last frame drew, to compare with the next frame; once it closes there is no next
    /// frame, so it lets them go: a closed window that is still referenced keeps none of its content alive.
    /// </summary>
    [Fact]
    public void A_closed_window_keeps_nothing_its_last_frame_drew_alive()
    {
        using var ui = new UIHarness();
        var drawn = DrawAndClose(ui);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(drawn.TryGetTarget(out _), "The closed window keeps its content alive");
        GC.KeepAlive(ui.Window);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Element> DrawAndClose(UIHarness ui)
    {
        var box = new TestBox(10, 10, Colors.Red);
        ui.Window.Content = new Box(box);
        ui.Frames();
        ui.Window.Close();
        return new WeakReference<Element>(box);
    }

    [Fact]
    public void What_changes_from_Rendering_is_drawn_in_that_frame_and_only_asking_brings_another()
    {
        var box = new TestBox(10, 10, Colors.Red);
        using var ui = new UIHarness(box);
        ui.Frames();
        var keepGoing = false;
        ui.Window.Rendering += _ =>
        {
            box.Fill = box.Fill == Colors.Red ? Colors.Blue : Colors.Red;
            box.ContentSize = new Size(box.ContentSize.Width + 1, 10);
            if (keepGoing) ui.Window.RequestFrame();
        };
        ui.Window.RequestFrame();
        Assert.Equal(1, ui.Frames());
        Assert.Equal((11f, Colors.Blue), (box.DesiredSize.Width, box.Fill));

        keepGoing = true;
        ui.Window.RequestFrame();
        Assert.Equal(1, ui.Platform.RenderFrames());
        Assert.Equal(1, ui.Platform.RenderFrames());
        Assert.Equal(13f, box.DesiredSize.Width);
    }

    [Fact]
    public void After_layout_handlers_see_where_elements_ended_up_and_what_they_change_is_laid_out_in_the_same_frame()
    {
        var box = new TestBox(10, 10, Colors.Red);
        var scroll = new ScrollView { Content = box };
        using var ui = new UIHarness(scroll, new Size(100, 100));
        ui.Frames();
        var seen = new List<float>();
        ui.Window.LayoutUpdated += () =>
        {
            seen.Add(box.Bounds.Height);
            // Scroll to the bottom of the box once it is tall enough, which lays out again.
            if (box.Bounds.Height > 100) scroll.ScrollIntoView(new Rect(0, box.Bounds.Height - 1, 1, 1));
        };
        box.ContentSize = new Size(10, 300);
        Assert.Equal(1, ui.Frames());
        Assert.Equal(200, scroll.Offset.Y);
        // Raised again after its own change, which it left alone then.
        Assert.Equal([300f, 300f], seen);
    }
}
