namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    [Fact]
    public void A_window_has_the_traits_the_app_asks_for_where_the_platform_has_them()
    {
        var platform = new HeadlessPlatform();
        var view = (HeadlessView)platform.CreateView(new ViewOptions { TitleBar = TitleBarStyle.Overlay }, new RecordingHandler());
        Assert.True(view.TrySetOpacity(0.5f) && view.TrySetContentProtected(true) && view.TrySetOnAllDesktops(true) && view.TrySetListed(false));
        Assert.True(view.TrySetWindowButtons(false, new Point(12, 14)));
        Assert.Equal((0.5f, true, true, false, false, new Point(12, 14)),
            (view.Opacity, view.IsContentProtected, view.IsOnAllDesktops, view.IsListed, view.ShowsWindowButtons, view.WindowButtonsPosition));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.TrySetOpacity(1.1f));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.TrySetOpacity(float.NaN));

        // Only over an overlaid title bar can its buttons move, a borderless window has none, and a panel is never listed.
        var plain = (HeadlessView)platform.CreateView(new ViewOptions(), new RecordingHandler());
        Assert.False(plain.TrySetWindowButtons(true, new Point(1, 1)));
        Assert.True(plain.TrySetWindowButtons(false));
        var borderless = (HeadlessView)platform.CreateView(new ViewOptions { Borderless = true }, new RecordingHandler());
        Assert.False(borderless.TrySetWindowButtons(false));
        var panel = (HeadlessView)platform.CreateView(new ViewOptions { Kind = WindowKind.Utility }, new RecordingHandler());
        Assert.False(panel.TrySetListed(false));

        var wayland = new HeadlessPlatform(new HeadlessOptions { WindowTraits = HeadlessWindowTraits.None });
        view = (HeadlessView)wayland.CreateView(new ViewOptions(), new RecordingHandler());
        Assert.False(view.TrySetOpacity(0.5f) || view.TrySetContentProtected(true) || view.TrySetOnAllDesktops(true) || view.TrySetListed(false) || view.TrySetWindowButtons(false));
        Assert.Equal((1f, false, false, true, true), (view.Opacity, view.IsContentProtected, view.IsOnAllDesktops, view.IsListed, view.ShowsWindowButtons));
    }

    [Fact]
    public void The_users_resizing_keeps_to_the_ratio_and_the_apps_doesnt()
    {
        var platform = new HeadlessPlatform();
        var view = (HeadlessView)platform.CreateView(new ViewOptions { Size = new Size(400, 300) }, new RecordingHandler());
        Assert.True(view.TrySetAspectRatio(2, new Size(0, 20)));
        Assert.Equal(new Size(400, 300), view.Metrics.Size);
        view.Resize(new Size(600, 300));
        Assert.Equal(new Size(600, 320), view.Metrics.Size);
        view.Resize(new Size(600, 120));
        Assert.Equal(new Size(200, 120), view.Metrics.Size);
        Assert.True(view.TryResize(new Size(500, 500)));
        Assert.Equal(new Size(500, 500), view.Metrics.Size);
        Assert.True(view.TrySetAspectRatio(null));
        view.Resize(new Size(300, 299));
        Assert.Equal(new Size(300, 299), view.Metrics.Size);
    }

    [Fact]
    public void Kiosk_mode_is_full_screen_no_one_else_leaves_and_gives_back_what_was()
    {
        var platform = new HeadlessPlatform();
        var view = (HeadlessView)platform.CreateView(new ViewOptions(), new RecordingHandler());
        var before = view.Placement;
        Assert.True(view.TrySetKiosk(true));
        platform.RunPending();
        Assert.True(view.IsKiosk && view.Placement!.Value.IsFullScreen);
        Assert.False(view.TrySetFullScreen(false));
        Assert.True(view.TrySetKiosk(false));
        platform.RunPending();
        Assert.Equal(before, view.Placement);

        // In full screen before, it stays so after.
        Assert.True(view.TrySetFullScreen(true));
        platform.RunPending();
        Assert.True(view.TrySetKiosk(true) && view.TrySetKiosk(false));
        platform.RunPending();
        Assert.True(view.Placement!.Value.IsFullScreen);

        var borderless = (HeadlessView)platform.CreateView(new ViewOptions { Borderless = true }, new RecordingHandler());
        Assert.False(borderless.TrySetKiosk(true));
    }
}
