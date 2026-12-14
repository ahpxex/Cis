using Cis.Platform;
using Cis.Platform.Headless;

namespace Cis.UI.Tests;

public class WindowShapeTests
{
    // The alpha of the captured frame's pixel at a point (premultiplied BGRA).
    private static byte AlphaAt(CapturedFrame frame, float x, float y)
    {
        var px = (int)(x * frame.Scale);
        var py = (int)(y * frame.Scale);
        return frame.Pixels[(py * frame.PixelWidth + px) * 4 + 3];
    }

    [Theory]
    [InlineData(true, WindowBackdrop.None)]
    [InlineData(false, WindowBackdrop.Hud)]
    public async Task A_see_through_window_is_drawn_on_nothing_where_its_content_draws_nothing(bool transparent, WindowBackdrop backdrop)
    {
        var content = new TestBox(20, 20, Colors.Red) { HorizontalAlignment = Alignment.Start };
        var window = new Window { InitialSize = new Size(40, 20), Content = content, Transparent = transparent, Backdrop = backdrop };
        Assert.False(window.IsSeeThrough);
        using var ui = new UIHarness(window);
        ui.Frames();
        Assert.True(window.IsSeeThrough);
        Assert.Equal(transparent, ui.View.IsTransparent);
        Assert.Equal(backdrop, ui.View.Backdrop);
        var frame = await ui.View.CaptureAsync();
        Assert.Equal(255, AlphaAt(frame, 5, 10));
        Assert.Equal(0, AlphaAt(frame, 30, 10));
    }

    [Fact]
    public async Task A_window_the_platform_cant_make_see_through_paints_its_background()
    {
        var window = new Window { InitialSize = new Size(40, 20), Content = new TestBox(), Transparent = true, Backdrop = WindowBackdrop.Menu };
        using var ui = new UIHarness(window, new HeadlessOptions { SupportsTransparency = false, Backdrops = [] });
        ui.Frames();
        Assert.False(window.IsSeeThrough);
        Assert.Equal(255, AlphaAt(await ui.View.CaptureAsync(), 30, 10));
    }

    [Fact]
    public void A_window_without_a_title_bar_moves_from_what_is_marked_to_where_nothing_on_the_way_uses_the_press()
    {
        var clicks = 0;
        var button = new Button("Go") { HorizontalAlignment = Alignment.End };
        button.Click += () => clicks++;
        var header = new Grid { button };
        header.MovesWindow = true;
        header.Background = Colors.Gray;
        var body = new TestBox(10, 10, Colors.White) { VerticalAlignment = Alignment.Stretch };
        var root = new Grid { Rows = [GridLength.Auto, GridLength.Fill()] };
        root.Add(header, 0, 0);
        root.Add(body, 1, 0);
        var window = new Window { InitialSize = new Size(300, 100), Content = root, TitleBar = TitleBarStyle.None };
        using var ui = new UIHarness(window);
        ui.Frames();
        IViewHandler handler = window;
        Assert.Equal(WindowRegion.TitleBar, handler.HitTestWindow(new Point(20, 10)));
        Assert.Equal(WindowRegion.Content, handler.HitTestWindow(new Point(button.Bounds.X + 4, 10)));
        Assert.Equal(WindowRegion.Content, handler.HitTestWindow(new Point(20, 60)));

        ui.Click(20, 10);
        ui.Click(button.Bounds.X + 4, 10);
        Assert.Equal((1, 1), (ui.View.TitleBarPresses, clicks));
    }

    [Fact]
    public void An_element_marked_to_move_the_window_does_below_an_overlaid_title_bar_too()
    {
        // A background takes the pointer, as a grab handle's does.
        var handle = new Grid { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.End };
        handle.Width = 40;
        handle.Height = 20;
        handle.Background = Colors.Gray;
        handle.MovesWindow = true;
        var window = new Window { InitialSize = new Size(200, 120), Content = handle, TitleBar = TitleBarStyle.Overlay };
        using var ui = new UIHarness(window);
        ui.Frames();
        IViewHandler handler = window;
        Assert.Equal(WindowRegion.TitleBar, handler.HitTestWindow(new Point(10, 110)));
        Assert.Equal(WindowRegion.Content, handler.HitTestWindow(new Point(100, 110)));
        Assert.Equal(WindowRegion.TitleBar, handler.HitTestWindow(new Point(100, 5)));
    }

    [Fact]
    public void A_window_opens_as_the_kind_asked_owned_by_another_and_closes_with_it()
    {
        using var ui = new UIHarness(new TestBox());
        ui.Frames();
        var closed = new List<string>();
        var palette = new Window { Title = "Palette", Kind = WindowKind.Utility, Owner = ui.Window, Borderless = true, Content = new TestBox() };
        palette.Closed += () => closed.Add("palette");
        ui.Window.Closed += () => closed.Add("main");
        palette.Open(ui.Platform, ui.Fonts);
        var view = ui.Platform.Views.Single(v => v.Title == "Palette");
        Assert.Equal(WindowKind.Utility, view.Kind);
        Assert.True(view.Borderless);
        Assert.Same(ui.View, view.Owner);

        ui.Window.Close();
        Assert.Equal(["palette", "main"], closed);
        Assert.False(palette.IsOpen);

        // The owner is open when the window opens.
        using var other = new UIHarness(new TestBox());
        var orphan = new Window { Owner = new Window(), Content = new TestBox() };
        Assert.Throws<InvalidOperationException>(() => orphan.Open(other.Platform, other.Fonts));
    }
}
