using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// Popups on windows of their own where the system places them itself (Wayland's compositors): the window asks for each
/// beside its anchor, on the view the anchor is on, and lays it out where the system answers it put it, flipped, slid or
/// made smaller; until then nothing of it shows or is hit. The headless platform places them so when asked, as here,
/// from posted work, inside the work area of the screen the anchor is on.
/// </summary>
public class SystemPlacedPopupWindowTests
{
    private static readonly string[] s_fruit = ["Apple", "Banana", "Cherry", "Dragon fruit"];

    private static HeadlessOptions Placing(IReadOnlyList<Screen>? screens = null) =>
        new() { SupportsPopupWindows = true, PlacesPopupWindows = true, Screens = screens };

    /// <summary>A short window with a combo box near its foot, a button above it.</summary>
    private static (UIHarness Ui, Signal<string> Choice, ComboBox Combo) ComboNearFoot(Rect? at = null, IReadOnlyList<Screen>? screens = null,
        string[]? items = null)
    {
        items ??= s_fruit;
        var choice = new Signal<string>(items[1]);
        ComboBox? combo = null;
        var window = Window("Fruit", size: new Size(260, 110), content: () =>
            StackPanel(horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.End, spacing: 8, margin: 12, content: () =>
            {
                Button("Before");
                combo = ComboBox(choice, items, accessibilityLabel: "Fruit");
            }));
        if (at is { } bounds) window.InitialPlacement = new WindowPlacement(bounds, false, false, false);
        var ui = new UIHarness(window, Placing(screens));
        ui.Frames();
        return (ui, choice, combo!);
    }

    /// <summary>A window with a menu button whose menu has a submenu, the window's right edge where it is put.</summary>
    private static (UIHarness Ui, MenuButton Button, List<string> Log) MenuWithSubmenu(Rect? at = null)
    {
        var log = new List<string>();
        MenuButton? button = null;
        var window = Window("Menus", size: new Size(200, 120), content: () =>
            StackPanel(padding: 8, content: () =>
            {
                button = MenuButton(text: "Edit", horizontalAlignment: Alignment.End, menu: () =>
                {
                    MenuItem("Copy", onClick: () => log.Add("copy"));
                    MenuItem("Transform", submenu: () =>
                    {
                        MenuItem("Uppercase", onClick: () => log.Add("uppercase"));
                        MenuItem("Lowercase", onClick: () => log.Add("lowercase"));
                    });
                });
            }));
        if (at is { } bounds) window.InitialPlacement = new WindowPlacement(bounds, false, false, false);
        var ui = new UIHarness(window, Placing());
        ui.Frames();
        return (ui, button!, log);
    }

    private static void ClickOn(UIHarness ui, Element element)
    {
        var center = element.BoundsInWindow.Center;
        ui.Click(center.X, center.Y);
        ui.Frames();
    }

    private static List<HeadlessView> PopupViews(UIHarness ui) => [.. ui.Platform.Views.Where(view => view.Kind == WindowKind.Popup && !view.IsClosed)];

    private static HeadlessView ShownPopupView(UIHarness ui) => Assert.Single(PopupViews(ui), view => view.IsVisible);

    private static HeadlessView ViewOf(Popup popup) => Assert.IsType<HeadlessView>(popup.Surface!.View);

