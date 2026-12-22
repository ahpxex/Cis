namespace Cis.Platform.Headless.Tests;

/// <summary>Popup windows the platform places itself (<see cref="HeadlessOptions.PlacesPopupWindows"/>), as Wayland's compositors do.</summary>
public partial class HeadlessTests
{
    private static readonly HeadlessOptions s_placing = new() { SupportsPopupWindows = true, PlacesPopupWindows = true };

    /// <summary>An owner 200×100 at 100, 100 on the main screen, and a hidden popup window of it.</summary>
    private static (HeadlessPlatform Platform, HeadlessView Owner, HeadlessView Popup, RecordingHandler Handler) OpenPlacing(HeadlessOptions? options = null)
    {
        var platform = new HeadlessPlatform(options ?? s_placing);
        var owner = (HeadlessView)platform.CreateView(new ViewOptions { Size = new Size(200, 100), Placement = new WindowPlacement(new Rect(100, 100, 200, 100), false, false, false) },
            new RecordingHandler());
        var handler = new RecordingHandler();
        var popup = (HeadlessView)platform.CreateView(new ViewOptions { Kind = WindowKind.Popup, Owner = owner, Size = new Size(10, 10), Transparent = true, Hidden = true }, handler);
        handler.View = popup;
        return (platform, owner, popup, handler);
    }

    private static PopupPosition Below(IPlatformView parent, Rect anchor, Size size) => new()
    {
        Parent = parent,
        Anchor = anchor,
        Size = size,
        Side = PopupSide.Below,
        Gap = 4,
        Adjustments = PopupAdjustments.FlipY | PopupAdjustments.SlideX | PopupAdjustments.ResizeX | PopupAdjustments.ResizeY,
        Outset = new Thickness(6, 2, 6, 10),
    };

    [Fact]
    public void Only_a_platform_asked_to_places_popup_windows_itself()
    {
        Assert.False(new HeadlessPlatform(new HeadlessOptions { SupportsPopupWindows = true }).PlacesPopupWindows);
        // Not without popup windows.
        Assert.False(new HeadlessPlatform(new HeadlessOptions { PlacesPopupWindows = true }).PlacesPopupWindows);
        Assert.True(new HeadlessPlatform(s_placing).PlacesPopupWindows);

        // Elsewhere, a popup window isn't placed by the system, and a window isn't one.
        var platform = new HeadlessPlatform(new HeadlessOptions { SupportsPopupWindows = true });
        var owner = (HeadlessView)platform.CreateView(new ViewOptions(), new RecordingHandler());
        var popup = (HeadlessView)platform.CreateView(new ViewOptions { Kind = WindowKind.Popup, Owner = owner }, new RecordingHandler());
        Assert.False(popup.TryPlacePopup(Below(owner, new Rect(10, 10, 40, 20), new Size(80, 60))));
        var (_, placingOwner, _, _) = OpenPlacing();
        Assert.False(placingOwner.TryPlacePopup(Below(placingOwner, new Rect(10, 10, 40, 20), new Size(80, 60))));
    }

    [Fact]
    public void A_popup_window_is_placed_beside_its_anchor_from_posted_work_its_size_told_first()
    {
        var (platform, owner, popup, handler) = OpenPlacing();
        // The app neither moves nor sizes it.
        Assert.False(popup.TryMove(new Point(0, 0)));
        Assert.False(popup.TryResize(new Size(50, 50)));

        Assert.True(popup.TryPlacePopup(Below(owner, new Rect(10, 30, 40, 20), new Size(80, 60))));
        Assert.True(popup.TrySetHidden(false));
        // Not yet: shown only once placed.
        Assert.False(popup.IsVisible);
        Assert.Null(popup.PopupBounds);
        Assert.Empty(handler.PopupPlacements);
        handler.Calls.Clear();
        platform.RunPending();

        Assert.Equal(new Rect(10, 54, 80, 60), popup.PopupBounds);
        Assert.Same(owner, popup.PopupParent);
        // The view is the placed part and the outset, where that is on the desktop.
        Assert.Equal(new Size(92, 72), popup.Metrics.Size);
        Assert.Equal(new Rect(100 + 10 - 6, 100 + 54 - 2, 92, 72), popup.DesktopBounds);
        Assert.Equal(["metrics 92x72@1", "placed 10,54 80x60", "visible True"], handler.Calls);
        Assert.True(popup.IsVisible);
        Assert.True(popup.IsFrameRequested);
        platform.RenderFrames();
        Assert.Equal(1, popup.FrameCount);
        Assert.Equal(92, popup.PixelWidth);
    }

