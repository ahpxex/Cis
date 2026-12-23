using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// The title bar the window draws itself where the system draws none (<see cref="IPlatformView.HandlerDrawsTitleBar"/>,
/// Linux compositors that leave frames to apps): the strip, the title, the buttons, the content below, and the room
/// the window makes for it.
/// </summary>
public sealed class WindowTitleBarTests
{
    private static readonly HeadlessOptions s_drawsTitleBars = TestSystemFonts.With(new HeadlessOptions { HandlerDrawsTitleBars = true, OverlayTitleBarHeight = 36 });

    private static Window Make(TitleBarStyle titleBar = TitleBarStyle.Standard, string title = "Notes") => new()
    {
        Title = title,
        InitialSize = new Size(400, 160),
        TitleBar = titleBar,
        Content = new TestBox(),
    };

    private static Point CenterOf(IAccessibilityNode node) => new(node.Bounds.X + (node.Bounds.Width / 2), node.Bounds.Y + (node.Bounds.Height / 2));

    [Fact]
    public void A_standard_window_draws_its_title_bar_above_the_content_which_keeps_its_size()
    {
        var window = Make();
        using var ui = new UIHarness(window, s_drawsTitleBars);
        Assert.True(ui.View.HandlerDrawsTitleBar);
        Assert.True(window.DrawsTitleBar);
        // The view grew by the strip, so the content has the size the app gave, below it.
        Assert.Equal(new Size(400, 196), ui.View.Metrics.Size);
        Assert.Equal(new Rect(0, 36, 400, 160), window.ContentArea);
        Assert.Equal(new Rect(0, 36, 400, 160), window.Content!.Bounds);

        Assert.Equal(new Rect(400 - 46, 0, 46, 36), ui.Driver.Find("Close", AccessibilityRole.Button).Bounds);
        IViewHandler handler = window;
        Assert.Equal(WindowRegion.TitleBar, handler.HitTestWindow(new Point(100, 10)));
        Assert.Equal(WindowRegion.CloseButton, handler.HitTestWindow(new Point(390, 10)));
        Assert.Equal(WindowRegion.Content, handler.HitTestWindow(new Point(100, 100)));
        Assert.Empty(window.AuditLayout());
        // The title is drawn, but read from the window, not from the bar.
        Assert.Contains("\"Notes\"", window.DescribeLayout(), StringComparison.Ordinal);
        Assert.Null(ui.Driver.TryFind("Notes", AccessibilityRole.Text));
    }

    [Fact]
    public void Its_limits_grow_by_the_bar_too()
    {
        var window = Make();
        window.MinSize = new Size(200, 100);
        window.MaxSize = new Size(800, 400);
        using var ui = new UIHarness(window, s_drawsTitleBars);
        Assert.True(ui.View.TryResize(new Size(100, 50)));
        ui.Frames();
        Assert.Equal(new Size(200, 136), ui.View.Metrics.Size);
        Assert.Equal(new Size(200, 100), window.ContentArea.Size);
    }

    [Fact]
    public void Resizing_the_content_leaves_the_bar_its_room()
    {
        var window = Make();
        using var ui = new UIHarness(window, s_drawsTitleBars);
        Assert.Equal(new Size(400, 160), window.ContentSize);
        Assert.True(window.TryResizeContent(new Size(280, 240)));
        ui.Frames();
        Assert.Equal(new Size(280, 276), ui.View.Metrics.Size);
        Assert.Equal(new Size(280, 240), window.ContentSize);
        Assert.Equal(new Size(280, 240), window.ContentArea.Size);
    }

    [Fact]
    public void A_window_sized_to_its_content_has_the_bar_besides()
    {
        var window = Window("Fitted", sizeToContent: SizeToContent.WidthAndHeight,
            content: () => Box(width: 240, height: 90));
        using var ui = new UIHarness(window, s_drawsTitleBars);
        Assert.Equal(new Size(240, 126), ui.View.Metrics.Size);
        Assert.Equal(new Size(240, 90), window.ContentArea.Size);
    }

    [Fact]
    public void Where_the_system_draws_the_title_bar_the_window_draws_none()
    {
        var window = Make();
        using var ui = new UIHarness(window, TestSystemFonts.With(new HeadlessOptions { OverlayTitleBarHeight = 36 }));
        Assert.False(window.DrawsTitleBar);
        Assert.Null(window.WindowButtons);
        Assert.Equal(new Size(400, 160), ui.View.Metrics.Size);
        Assert.Equal(new Rect(0, 0, 400, 160), window.ContentArea);
    }