    [Fact]
    public void A_combo_list_is_asked_for_below_its_combo_box_and_shows_where_the_system_put_it_past_the_window()
    {
        var (ui, _, combo) = ComboNearFoot();
        using var _ = ui;
        ClickOn(ui, combo);
        var popup = Assert.Single(ui.Window.Popups);
        Assert.True(popup.IsOnOwnWindow);
        var view = ShownPopupView(ui);
        Assert.Same(ui.View, view.Owner);

        // Asked for beside the combo box on the window's view, in whole units, with what the system may do.
        var asked = Assert.IsType<PopupPosition>(view.PopupRequest);
        Assert.Same(ui.View, asked.Parent);
        Assert.Equal(PopupSide.Below, asked.Side);
        Assert.Equal(PopupAlign.Start, asked.Align);
        Assert.Equal(Menu.Gap, asked.Gap);
        var anchor = combo.BoundsInWindow;
        Assert.True(asked.Anchor.Contains(anchor));
        Assert.True(asked.Anchor.Width - anchor.Width < 2 && asked.Anchor.Height - anchor.Height < 2);
        Assert.Equal(PopupAdjustments.FlipY | PopupAdjustments.SlideX | PopupAdjustments.ResizeX | PopupAdjustments.ResizeY, asked.Adjustments);
        Assert.Equal(MathF.Ceiling(asked.Size.Height), asked.Size.Height);
        // Its shadow reaches past it: the view is that much larger than the part placed.
        Assert.True(asked.Outset.Bottom > 0);

        // Laid out where the system put it, past the window's foot; the view over it, with the outset.
        var list = popup.Content.BoundsInWindow;
        var placed = view.PopupBounds!.Value;
        Assert.Same(ui.View, view.PopupParent);
        Assert.Equal(placed, list);
        Assert.True(list.Y >= anchor.Bottom);
        Assert.True(list.Bottom > ui.Window.Metrics.Size.Height);
        Assert.Equal(placed.Inflate(asked.Outset), popup.Surface!.Area);
        Assert.Equal(new Size(placed.Width + asked.Outset.Horizontal, placed.Height + asked.Outset.Vertical), view.Metrics.Size);
        Assert.True(view.FrameCount > 0);
        Assert.Equal(1, view.PopupRequests);
        Assert.False(view.IsFocused);
        Assert.True(ui.View.IsFocused);
        Assert.Empty(ui.Window.AuditLayout());
    }

    [Fact]
    public void Clicking_an_item_on_the_placed_window_chooses_it()
    {
        var (ui, choice, combo) = ComboNearFoot();
        using var _ = ui;
        ClickOn(ui, combo);
        var view = ShownPopupView(ui);
        ui.Driver.Click(ui.Driver.Find("Dragon fruit", AccessibilityRole.MenuItem));
        ui.Frames();
        Assert.Equal("Dragon fruit", choice.Value);
        Assert.Empty(ui.Window.Popups);
        Assert.Same(combo, ui.Window.FocusedElement);
        // Hidden and off the screen, kept for the next popup, which asks for its place anew.
        Assert.False(view.IsVisible);
        Assert.Null(view.PopupBounds);
        ClickOn(ui, combo);
        Assert.Same(view, ShownPopupView(ui));
        Assert.Equal(2, view.PopupRequests);
    }

    [Fact]
    public void Until_the_system_answers_nothing_of_the_popup_shows_or_is_hit()
    {
        var (ui, choice, combo) = ComboNearFoot();
        using var _ = ui;
        combo.Focus();
        ui.Frames();
        ui.Press(Key.ArrowDown);
        // One frame of the window lays the list out and asks for its place; the answer is posted, not yet run.
        ui.Window.DrawAskedFrames();
        var popup = Assert.Single(ui.Window.Popups);
        var view = Assert.Single(PopupViews(ui));
        Assert.NotNull(view.PopupRequest);
        Assert.Null(view.PopupBounds);
        Assert.False(view.IsVisible);
        Assert.Equal(0, view.FrameCount);
        Assert.False(popup.Surface!.IsPlaced);
        // Where it was asked to go, over the window, a press reaches the window's content (and closes the list).
        var asked = view.PopupRequest!.Unadjusted;
        Assert.Null(ui.Window.SurfaceAt(asked.Center));
        Assert.Equal(ui.Window.Metrics.Size, ui.Window.ShownArea.Size);

        // The answer: the view takes its size, then is placed, then draws its first frame there.
        ui.Frames();
        Assert.True(view.IsVisible);
        Assert.True(view.FrameCount > 0);
        Assert.Equal((int)MathF.Ceiling(view.Metrics.Size.Height * view.Metrics.Scale), view.PixelHeight);
        Assert.Equal(view.PopupBounds, popup.Content.BoundsInWindow);
        Assert.Equal("Banana", choice.Value);
    }

