using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// Popups on windows of their own, where the platform has them: beside an element they reach past the window's edges
/// inside the screen, their elements still in the window's tree, focus and input; dialogs and notices stay in the
/// window. The headless platform has popup windows only when asked, as here.
/// </summary>
public class PopupWindowTests
{
    private static readonly string[] s_fruit = ["Apple", "Banana", "Cherry", "Dragon fruit"];

    private static HeadlessOptions WithPopupWindows(float scale = 1) => new() { SupportsPopupWindows = true, Scale = scale };

    /// <summary>A short window with a combo box of fruit near its foot, a button above it.</summary>
    private static (UIHarness Ui, Signal<string> Choice, ComboBox Combo) ComboNearFoot(bool checkFrames = true, WindowPlacement? placement = null,
        HeadlessOptions? options = null)
    {
        var choice = new Signal<string>("Banana");
        ComboBox? combo = null;
        var window = Window("Fruit", size: new Size(260, 110), content: () =>
            StackPanel(horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.End, spacing: 8, margin: 12, content: () =>
            {
                Button("Before");
                combo = ComboBox(choice, s_fruit, accessibilityLabel: "Fruit");
            }));
        if (placement is { } at) window.InitialPlacement = at;
        var ui = new UIHarness(window, options ?? WithPopupWindows(), checkFrames);
        ui.Frames();
        return (ui, choice, combo!);
    }

    private static void ClickOn(UIHarness ui, Element element)
    {
        var center = element.BoundsInWindow.Center;
        ui.Click(center.X, center.Y);
        ui.Frames();
    }

    private static List<MenuItem> Rows(UIHarness ui) =>
        ui.Window.Popups is [{ Content: Menu list }] ? [.. list.OfType<MenuItem>()] : [];

    /// <summary>The popup windows the platform has open (shown or kept hidden for the next popup).</summary>
    private static List<HeadlessView> PopupViews(UIHarness ui) => [.. ui.Platform.Views.Where(view => view.Kind == WindowKind.Popup && !view.IsClosed)];

    private static HeadlessView ShownPopupView(UIHarness ui) => Assert.Single(PopupViews(ui), view => view.IsVisible);

