namespace Cis.UI.Tests;

/// <summary>A window's life: shown and hidden, asked to close, closed.</summary>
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
}