    [Fact]
    public void Near_the_foot_of_the_screen_the_system_flips_the_list_above_its_combo_box()
    {
        // The window's foot at the screen's foot: no room below.
        var (ui, _, combo) = ComboNearFoot(at: new Rect(300, 900 - 110, 260, 110));
        using var _ = ui;
        ClickOn(ui, combo);
        var view = ShownPopupView(ui);
        // Asked for below; put above by the system, and laid out there.
        Assert.Equal(PopupSide.Below, view.PopupRequest!.Side);
        var list = Assert.Single(ui.Window.Popups).Content.BoundsInWindow;
        Assert.Equal(view.PopupBounds, list);
        Assert.True(list.Bottom <= combo.BoundsInWindow.Y);
        Assert.Equal(view.PopupRequest.Size.Height, list.Height);
        var desktop = ui.View.DesktopBounds!.Value;
        Assert.True(desktop.Y + list.Bottom <= 900);
    }

    [Fact]
    public void Near_the_right_edge_of_the_screen_the_system_slides_a_wide_menu_back_onto_it()
    {
        MenuButton? button = null;
        var window = Window("Narrow", size: new Size(140, 90), content: () =>
            StackPanel(padding: 8, content: () =>
            {
                button = MenuButton(text: "File", horizontalAlignment: Alignment.Start, menu: () =>
                {
                    MenuItem("Export everything as a comma-separated file");
                    MenuItem("Close");
                });
            }));
        window.InitialPlacement = new WindowPlacement(new Rect(1440 - 140, 300, 140, 90), false, false, false);
        using var ui = new UIHarness(window, Placing());
        ui.Frames();
        ClickOn(ui, button!);
        var view = ShownPopupView(ui);
        var menu = Assert.Single(ui.Window.Popups).Content.BoundsInWindow;
        var desktop = ui.View.DesktopBounds!.Value;
        // Slid left onto the screen, whole, still below the button.
        Assert.True(view.PopupRequest!.Unadjusted.Right + desktop.X > 1440);
        Assert.True(desktop.X + menu.Right <= 1440 + 0.01f);
        Assert.Equal(view.PopupRequest.Size.Width, menu.Width);
        Assert.True(menu.Y >= button!.BoundsInWindow.Bottom);
        Assert.True(menu.X < button.BoundsInWindow.X);
        ui.Driver.Click(ui.Driver.Find("Close", AccessibilityRole.MenuItem));
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
    }

    [Fact]
    public void A_long_list_the_system_makes_shorter_scrolls_inside_what_it_was_given()
    {
        // A short screen: the list fits neither below nor above, and is cut at the screen's foot.
        Screen[] screens = [new("short", "Short Display", new Rect(0, 0, 600, 300), new Rect(0, 0, 600, 300), 1, 60, true)];
        var items = Enumerable.Range(1, 30).Select(i => $"Item {i}").ToArray();
        var (ui, choice, combo) = ComboNearFoot(at: new Rect(100, 120, 260, 110), screens: screens, items: items);
        using var _ = ui;
        ClickOn(ui, combo);
        var view = ShownPopupView(ui);
        var popup = Assert.Single(ui.Window.Popups);
        var list = popup.Content.BoundsInWindow;
        var desktop = ui.View.DesktopBounds!.Value;
        Assert.True(list.Height < view.PopupRequest!.Size.Height);
        Assert.True(list.Y >= combo.BoundsInWindow.Bottom);
        Assert.Equal(300, desktop.Y + list.Bottom, 0.01f);
        Assert.Empty(ui.Window.AuditLayout());
        // The keyboard reaches the last item, scrolled into what the list was given.
        ui.Press(Key.End);
        ui.Frames();
        var last = Assert.IsType<MenuItem>(ui.Window.FocusedElement);
        Assert.Equal("Item 30", last.Text);
        Assert.True(list.Contains(last.BoundsInWindow.Center));
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.Equal("Item 30", choice.Value);
    }

