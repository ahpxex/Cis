namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    private static PointerEvent Press(PointerEventKind kind, Point at) =>
        new(kind, PointerType.Mouse, 1, at, kind == PointerEventKind.Down ? PointerButtons.Primary : PointerButtons.None,
            PointerButtons.Primary, KeyModifiers.None, 0.5f, TimeSpan.Zero, kind == PointerEventKind.Move ? 0 : 1);

    [Fact]
    public void A_window_without_a_title_bar_asks_of_every_press_whether_it_moves_the_window()
    {
        var platform = new HeadlessPlatform();
        foreach (var options in (ViewOptions[])[new() { TitleBar = TitleBarStyle.None }, new() { Borderless = true, TitleBar = TitleBarStyle.Overlay }])
        {
            var handler = new RecordingHandler { IsTitleBar = p => p.X < 20 };
            var view = (HeadlessView)platform.CreateView(options with { Size = new Size(100, 100) }, handler);
            // No strip of buttons: the safe area is the whole view.
            Assert.Equal(default, view.Metrics.SafeArea);

            view.SendPointer(Press(PointerEventKind.Down, new Point(10, 90)));
            view.SendPointer(Press(PointerEventKind.Up, new Point(60, 90)));
            Assert.Equal(1, view.TitleBarPresses);
            Assert.Equal(["hit test 10,90"], handler.Calls);
            handler.Calls.Clear();
            view.SendPointer(Press(PointerEventKind.Down, new Point(50, 90)));
            view.SendPointer(Press(PointerEventKind.Up, new Point(50, 90)));
            Assert.Equal(["hit test 50,90", "pointer Down", "pointer Up"], handler.Calls);
        }
    }

    [Fact]
    public void A_panel_or_a_window_without_a_frame_is_never_minimized_maximized_in_full_screen_or_a_tab()
    {
        var platform = new HeadlessPlatform();
        foreach (var options in (ViewOptions[])[new() { Borderless = true }, new() { Kind = WindowKind.Utility }, new() { Kind = WindowKind.NonActivating }])
        {
            var view = (HeadlessView)platform.CreateView(options with { TabGroup = options.Borderless ? "documents" : null }, new RecordingHandler());
            Assert.False(view.TrySetMinimized(true));
            Assert.False(view.TrySetMaximized(true));
            Assert.False(view.TrySetFullScreen(true));
            Assert.Null(view.TabGroup);
            Assert.Equal(options.Kind, view.Kind);
            Assert.Equal(options.Borderless, view.Borderless);
            // It is hidden and shown by the app as any window.
            Assert.True(view.TrySetHidden(true));
            Assert.False(view.IsVisible);
            Assert.True(view.TrySetHidden(false));
            Assert.True(view.IsVisible);
        }
    }

    [Fact]
    public void A_utility_panel_hides_while_the_app_is_in_the_background_and_one_over_other_apps_stays()
    {
        var platform = new HeadlessPlatform();
        var utilityHandler = new RecordingHandler();
        var utility = (HeadlessView)platform.CreateView(new ViewOptions { Kind = WindowKind.Utility }, utilityHandler);
        var overOthers = (HeadlessView)platform.CreateView(new ViewOptions { Kind = WindowKind.NonActivating }, new RecordingHandler());
        var standard = (HeadlessView)platform.CreateView(new ViewOptions(), new RecordingHandler());

        platform.SetActive(false);
        Assert.False(utility.IsVisible);
        Assert.Equal(["visible False"], utilityHandler.Calls);
        Assert.True(overOthers.IsVisible);
        Assert.True(standard.IsVisible);
        platform.SetActive(true);
        Assert.True(utility.IsVisible);
        Assert.Equal(["visible False", "visible True"], utilityHandler.Calls);
    }

    [Fact]
    public void An_owned_window_hides_and_minimizes_with_its_owner_and_closes_before_it()
    {
        var platform = new HeadlessPlatform();
        var ownerHandler = new RecordingHandler();
        var owner = (HeadlessView)platform.CreateView(new ViewOptions(), ownerHandler);
        var paletteHandler = new RecordingHandler();
        var palette = (HeadlessView)platform.CreateView(new ViewOptions { Kind = WindowKind.Utility, Owner = owner }, paletteHandler);
        var nestedHandler = new RecordingHandler();
        var nested = (HeadlessView)platform.CreateView(new ViewOptions { Owner = palette }, nestedHandler);
        Assert.Same(owner, palette.Owner);
        Assert.Equal([palette], owner.Owned);
        Assert.Equal([nested], palette.Owned);

        Assert.True(owner.TrySetMinimized(true));
        Assert.False(palette.IsVisible);
        Assert.False(nested.IsVisible);
        Assert.Equal(["visible False"], paletteHandler.Calls);
        Assert.Equal(["visible False"], nestedHandler.Calls);
        Assert.True(owner.TrySetMinimized(false));
        Assert.True(palette.IsVisible);
        Assert.True(nested.IsVisible);
        Assert.True(owner.TrySetHidden(true));
        Assert.False(nested.IsVisible);
        Assert.True(owner.TrySetHidden(false));
        Assert.True(nested.IsVisible);
        // Hidden itself, an owned window stays hidden as its owner shows.
        Assert.True(palette.TrySetHidden(true));
        Assert.True(owner.TrySetMinimized(true));
        Assert.True(owner.TrySetMinimized(false));
        Assert.False(palette.IsVisible);
        Assert.True(palette.TrySetHidden(false));

        // Closing the owner closes what it owns first, the most nested first, none of them asked.
        paletteHandler.Calls.Clear();
        nestedHandler.Calls.Clear();
        ownerHandler.Calls.Clear();
        var order = new List<string>();
        nestedHandler.OnClosedCalled = () => order.Add("nested");
        paletteHandler.OnClosedCalled = () => order.Add("palette");
        ownerHandler.OnClosedCalled = () => order.Add("owner");
        owner.Dispose();
        Assert.Equal(["nested", "palette", "owner"], order);
        Assert.True(palette.IsClosed);
        Assert.True(nested.IsClosed);
        Assert.Empty(owner.Owned);

        // An owner is an open view of the same platform.
        Assert.Throws<ArgumentException>(() => platform.CreateView(new ViewOptions { Owner = owner }, new RecordingHandler()));
        var other = new HeadlessPlatform().CreateView(new ViewOptions(), new RecordingHandler());
        Assert.Throws<ArgumentException>(() => platform.CreateView(new ViewOptions { Owner = other }, new RecordingHandler()));
    }

    [Fact]
    public void A_see_through_window_is_drawn_as_the_platform_can_show_it()
    {
        var platform = new HeadlessPlatform();
        var plain = platform.CreateView(new ViewOptions(), new RecordingHandler());
        Assert.False(plain.IsTransparent);
        Assert.Equal(WindowBackdrop.None, plain.Backdrop);
        var transparent = platform.CreateView(new ViewOptions { Transparent = true }, new RecordingHandler());
        Assert.True(transparent.IsTransparent);
        var frosted = platform.CreateView(new ViewOptions { Backdrop = WindowBackdrop.Hud }, new RecordingHandler());
        Assert.Equal(WindowBackdrop.Hud, frosted.Backdrop);

        // Where the platform can't, the view says so and the handler draws an opaque background.
        var limited = new HeadlessPlatform(new HeadlessOptions { SupportsTransparency = false, Backdrops = [WindowBackdrop.Window] });
        Assert.False(limited.CreateView(new ViewOptions { Transparent = true }, new RecordingHandler()).IsTransparent);
        Assert.Equal(WindowBackdrop.None, limited.CreateView(new ViewOptions { Backdrop = WindowBackdrop.Hud }, new RecordingHandler()).Backdrop);
        Assert.Equal(WindowBackdrop.Window, limited.CreateView(new ViewOptions { Backdrop = WindowBackdrop.Window }, new RecordingHandler()).Backdrop);
    }
}