    [Fact]
    public void Asked_again_it_is_moved_and_only_the_last_request_is_answered()
    {
        var (platform, owner, popup, handler) = OpenPlacing();
        Assert.True(popup.TrySetHidden(false));
        Assert.True(popup.TryPlacePopup(Below(owner, new Rect(10, 30, 40, 20), new Size(80, 60))));
        Assert.True(popup.TryPlacePopup(Below(owner, new Rect(20, 30, 40, 20), new Size(80, 60))));
        platform.RunPending();
        Assert.Equal([new Rect(20, 54, 80, 60)], handler.PopupPlacements);
        Assert.True(popup.TryPlacePopup(Below(owner, new Rect(20, 30, 40, 20), new Size(120, 60))));
        platform.RunPending();
        Assert.Equal(new Rect(20, 54, 120, 60), handler.PopupPlacements[^1]);
        Assert.Equal(new Size(132, 72), popup.Metrics.Size);
        Assert.Equal(3, popup.PopupRequests);
    }

    [Fact]
    public void Kept_on_the_screen_it_is_flipped_slid_and_made_smaller_as_the_request_allows()
    {
        // The screen's work area is 0, 25 to 1440, 900; the owner's content is at 100, 100.
        var (platform, owner, popup, _) = OpenPlacing();
        Assert.True(popup.TrySetHidden(false));
        // Near the foot: above the anchor.
        Assert.True(popup.TryPlacePopup(Below(owner, new Rect(10, 700, 40, 20), new Size(80, 200))));
        platform.RunPending();
        Assert.Equal(new Rect(10, 700 - 4 - 200, 80, 200), popup.PopupBounds);
        // Past the right edge: slid back.
        Assert.True(popup.TryPlacePopup(Below(owner, new Rect(1300, 30, 40, 20), new Size(200, 60))));
        platform.RunPending();
        Assert.Equal(new Rect(1440 - 100 - 200, 54, 200, 60), popup.PopupBounds);
        // Too tall for either side: cut at the screen's foot below.
        Assert.True(popup.TryPlacePopup(Below(owner, new Rect(10, 300, 40, 20), new Size(80, 900))));
        platform.RunPending();
        Assert.Equal(new Rect(10, 324, 80, 900 - 100 - 324), popup.PopupBounds);
        Assert.Equal(new Size(92, 476 + 12), popup.Metrics.Size);
    }