    [Fact]
    public void A_submenu_is_asked_for_beside_its_item_on_its_menu_s_window()
    {
        var (ui, button, log) = MenuWithSubmenu();
        using var _ = ui;
        ClickOn(ui, button);
        ui.Driver.Click(ui.Driver.Find("Transform", AccessibilityRole.MenuItem));
        ui.Frames();
        Assert.Equal(2, ui.Window.Popups.Count);
        var menuView = ViewOf(ui.Window.Popups[0]);
        var subView = ViewOf(ui.Window.Popups[1]);
        Assert.True(menuView.IsVisible && subView.IsVisible);
        // Beside the item, on the menu's view, in its coordinates.
        var asked = subView.PopupRequest!;
        Assert.Same(menuView, asked.Parent);
        Assert.Same(menuView, subView.PopupParent);
        Assert.Equal(PopupSide.Right, asked.Side);
        Assert.True(asked.Offset < 0);
        Assert.Equal(PopupAdjustments.FlipX | PopupAdjustments.SlideY | PopupAdjustments.ResizeX | PopupAdjustments.ResizeY, asked.Adjustments);
        var menuArea = ui.Window.Popups[0].Surface!.Area;
        var item = ui.Driver.Find("Transform", AccessibilityRole.MenuItem).Bounds;
        Assert.True(asked.Anchor.Contains(item.Offset(-menuArea.X, -menuArea.Y)));
        // Laid out where it was placed, relative to its menu's view.
        var submenu = ui.Window.Popups[1].Content.BoundsInWindow;
        Assert.Equal(subView.PopupBounds!.Value.Offset(menuArea.TopLeft), submenu);
        Assert.True(submenu.X >= item.Right);
        ui.Driver.Click(ui.Driver.Find("Lowercase", AccessibilityRole.MenuItem));
        ui.Frames();
        Assert.Equal(["lowercase"], log);
        Assert.Empty(ui.Window.Popups);
        Assert.DoesNotContain(PopupViews(ui), view => view.IsVisible);
    }

    [Fact]
    public void Near_the_right_edge_of_the_screen_the_system_flips_a_submenu_to_its_menu_s_left()
    {
        var (ui, button, log) = MenuWithSubmenu(at: new Rect(1440 - 200, 300, 200, 120));
        using var _ = ui;
        ClickOn(ui, button);
        ui.Driver.Click(ui.Driver.Find("Transform", AccessibilityRole.MenuItem));
        ui.Frames();
        var subView = ViewOf(ui.Window.Popups[1]);
        Assert.Equal(PopupSide.Right, subView.PopupRequest!.Side);
        var menu = ui.Window.Popups[0].Content.BoundsInWindow;
        var submenu = ui.Window.Popups[1].Content.BoundsInWindow;
        var item = ui.Driver.Find("Transform", AccessibilityRole.MenuItem).Bounds;
        Assert.True(submenu.Right <= item.X + 0.01f);
        Assert.True(submenu.X < menu.X);
        Assert.True(ui.View.DesktopBounds!.Value.X + menu.Right <= 1440 + 0.01f);
        ui.Driver.Click(ui.Driver.Find("Uppercase", AccessibilityRole.MenuItem));
        ui.Frames();
        Assert.Equal(["uppercase"], log);
    }

    [Fact]
    public void The_system_taking_a_popup_off_the_screen_closes_it_and_its_submenu()
    {
        var (ui, button, _) = MenuWithSubmenu();
        using var _ = ui;
        ClickOn(ui, button);
        ui.Driver.Click(ui.Driver.Find("Transform", AccessibilityRole.MenuItem));
        ui.Frames();
        var reasons = new List<PopupCloseReason>();
        foreach (var popup in ui.Window.Popups) popup.Closed += reasons.Add;
        var menuView = ViewOf(ui.Window.Popups[0]);
        menuView.Dismiss();
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.Equal([PopupCloseReason.Dismissed, PopupCloseReason.Dismissed], reasons);
        Assert.DoesNotContain(PopupViews(ui), view => view.IsVisible);
        Assert.True(ui.Window.IsOpen);
        Assert.Same(button, ui.Window.FocusedElement);
        // Opened again, it is asked for and placed anew on a kept view.
        ClickOn(ui, button);
        var shown = ShownPopupView(ui);
        Assert.NotNull(shown.PopupBounds);
    }