    [Fact]
    public void An_overlaid_title_bar_has_only_the_windows_buttons_over_the_content()
    {
        var window = Make(TitleBarStyle.Overlay);
        window.ExtendsIntoSafeArea = true;
        using var ui = new UIHarness(window, s_drawsTitleBars);
        Assert.False(window.DrawsTitleBar);
        Assert.NotNull(window.WindowButtons);
        Assert.Equal(new Size(400, 160), ui.View.Metrics.Size);
        Assert.Equal(new Rect(0, 0, 400, 160), window.ContentArea);
        Assert.DoesNotContain("WindowTitleBar", window.DescribeLayout(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_window_without_a_title_bar_or_a_frame_draws_none()
    {
        var none = Make(TitleBarStyle.None);
        using (var ui = new UIHarness(none, s_drawsTitleBars))
        {
            Assert.False(ui.View.HandlerDrawsTitleBar);
            Assert.Null(none.WindowButtons);
            Assert.Equal(new Size(400, 160), ui.View.Metrics.Size);
        }
        var borderless = Make();
        borderless.Borderless = true;
        using (var ui = new UIHarness(borderless, s_drawsTitleBars))
        {
            Assert.False(ui.View.HandlerDrawsTitleBar);
            Assert.Equal(new Size(400, 160), ui.View.Metrics.Size);
        }
    }

    [Fact]
    public void In_full_screen_there_is_no_bar_until_it_leaves_and_the_size_comes_back()
    {
        var window = Make();
        using var ui = new UIHarness(window, s_drawsTitleBars);
        window.SetFullScreen(true);
        ui.Frames();
        Assert.True(window.IsFullScreen);
        Assert.Equal(0, window.ContentArea.Y);
        Assert.Null(ui.Driver.TryFind("Close", AccessibilityRole.Button));
        Assert.Equal(WindowRegion.Content, ((IViewHandler)window).HitTestWindow(new Point(100, 10)));
        Assert.Contains("WindowTitleBar hidden", window.DescribeLayout(), StringComparison.Ordinal);

        window.SetFullScreen(false);
        ui.Frames();
        Assert.Equal(new Size(400, 196), ui.View.Metrics.Size);
        Assert.Equal(new Rect(0, 36, 400, 160), window.ContentArea);
        Assert.NotNull(ui.Driver.TryFind("Close", AccessibilityRole.Button));
    }

    [Fact]
    public void The_apps_menu_bar_is_a_row_of_its_own_under_the_bar()
    {
        var app = new Application(() => Window("Notes", size: new Size(500, 300), content: () => Box()));
        app.MenuBar = () =>
        {
            MenuItem("File", submenu: () => MenuItem("New"));
            EditMenu();
        };
        using var ui = AppSession.Launch(app, new AppSessionOptions
        {
            Platform = TestSystemFonts.With(new HeadlessOptions { HasMenuBar = false, MenusInWindows = WindowMenuStyle.Titles, HandlerDrawsTitleBars = true, OverlayTitleBarHeight = 36 }),
        });
        var band = ui.Window.MenuBarBand;
        Assert.True(band > 0);
        Assert.Equal(new Size(500, 300 + 36 + band), ui.View.Metrics.Size);
        Assert.Equal(new Rect(0, 36 + band, 500, 300), ui.Window.ContentArea);
        var file = ui.Driver.Find("File", AccessibilityRole.MenuItem);
        Assert.True(file.Bounds.Y >= 36);
        Assert.Equal(new Rect(500 - 46, 0, 46, 36), ui.Driver.Find("Close", AccessibilityRole.Button).Bounds);
        Assert.Empty(ui.Window.AuditLayout());
    }

    [Fact]
    public void The_title_fades_while_the_window_hasnt_the_keyboard()
    {
        var window = Make();
        using var ui = new UIHarness(window, s_drawsTitleBars);
        ui.View.SetFocus(true);
        ui.Frames();
        var active = ui.View.Pixels.ToArray();
        ui.View.SetFocus(false);
        ui.Frames();
        Assert.NotEqual(active, ui.View.Pixels.ToArray());
        ui.View.SetFocus(true);
        ui.Frames();
        Assert.Equal(active, ui.View.Pixels.ToArray());
    }

    [Fact]
    public void A_long_title_ends_with_an_ellipsis_before_the_buttons()
    {
        var window = Make(title: "A title much too long to fit in the room the window's bar has for it, between its buttons");
        using var ui = new UIHarness(window, s_drawsTitleBars);
        Assert.Empty(window.AuditLayout());
        Assert.Contains("A title much too long", window.DescribeLayout(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void It_draws_as_the_desktops_own_bars_do(string scheme)
    {
        var window = Make();
        window.Theme = scheme == "dark" ? Theme.Dark : Theme.Light;
        window.Content = new TestBox(fill: window.Theme.Background);
        using var ui = new UIHarness(window, s_drawsTitleBars);
        ui.View.SetFocus(true);
        var close = ui.Driver.Find("Close", AccessibilityRole.Button);
        ui.Move(CenterOf(close).X, CenterOf(close).Y);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"window-title-bar-{scheme}");
    }
}