    [Fact]
    public void A_popup_window_beside_another_is_placed_once_that_one_is_and_dismissed_with_it()
    {
        var (platform, owner, menu, menuHandler) = OpenPlacing();
        var subHandler = new RecordingHandler();
        var submenu = (HeadlessView)platform.CreateView(new ViewOptions { Kind = WindowKind.Popup, Owner = owner, Transparent = true }, subHandler);
        subHandler.View = submenu;
        Assert.True(menu.TrySetHidden(false));
        Assert.True(menu.TryPlacePopup(Below(owner, new Rect(10, 30, 40, 20), new Size(80, 60))));
        // Beside the menu before it is placed: it waits for it.
        Assert.True(submenu.TryPlacePopup(new PopupPosition { Parent = menu, Anchor = new Rect(6, 10, 80, 20), Size = new Size(70, 40), Side = PopupSide.Right }));
        platform.RunPending();
        platform.RunPending();
        Assert.Equal(new Rect(10, 54, 80, 60), menu.PopupBounds);
        Assert.Equal(new Rect(86, 10, 70, 40), submenu.PopupBounds);
        Assert.Same(menu, submenu.PopupParent);
        // In the menu's view's coordinates: its desktop bounds follow the menu's placed part.
        Assert.Equal(new Rect(100 + 10 - 6 + 86, 100 + 54 - 2 + 10, 70, 40), submenu.DesktopBounds);

        // Taken off the screen by the system, the menu's own popup first.
        menuHandler.Calls.Clear();
        subHandler.Calls.Clear();
        menu.Dismiss();
        Assert.Equal(["visible False", "dismissed"], menuHandler.Calls);
        Assert.Equal(["visible False", "dismissed"], subHandler.Calls);
        Assert.True(menu.IsHidden);
        Assert.True(submenu.IsHidden);
        Assert.Null(submenu.PopupBounds);
        Assert.Throws<InvalidOperationException>(menu.Dismiss);

        // Shown again, placed anew from the request kept.
        Assert.True(menu.TrySetHidden(false));
        platform.RunPending();
        Assert.Equal(new Rect(10, 54, 80, 60), menu.PopupBounds);
        Assert.Null(submenu.PopupBounds);
    }

    [Fact]
    public void Hiding_or_closing_the_owner_takes_its_popup_windows_off_the_screen()
    {
        var (platform, owner, popup, handler) = OpenPlacing();
        Assert.True(popup.TrySetHidden(false));
        Assert.True(popup.TryPlacePopup(Below(owner, new Rect(10, 30, 40, 20), new Size(80, 60))));
        platform.RunPending();
        Assert.True(owner.TrySetHidden(true));
        Assert.Equal([null], handler.PopupPlacements.Skip(1));
        Assert.True(popup.IsHidden);
        Assert.Null(popup.PopupBounds);
        // An app hiding its popup window hears nothing of it.
        Assert.True(owner.TrySetHidden(false));
        Assert.True(popup.TrySetHidden(false));
        platform.RunPending();
        Assert.NotNull(popup.PopupBounds);
        Assert.True(popup.TrySetHidden(true));
        Assert.Null(popup.PopupBounds);
        Assert.Equal(3, handler.PopupPlacements.Count);
        Assert.True(popup.TrySetHidden(false));
        platform.RunPending();
        Assert.Equal(4, handler.PopupPlacements.Count);

        var order = new List<string>();
        handler.OnClosedCalled = () => order.Add("popup closed");
        owner.Dispose();
        Assert.Equal(["placed 10,54 80x60", "dismissed"], handler.Calls.Where(call => call is "dismissed" || call.StartsWith("placed", StringComparison.Ordinal)).TakeLast(2));
        Assert.Equal(["popup closed"], order);
    }

    [Fact]
    public void A_request_beside_a_view_it_cant_go_beside_or_with_a_bad_length_throws()
    {
        var (platform, owner, popup, _) = OpenPlacing();
        var other = platform.CreateView(new ViewOptions(), new RecordingHandler());
        Assert.Throws<ArgumentException>(() => popup.TryPlacePopup(Below(other, new Rect(0, 0, 10, 10), new Size(10, 10))));
        Assert.Throws<ArgumentException>(() => popup.TryPlacePopup(Below(popup, new Rect(0, 0, 10, 10), new Size(10, 10))));
        Assert.Throws<ArgumentException>(() => popup.TryPlacePopup(Below(owner, new Rect(0, 0, -1, 10), new Size(10, 10))));
        Assert.Throws<ArgumentException>(() => popup.TryPlacePopup(Below(owner, new Rect(0, 0, 10, 10), new Size(float.NaN, 10))));
        Assert.Throws<ArgumentException>(() => popup.TryPlacePopup(Below(owner, new Rect(0, 0, 10, 10), new Size(10, 10)) with { Gap = -1 }));
        Assert.Throws<ArgumentException>(() => popup.TryPlacePopup(Below(owner, new Rect(0, 0, 10, 10), new Size(10, 10)) with { Outset = new Thickness(-1) }));
        Assert.Null(popup.PopupRequest);
    }
}
