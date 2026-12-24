using Cis.Platform;
using Cis.Platform.Headless;

namespace Cis.UI.Tests;

public class WindowTraitsTests
{
    [Fact]
    public void What_is_asked_before_a_window_opens_and_while_it_is_open_reaches_the_platform()
    {
        var window = new Window
        {
            InitialSize = new Size(300, 200),
            TitleBar = TitleBarStyle.Overlay,
            Opacity = 0.8f,
            IsContentProtected = true,
            ShowsOnAllDesktops = true,
            IsListed = false,
            WindowButtonsPosition = new Point(20, 18),
            AspectRatio = 1.5f,
            Content = new TestBox(),
        };
        using var ui = new UIHarness(window);
        Assert.Equal((0.8f, true, true, false, true, new Point(20, 18)),
            (ui.View.Opacity, ui.View.IsContentProtected, ui.View.IsOnAllDesktops, ui.View.IsListed, ui.View.ShowsWindowButtons, ui.View.WindowButtonsPosition));
        ui.View.Resize(new Size(450, 200));
        Assert.Equal(new Size(450, 300), ui.View.Metrics.Size);

        window.Opacity = 1;
        window.IsContentProtected = window.ShowsOnAllDesktops = window.ShowsWindowButtons = false;
        window.IsListed = true;
        window.AspectRatio = null;
        Assert.Equal((1f, false, false, true, false), (ui.View.Opacity, ui.View.IsContentProtected, ui.View.IsOnAllDesktops, ui.View.IsListed, ui.View.ShowsWindowButtons));
        ui.View.Resize(new Size(450, 210));
        Assert.Equal(new Size(450, 210), ui.View.Metrics.Size);

        Assert.Throws<ArgumentOutOfRangeException>(() => window.Opacity = -0.1f);
        Assert.Throws<ArgumentOutOfRangeException>(() => window.AspectRatio = 0);
    }

    [Fact]
    public void What_the_platform_doesnt_have_reads_as_it_was()
    {
        var window = new Window { TitleBar = TitleBarStyle.Overlay, IsContentProtected = true, IsListed = false, Opacity = 0.5f, Content = new TestBox() };
        Assert.True(window.IsContentProtected);
        using var ui = new UIHarness(window, new HeadlessOptions { WindowTraits = HeadlessWindowTraits.Buttons });
        Assert.Equal((false, true, 1f), (window.IsContentProtected, window.IsListed, window.Opacity));
        window.ShowsOnAllDesktops = true;
        Assert.False(window.ShowsOnAllDesktops);
        // Refused the place, the buttons are still hidden as asked.
        window.WindowButtonsPosition = new Point(9, 9);
        window.ShowsWindowButtons = false;
        Assert.Null(window.WindowButtonsPosition);
        Assert.False(ui.View.ShowsWindowButtons);
    }

    [Fact]
    public void Kiosk_mode_holds_the_window_in_full_screen()
    {
        using var ui = new UIHarness(new Window { IsKiosk = true, Content = new TestBox() });
        ui.Frames();
        Assert.True(ui.Window.IsFullScreen);
        ui.Window.SetFullScreen(false);
        ui.Frames();
        Assert.True(ui.Window.IsFullScreen);
        ui.Window.IsKiosk = false;
        ui.Frames();
        Assert.False(ui.Window.IsFullScreen);

        using var panel = new UIHarness(new Window { Borderless = true, IsKiosk = true, Content = new TestBox() });
        Assert.False(panel.Window.IsKiosk);
    }

    [Fact]
    public void The_buttons_the_window_draws_go_when_they_arent_wanted()
    {
        var window = new Window { TitleBar = TitleBarStyle.Overlay, ShowsWindowButtons = false, Content = new TestBox() };
        using var ui = new UIHarness(window, new HeadlessOptions { HandlerDrawsWindowButtons = true, OverlayTitleBarHeight = 32 });
        Assert.DoesNotContain("Minimize", ui.Driver.DescribeTree(), StringComparison.Ordinal);
        window.ShowsWindowButtons = true;
        ui.Frames();
        _ = ui.Driver.Find("Minimize", AccessibilityRole.Button);
        // Back from full screen, hidden ones stay so.
        window.ShowsWindowButtons = false;
        window.SetFullScreen(true);
        ui.Frames();
        window.SetFullScreen(false);
        ui.Frames();
        Assert.DoesNotContain("Minimize", ui.Driver.DescribeTree(), StringComparison.Ordinal);
    }
}