    /// <summary>The premultiplied BGRA pixel of <paramref name="view"/> at a point in its logical units.</summary>
    private static (byte B, byte G, byte R, byte A) PixelAt(HeadlessView view, Point point, float scale)
    {
        var x = (int)(point.X * scale);
        var y = (int)(point.Y * scale);
        var at = ((y * view.PixelWidth) + x) * 4;
        var pixels = view.Pixels;
        return (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]);
    }

    [Fact]
    public void A_combo_box_near_the_window_foot_opens_its_list_below_it_on_a_window_of_its_own_reaching_past_the_window()
    {
        var (ui, _, combo) = ComboNearFoot();
        using var _ = ui;
        var windowBefore = ui.View.Pixels.ToArray();
        ClickOn(ui, combo);
        var popup = Assert.Single(ui.Window.Popups);
        Assert.True(popup.IsOnOwnWindow);
        var list = Assert.IsType<Menu>(popup.Content);
        // Below it, all of it, past the window's foot: no longer squeezed into the room the window has.
        var bounds = list.BoundsInWindow;
        Assert.True(bounds.Y >= combo.BoundsInWindow.Bottom);
        Assert.True(bounds.Bottom > ui.Window.Metrics.Size.Height);
        Assert.Equal(list.DesiredSize.Height, bounds.Height, 0.01f);
        Assert.Equal(s_fruit, Rows(ui).Select(row => row.Text));

        // Its window is over it on the desktop, owned by the window's, and drew it; the window's view didn't.
        var view = ShownPopupView(ui);
        Assert.Same(ui.View, view.Owner);
        var desktop = ui.View.DesktopBounds!.Value;
        var area = Assert.IsType<PopupSurface>(popup.Surface).Area;
        Assert.True(area.Contains(bounds));
        Assert.Equal(new Rect(desktop.X + area.X, desktop.Y + area.Y, area.Width, area.Height), view.DesktopBounds);
        Assert.True(view.FrameCount > 0);
        Assert.Equal(255, PixelAt(view, bounds.Center - area.TopLeft, 1).A);
        Assert.False(view.IsFocused);
        Assert.True(ui.View.IsFocused);
        // Where the list is over the window, the window's view shows what is under it, as before it opened.
        var inWindow = new Point(bounds.X + 20, ui.Window.Metrics.Size.Height - 2);
        Assert.True(bounds.Contains(inWindow));
        var at = (((int)inWindow.Y * ui.View.PixelWidth) + (int)inWindow.X) * 4;
        Assert.Equal(windowBefore.AsSpan(at, 4).ToArray(), ui.View.Pixels.Slice(at, 4).ToArray());
        // It is read in the window's tree, where it is on the screen.
        var cherry = ui.Driver.Find("Cherry", AccessibilityRole.MenuItem);
        Assert.True(cherry.Bounds.Bottom > ui.Window.Metrics.Size.Height);
        Assert.Contains("on a window of its own", ui.Window.DescribeLayout(), StringComparison.Ordinal);
        Assert.Empty(ui.Window.AuditLayout());
    }

    [Fact]
    public void Clicking_an_item_on_the_popup_window_chooses_it_and_focus_comes_back()
    {
        var (ui, choice, combo) = ComboNearFoot();
        using var _ = ui;
        ClickOn(ui, combo);
        var cherry = Rows(ui)[2];
        var center = cherry.BoundsInWindow.Center;
        // The press goes to the popup's window, as the system sends it there.
        Assert.Same(ui.Window.Popups[0].Surface, ui.Window.SurfaceAt(center));
        var view = ShownPopupView(ui);
        ui.Driver.Click(ui.Driver.Find("Cherry", AccessibilityRole.MenuItem));
        ui.Frames();
        Assert.Equal("Cherry", choice.Value);
        Assert.Empty(ui.Window.Popups);
        Assert.Same(combo, ui.Window.FocusedElement);
        // Its window hid, kept for the next popup.
        Assert.False(view.IsVisible);
        Assert.False(view.IsClosed);
    }

    [Fact]
    public void Hovering_on_the_popup_window_reaches_the_item_under_the_pointer_and_redraws_only_what_changed()
    {
        var (ui, _, combo) = ComboNearFoot();
        using var _ = ui;
        ClickOn(ui, combo);
        var rows = Rows(ui);
        var view = ShownPopupView(ui);
        var frames = view.FrameCount;
        var center = rows[3].BoundsInWindow.Center;
        ui.Move(center.X, center.Y);
        ui.Frames();
        Assert.True(rows[3].IsPointerOver);
        // Drawn again on the popup's window, only what changed there (checked against a whole frame each time).
        Assert.True(view.FrameCount > frames);
        Assert.NotNull(view.LastDamage);
        Assert.True(view.LastDamage!.Value.Height < view.Metrics.Size.Height);
    }

    [Fact]
    public void The_pointer_takes_its_shape_on_the_window_it_is_over()
    {
        var open = new Signal<bool>(false);
        Button? anchor = null;
        using var ui = new UIHarness(Window("Shapes", size: new Size(220, 70), content: () =>
            StackPanel(padding: 8, verticalAlignment: Alignment.End, content: () =>
            {
                anchor = Button("Help");
                Popover(open, anchor, () => Link("Read the guide", url: new Uri("https://example.com/guide")), takesFocus: false);
            })), WithPopupWindows());
        ui.Frames();
        open.Value = true;
        ui.Frames();
        var popup = Assert.Single(ui.Window.Popups);
        Assert.True(popup.IsOnOwnWindow);
        var view = ShownPopupView(ui);
        var link = ui.Driver.PointOn(ui.Driver.Find("Read the guide", AccessibilityRole.Link));
        Assert.True(link.Y > ui.Window.Metrics.Size.Height);
        ui.Move(link.X, link.Y);
        ui.Frames();
        Assert.Equal(PointerCursor.PointingHand, view.Cursor);
        Assert.Equal(PointerCursor.Arrow, ui.View.Cursor);
        // Back over the window, the window's view shapes it again.
        var help = anchor!.BoundsInWindow.Center;
        ui.Move(help.X, help.Y);
        ui.Frames();
        Assert.Equal(PointerCursor.Arrow, ui.View.Cursor);
        Assert.True(anchor.IsPointerOver);
    }

    [Fact]
    public void An_item_of_a_list_on_its_own_window_over_a_notice_is_hit_and_read_before_the_notice()
    {
        var choice = new Signal<string>("Banana");
        ComboBox? combo = null;
        using var ui = new UIHarness(Window("Over", size: new Size(260, 160), content: () =>
            StackPanel(padding: 12, verticalAlignment: Alignment.Start, content: () =>
                combo = ComboBox(choice, s_fruit, horizontalAlignment: Alignment.Start, accessibilityLabel: "Fruit"))), WithPopupWindows());
        ui.Frames();
        ui.Window.ShowToast(new Toast("Saved to the library") { Duration = TimeSpan.FromMinutes(1) });
        ui.Frames();
        ClickOn(ui, combo!);
        Assert.True(ui.Window.Popups[^1].IsOnOwnWindow);
        var toast = ui.Window.Popups.Single(popup => popup.Anchor is null).Content.BoundsInWindow;
        var list = Assert.IsType<Menu>(ui.Window.Popups[^1].Content);
        var cherry = list.OfType<MenuItem>().Single(item => item.Text == "Cherry");
        Assert.True(toast.Contains(cherry.BoundsInWindow.Center));
        ui.Driver.Click(ui.Driver.Find("Cherry", AccessibilityRole.MenuItem));
        ui.Frames();
        Assert.Equal("Cherry", choice.Value);
    }

    [Fact]
    public void The_window_moved_on_at_a_time_it_asked_for_draws_its_caret_blinking_with_a_popup_open()
    {
        var box = new TextBox("text") { AccessibilityLabel = "Notes" };
        using var ui = new UIHarness(new Box(box) { Padding = new Thickness(10) }, new Size(240, 90), WithPopupWindows());
        ui.Frames();
        box.Focus();
        ui.Frames();
        var note = ui.Window.ShowPopup(new Label("A note") { Padding = new Thickness(6) }, box, takesFocus: false, lightDismiss: false);
        ui.Frames();
        Assert.True(note.IsOnOwnWindow);
        for (var i = 0; i < 3; i++)
        {
            var frames = ui.View.FrameCount;
            ui.Platform.AdvanceTime(InputSettings.Default.CaretBlink!.Value.Shown + TimeSpan.FromMilliseconds(5));
            ui.Frames();
            Assert.True(ui.View.FrameCount > frames);
            // The caret went on or off: drawn where it is, the window moved on for the frame it asked for.
            Assert.True(ui.View.LastDamage is { IsEmpty: false });
        }
    }

    [Fact]
    public void A_frame_asked_for_while_one_is_laid_out_is_laid_out_and_the_window_settles()
    {
        var (ui, _, combo) = ComboNearFoot();
        using var _ = ui;
        ClickOn(ui, combo);
        var asks = 1;
        ui.Window.LayoutUpdated += () =>
        {
            if (asks-- > 0) ui.Window.RequestFrame();
        };
        ui.Window.RequestFrame();
        ui.Frames();
        Assert.False(ui.Window.IsFrameRequested);
        Assert.True(ui.Window.IsSettled);
    }

    [Fact]
    public void Covered_the_popup_window_still_follows_the_window_for_automation_which_sees_it_where_it_is()
    {
        var (ui, _, combo) = ComboNearFoot();
        using var _ = ui;
        ClickOn(ui, combo);
        var view = ShownPopupView(ui);
        var area = ui.Window.Popups[0].Surface!.Area;
        ui.View.SetVisible(false);
        view.SetVisible(false);
        var frames = view.FrameCount;
        ui.Press(Key.ArrowDown);
        ui.Frames();
        Assert.Equal(frames, view.FrameCount);
        Assert.True(ui.Window.IsFrameRequested);
        // Automation draws what is asked of each view, covered too, and sees the popup where it is.
        ui.Window.DrawAskedFrames();
        Assert.True(view.FrameCount > frames);
        Assert.False(ui.Window.IsFrameRequested);
        Assert.Equal(ui.Window.ShownArea, ui.Window.ShownArea.Union(area));
        Assert.Same(ui.Window.Popups[0].Surface, ui.Window.SurfaceAt(area.Center));
    }

    [Fact]
    public void Keys_go_to_the_window_and_move_through_the_list_on_its_own_window()
    {
        var (ui, choice, combo) = ComboNearFoot();
        using var _ = ui;
        combo.Focus();
        ui.Frames();
        ui.Press(Key.ArrowDown);
        ui.Frames();
        var popup = Assert.Single(ui.Window.Popups);
        Assert.True(popup.IsOnOwnWindow);
        ui.Press(Key.ArrowDown);
        ui.Press(Key.ArrowDown);
        ui.Frames();
        Assert.Equal("Dragon fruit", Assert.IsType<MenuItem>(ui.Window.FocusedElement).Text);
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.Equal("Dragon fruit", choice.Value);
        Assert.Empty(ui.Window.Popups);
        Assert.DoesNotContain(PopupViews(ui), view => view.IsVisible || view.IsFocused);
    }

    [Fact]
    public void A_press_in_the_window_outside_the_list_closes_it_and_does_nothing_else()
    {
        var (ui, choice, combo) = ComboNearFoot();
        using var _ = ui;
        ClickOn(ui, combo);
        Assert.Single(ui.Window.Popups);
        ui.Click(4, 4);
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.Equal("Banana", choice.Value);
        Assert.DoesNotContain(PopupViews(ui), view => view.IsVisible);
        // A popup opened again takes the window kept.
        var kept = Assert.Single(PopupViews(ui));
        ClickOn(ui, combo);
        Assert.Same(kept, ShownPopupView(ui));
        Assert.Single(PopupViews(ui));
    }

    [Fact]
    public void A_list_near_the_foot_of_the_screen_opens_above_its_combo_box_inside_the_screen()
    {
        // The window's foot at the screen's foot: no room below on the screen.
        var (ui, _, combo) = ComboNearFoot(placement: new WindowPlacement(new Rect(300, 900 - 110, 260, 110), false, false, false));
        using var _ = ui;
        ClickOn(ui, combo);
        var list = Assert.Single(ui.Window.Popups).Content;
        Assert.True(list.BoundsInWindow.Bottom <= combo.BoundsInWindow.Y);
        var desktop = ShownPopupView(ui).DesktopBounds!.Value;
        Assert.True(desktop.Bottom <= 900);
    }

    [Fact]
    public async Task A_capture_of_the_window_shows_its_popups_on_their_windows_where_they_are()
    {
        var (ui, _, combo) = ComboNearFoot();
        using var _ = ui;
        ClickOn(ui, combo);
        var list = Assert.Single(ui.Window.Popups).Content.BoundsInWindow;
        var view = ShownPopupView(ui);
        var area = ui.Window.Popups[0].Surface!.Area;
        // Headless views capture at once: nothing to wait for on another thread.
        var (frame, origin) = await ui.Window.CaptureShownAsync();
        // As far as the list reaches, past the window's foot.
        Assert.Equal(ui.Window.ShownArea.TopLeft, origin);
        Assert.Equal(ui.Window.ShownArea, ui.Window.ShownArea.Union(area));
        Assert.True(frame.PixelHeight >= (int)MathF.Ceiling(area.Bottom - origin.Y));
        Assert.True(frame.PixelHeight > ui.View.PixelHeight);
        // The list as its window drew it, where it is; the window's pixels where nothing is over them.
        var inList = list.Center;
        var image = (((int)(inList.Y - origin.Y) * frame.PixelWidth) + (int)(inList.X - origin.X)) * 4;
        var expected = PixelAt(view, inList - area.TopLeft, 1);
        Assert.Equal([expected.B, expected.G, expected.R, expected.A], frame.Pixels.AsSpan(image, 4).ToArray());
        var corner = (((int)(2 - origin.Y) * frame.PixelWidth) + (int)(2 - origin.X)) * 4;
        Assert.Equal(ui.View.Pixels.Slice(((2 * ui.View.PixelWidth) + 2) * 4, 4).ToArray(), frame.Pixels.AsSpan(corner, 4).ToArray());
    }

    [Fact]
    public void A_menu_wider_than_its_window_shows_whole()
    {
        MenuButton? button = null;
        using var ui = new UIHarness(Window("Narrow", size: new Size(120, 90), content: () =>
            StackPanel(padding: 8, content: () =>
            {
                button = MenuButton(text: "File", horizontalAlignment: Alignment.Start, menu: () =>
                {
                    MenuItem("Export everything as a comma-separated file");
                    MenuItem("Close");
                });
            })), WithPopupWindows(scale: 2));
        ui.Frames();
        ClickOn(ui, button!);
        var popup = Assert.Single(ui.Window.Popups);
        Assert.True(popup.IsOnOwnWindow);
        var menu = popup.Content;
        Assert.True(menu.BoundsInWindow.Width > 120);
        Assert.Equal(menu.DesiredSize.Width, menu.BoundsInWindow.Width, 0.01f);
        Assert.True(menu.BoundsInWindow.Right > ui.Window.Metrics.Size.Width);
        // Its window is at the window's scale, over all of it.
        var view = ShownPopupView(ui);
        Assert.Equal(2, view.Metrics.Scale);
        Assert.True(view.Metrics.Size.Width >= menu.BoundsInWindow.Width);
        ui.Driver.Click(ui.Driver.Find("Close", AccessibilityRole.MenuItem));
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
    }

    [Fact]
    public void A_submenu_opens_on_a_window_of_its_own_above_its_menu()
    {
        var log = new List<string>();
        MenuButton? button = null;
        using var ui = new UIHarness(Window("Menus", size: new Size(200, 120), content: () =>
            StackPanel(padding: 8, content: () =>
            {
                button = MenuButton(text: "Edit", horizontalAlignment: Alignment.Start, menu: () =>
                {
                    MenuItem("Copy", onClick: () => log.Add("copy"));
                    MenuItem("Transform", submenu: () =>
                    {
                        MenuItem("Uppercase", onClick: () => log.Add("uppercase"));
                        MenuItem("Lowercase", onClick: () => log.Add("lowercase"));
                    });
                });
            })), WithPopupWindows());
        ui.Frames();
        ClickOn(ui, button!);
        ui.Driver.Click(ui.Driver.Find("Transform", AccessibilityRole.MenuItem));
        ui.Frames();
        Assert.Equal(2, ui.Window.Popups.Count);
        Assert.All(ui.Window.Popups, popup => Assert.True(popup.IsOnOwnWindow));
        Assert.Equal(2, PopupViews(ui).Count(view => view.IsVisible));
        ui.Driver.Click(ui.Driver.Find("Lowercase", AccessibilityRole.MenuItem));
        ui.Frames();
        Assert.Equal(["lowercase"], log);
        Assert.Empty(ui.Window.Popups);
        Assert.DoesNotContain(PopupViews(ui), view => view.IsVisible);
    }

    [Fact]
    public void A_tooltip_shows_on_a_window_the_pointer_passes_through()
    {
        using var ui = new UIHarness(Window("Tips", size: new Size(200, 60), content: () =>
            StackPanel(padding: 8, verticalAlignment: Alignment.End, content: () =>
                Button("Sidebar", toolTip: "Show or hide the sidebar, which lists everything in the library"))), WithPopupWindows());
        ui.Frames();
        var center = ui.Driver.PointOn(ui.Driver.Find("Sidebar", AccessibilityRole.Button));
        ui.Move(center.X, center.Y);
        ui.Frames();
        ui.Platform.AdvanceTime(InputSettings.Default.ToolTipDelay);
        ui.Frames();
        var popup = Assert.IsType<Popup>(ui.Window.ToolTipPopup);
        Assert.True(popup.IsOnOwnWindow);
        // Below the pointer, past the window's foot and edge.
        var bubble = popup.Content.BoundsInWindow;
        Assert.True(bubble.Bottom > ui.Window.Metrics.Size.Height);
        var view = ShownPopupView(ui);
        Assert.True(view.IgnoresPointer);
        Assert.Null(ui.Window.SurfaceAt(bubble.Center));
        // A press goes to what is under it in the window: the tooltip is put away.
        ui.Move(center.X, center.Y + 2);
        ui.Down(center.X, center.Y + 2);
        ui.Up(center.X, center.Y + 2);
        ui.Frames();
        Assert.Null(ui.Window.ToolTipPopup);
        Assert.False(view.IsVisible);
    }

    [Fact]
    public void Notices_dialogs_and_popups_over_their_anchors_stay_in_the_window()
    {
        var open = new Signal<bool>(false);
        using var ui = new UIHarness(Window("Stays", size: new Size(420, 260), content: () =>
            StackPanel(padding: 8, content: () =>
            {
                Button("Ask", onClick: () => open.Value = true);
                Dialog(open, "Delete the list?", message: "It can't be undone.", confirm: "Delete", destructive: true);
            })), WithPopupWindows());
        ui.Frames();
        ui.Window.ShowToast(new Toast("Saved"));
        ui.Frames();
        ui.Driver.Click(ui.Driver.Find("Ask", AccessibilityRole.Button));
        ui.Frames();
        Assert.Equal(2, ui.Window.Popups.Count);
        Assert.All(ui.Window.Popups, popup => Assert.False(popup.IsOnOwnWindow));
        Assert.Empty(PopupViews(ui));
    }

    [Fact]
    public void Where_the_platform_has_no_popup_windows_popups_stay_in_the_window()
    {
        var (ui, _, combo) = ComboNearFoot(options: new HeadlessOptions());
        using var _ = ui;
        ClickOn(ui, combo);
        var popup = Assert.Single(ui.Window.Popups);
        Assert.False(popup.IsOnOwnWindow);
        Assert.True(popup.Content.BoundsInWindow.Bottom <= ui.Window.Metrics.Size.Height);
        Assert.Empty(PopupViews(ui));
    }

    [Fact]
    public void Hiding_the_window_closes_its_list_and_hides_its_window_and_closing_it_closes_them()
    {
        var (ui, _, combo) = ComboNearFoot();
        using var _ = ui;
        ClickOn(ui, combo);
        var view = ShownPopupView(ui);
        Assert.True(ui.View.TrySetHidden(true));
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.False(view.IsVisible);
        Assert.True(ui.View.TrySetHidden(false));
        ui.Frames();
        Assert.False(view.IsVisible);

        ClickOn(ui, combo);
        Assert.Single(ui.Window.Popups);
        ui.Window.Close();
        ui.Platform.RenderFrames();
        Assert.False(ui.Window.IsOpen);
        Assert.Empty(PopupViews(ui));
    }

    [Fact]
    public void The_window_is_moved_on_once_a_refresh_whichever_view_draws_first()
    {
        var spinning = new Signal<bool>(false);
        Button? anchor = null;
        using var ui = new UIHarness(Window("Spin", size: new Size(240, 120), content: () =>
            StackPanel(padding: 8, content: () =>
            {
                anchor = Button("Status");
                Popover(spinning, anchor, () => ProgressRing(indeterminate: true, diameter: 24), takesFocus: false);
            })), WithPopupWindows(), checkFrames: false);
        ui.Frames();
        var runs = 0;
        ui.Window.Rendering += _ => runs++;
        spinning.Value = true;
        // The ring turns for good: a few frames show it, rather than frames until none is asked for.
        for (var i = 0; i < 3; i++) ui.Platform.RenderFrames();
        Assert.True(Assert.Single(ui.Window.Popups).IsOnOwnWindow);
        var view = ShownPopupView(ui);
        var popupFrames = view.FrameCount;
        var windowFrames = ui.View.FrameCount;
        runs = 0;
        for (var i = 0; i < 10; i++)
        {
            ui.Platform.AdvanceTime(ui.Platform.Options.RefreshInterval);
            ui.Platform.RenderFrames();
        }
        // The ring turns on the popup's window every refresh, the window moved on once for each.
        Assert.Equal(10, runs);
        Assert.Equal(popupFrames + 10, view.FrameCount);
        Assert.Equal(windowFrames + 10, ui.View.FrameCount);
    }

    [Fact]
    public void Hovering_items_on_the_popup_window_allocates_nothing()
    {
        var (ui, _, combo) = ComboNearFoot(checkFrames: false);
        using var _ = ui;
        ClickOn(ui, combo);
        var rows = Rows(ui);
        var first = rows[0].BoundsInWindow.Center;
        var last = rows[3].BoundsInWindow.Center;
        void Hover()
        {
            ui.Driver.MoveTo(first);
            ui.Platform.RenderFrames();
            ui.Driver.MoveTo(last);
            ui.Platform.RenderFrames();
        }
        for (var i = 0; i < 40; i++) Hover();
        Assert.True(rows[3].IsPointerOver);
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Hover));
    }
}