    [Fact]
    public void A_popup_whose_content_grows_is_asked_for_again_and_hovering_asks_nothing()
    {
        var open = new Signal<bool>(false);
        var width = new Signal<float>(120);
        Button? anchor = null;
        using var ui = new UIHarness(Window("Grows", size: new Size(220, 70), content: () =>
            StackPanel(padding: 8, verticalAlignment: Alignment.End, content: () =>
            {
                anchor = Button("Details");
                Popover(open, anchor, () => Box(width: width, height: 60), takesFocus: false);
            })), Placing());
        ui.Frames();
        open.Value = true;
        ui.Frames();
        var view = ShownPopupView(ui);
        Assert.Equal(1, view.PopupRequests);
        var first = view.PopupBounds!.Value;
        var center = first.Center;
        ui.Move(center.X, center.Y);
        ui.Frames();
        Assert.Equal(1, view.PopupRequests);
        width.Value = 260;
        ui.Frames();
        Assert.Equal(2, view.PopupRequests);
        var popup = Assert.Single(ui.Window.Popups);
        Assert.Equal(view.PopupBounds, popup.Content.BoundsInWindow);
        Assert.True(popup.Content.BoundsInWindow.Width > first.Width);
        Assert.Equal(view.PopupBounds!.Value.Inflate(view.PopupRequest!.Outset).Size, view.Metrics.Size);
    }

    [Fact]
    public void A_tooltip_is_placed_on_a_window_the_pointer_passes_through()
    {
        using var ui = new UIHarness(Window("Tips", size: new Size(200, 60), content: () =>
            StackPanel(padding: 8, verticalAlignment: Alignment.End, content: () =>
                Button("Sidebar", toolTip: "Show or hide the sidebar, which lists everything in the library"))), Placing());
        ui.Frames();
        var center = ui.Driver.PointOn(ui.Driver.Find("Sidebar", AccessibilityRole.Button));
        ui.Move(center.X, center.Y);
        ui.Frames();
        ui.Platform.AdvanceTime(InputSettings.Default.ToolTipDelay);
        ui.Frames();
        var popup = Assert.IsType<Popup>(ui.Window.ToolTipPopup);
        Assert.True(popup.IsOnOwnWindow);
        var view = ShownPopupView(ui);
        Assert.True(view.IgnoresPointer);
        var bubble = popup.Content.BoundsInWindow;
        Assert.Equal(view.PopupBounds, bubble);
        Assert.True(bubble.Bottom > ui.Window.Metrics.Size.Height);
        Assert.Null(ui.Window.SurfaceAt(bubble.Center));
    }

    [Fact]
    public async Task A_capture_of_the_window_shows_a_placed_popup_where_the_system_put_it()
    {
        var (ui, _, combo) = ComboNearFoot();
        using var _ = ui;
        ClickOn(ui, combo);
        var area = Assert.Single(ui.Window.Popups).Surface!.Area;
        var (frame, origin) = await ui.Window.CaptureShownAsync();
        Assert.Equal(ui.Window.ShownArea, ui.Window.ShownArea.Union(area));
        Assert.True(frame.PixelHeight >= (int)MathF.Ceiling(area.Bottom - origin.Y));
        Assert.True(frame.PixelHeight > ui.View.PixelHeight);
    }

    [Fact]
    public void Hiding_the_window_closes_its_placed_popups_and_closing_it_closes_their_windows()
    {
        var (ui, _, combo) = ComboNearFoot();
        using var _ = ui;
        ClickOn(ui, combo);
        var view = ShownPopupView(ui);
        Assert.True(ui.View.TrySetHidden(true));
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.False(view.IsVisible);
        Assert.Null(view.PopupBounds);
        Assert.True(ui.View.TrySetHidden(false));
        ui.Frames();
        Assert.False(view.IsVisible);

        ClickOn(ui, combo);
        Assert.Single(ui.Window.Popups);
        Assert.True(ShownPopupView(ui).IsVisible);
        ui.Window.Close();
        ui.Platform.RenderFrames();
        Assert.False(ui.Window.IsOpen);
        Assert.Empty(PopupViews(ui));
    }

    [Fact]
    public void Hovering_items_on_a_placed_window_asks_nothing_anew_and_allocates_nothing()
    {
        var choice = new Signal<string>("Banana");
        ComboBox? combo = null;
        var window = Window("Fruit", size: new Size(260, 110), content: () =>
            StackPanel(horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.End, margin: 12, content: () =>
                combo = ComboBox(choice, s_fruit, accessibilityLabel: "Fruit")));
        using var ui = new UIHarness(window, Placing(), checkFrames: false);
        ui.Frames();
        ClickOn(ui, combo!);
        var view = ShownPopupView(ui);
        var rows = ((Menu)ui.Window.Popups[0].Content).OfType<MenuItem>().ToList();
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
        Assert.Equal(1, view.PopupRequests);
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Hover));
    }
}
