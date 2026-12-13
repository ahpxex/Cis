using System.Runtime.CompilerServices;
using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI.Tests;

/// <summary>
/// Popups: roots of their own shown over the content beside an anchor, placed where there is room, hit and drawn
/// before the content, themed from their anchor, closed by what closes a menu, and modal while they take focus.
/// Every harness frame also checks their damage and that the accessibility tree's changes were told.
/// </summary>
public class PopupTests
{
    /// <summary>
    /// A window with an anchor, 60×20, <paramref name="top"/> from the top and <paramref name="left"/> from the left, and
    /// a button at (20, 70), under where a popup 50 high below the anchor goes, but not one 20 high.
    /// </summary>
    private static (UIHarness Ui, TestBox Anchor, Button Behind) Open(float top = 20, float left = 20, Size? size = null)
    {
        var anchor = new TestBox(60, 20, Colors.Black)
        {
            HorizontalAlignment = Alignment.Start,
            VerticalAlignment = Alignment.Start,
            Margin = new Thickness(left, top, 0, 0),
        };
        var behind = new Button("Behind")
        {
            AccessibilityLabel = "Behind",
            HorizontalAlignment = Alignment.Start,
            VerticalAlignment = Alignment.Start,
            Margin = new Thickness(20, 70, 0, 0),
        };
        var ui = new UIHarness(new Grid { behind, anchor }, size ?? new Size(300, 200));
        ui.Frames();
        return (ui, anchor, behind);
    }

    private static TestBox Menu(float width = 80, float height = 50) => new(width, height, Colors.White);

    [Fact]
    public void A_popup_goes_below_its_anchor_or_above_where_there_is_more_room_and_stays_inside_the_window()
    {
        var (ui, anchor, _) = Open(top: 20, left: 20);
        using var _ = ui;
        var below = Menu();
        var popup = ui.Window.ShowPopup(below, anchor, takesFocus: false);
        ui.Frames();
        Assert.Equal(new Rect(20, 40, 80, 50), below.BoundsInWindow);
        Assert.Same(popup, Assert.Single(ui.Window.Popups));
        popup.Close();
        ui.Frames();

        // Near the bottom it goes above, where there is room.
        var (low, lowAnchor, _) = Open(top: 150, left: 250);
        using var __ = low;
        var above = Menu();
        low.Window.ShowPopup(above, lowAnchor, takesFocus: false);
        low.Frames();
        // Above the anchor (150..170), moved left to stay inside the 300-wide window.
        Assert.Equal(new Rect(220, 100, 80, 50), above.BoundsInWindow);
    }

    [Fact]
    public void A_popup_over_its_anchor_covers_what_of_it_is_in_the_window_whatever_it_asks_for_and_follows_it()
    {
        var (ui, anchor, behind) = Open(top: 20, left: 20);
        using var _ = ui;
        var layer = Menu(10, 10);
        ui.Window.ShowPopup(layer, ui.Window.Content!, PopupPlacement.Over, takesFocus: false, lightDismiss: false, alignment: PopupAlignment.Center, gap: 8, offset: 5);
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 300, 200), layer.BoundsInWindow);
        // It covers the content: what is under it isn't hit.
        Assert.Null(ui.Window.HitTest(behind.BoundsInWindow.Center));
        ui.View.Resize(new Size(240, 160));
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 240, 160), layer.BoundsInWindow);

        // Over the window's content, all of the window, though the content takes less of it.
        ui.Window.Content!.HorizontalAlignment = Alignment.Start;
        ui.Window.Content.VerticalAlignment = Alignment.Start;
        ui.Frames();
        Assert.True(ui.Window.Content.Bounds.Width < 240);
        Assert.Equal(new Rect(0, 0, 240, 160), layer.BoundsInWindow);

        // Over an element partly out of the window, only the part in it.
        var over = Menu(10, 10);
        anchor.Margin = new Thickness(200, 120, 0, 0);
        ui.Window.ShowPopup(over, anchor, PopupPlacement.Over, takesFocus: false, lightDismiss: false);
        ui.Frames();
        Assert.Equal(new Rect(200, 120, 40, 20), over.BoundsInWindow);
    }

    [Fact]
    public void A_popup_asked_to_go_above_goes_below_when_there_is_no_room_above_and_gets_only_the_room_of_its_side()
    {
        var (ui, anchor, _) = Open(top: 10);
        using var _ = ui;
        var menu = Menu(80, 100);
        ui.Window.ShowPopup(menu, anchor, PopupPlacement.Above, takesFocus: false);
        ui.Frames();
        Assert.Equal(30, menu.BoundsInWindow.Y);

        // Taller than either side: on the roomier one, cut to its room.
        menu.ContentSize = new Size(80, 400);
        ui.Frames();
        Assert.Equal(new Rect(20, 30, 80, 170), menu.BoundsInWindow);
    }

    [Fact]
    public void A_popup_matching_its_anchor_is_at_least_as_wide_and_follows_the_anchor_as_it_moves()
    {
        var (ui, anchor, _) = Open();
        using var _ = ui;
        var list = Menu(30, 40);
        ui.Window.ShowPopup(list, anchor, takesFocus: false, matchAnchorWidth: true);
        ui.Frames();
        Assert.Equal(new Rect(20, 40, 60, 40), list.BoundsInWindow);

        anchor.Margin = new Thickness(50, 60, 0, 0);
        anchor.ContentSize = new Size(100, 20);
        ui.Frames();
        Assert.Equal(new Rect(50, 80, 100, 40), list.BoundsInWindow);
    }

    [Fact]
    public void A_popup_lines_up_with_its_anchor_at_the_start_center_or_end()
    {
        var (ui, anchor, _) = Open(top: 20, left: 100);
        using var _ = ui;
        var centered = Menu(80, 30);
        var popup = ui.Window.ShowPopup(centered, anchor, takesFocus: false, alignment: PopupAlignment.Center);
        ui.Frames();
        // The anchor spans 100..160: an 80-wide popup centered on it spans 90..170.
        Assert.Equal(new Rect(90, 40, 80, 30), centered.BoundsInWindow);
        popup.Close();
        var ended = Menu(80, 30);
        ui.Window.ShowPopup(ended, anchor, takesFocus: false, alignment: PopupAlignment.End);
        ui.Frames();
        Assert.Equal(new Rect(80, 40, 80, 30), ended.BoundsInWindow);
    }

    [Fact]
    public void A_popup_beside_its_anchor_goes_at_its_end_or_its_start_where_there_is_more_room_and_stays_inside()
    {
        var (ui, anchor, _) = Open(top: 20, left: 20);
        using var _ = ui;
        var submenu = Menu(80, 50);
        var popup = ui.Window.ShowPopup(submenu, anchor, PopupPlacement.End, takesFocus: false);
        ui.Frames();
        // After the anchor (20..80), tops in line.
        Assert.Equal(new Rect(80, 20, 80, 50), submenu.BoundsInWindow);
        popup.Close();

        // At the window's right, it goes before the anchor; low down, it moves up to stay inside.
        var (right, rightAnchor, _) = Open(top: 170, left: 230);
        using var __ = right;
        var other = Menu(80, 50);
        right.Window.ShowPopup(other, rightAnchor, PopupPlacement.End, takesFocus: false);
        right.Frames();
        Assert.Equal(new Rect(150, 150, 80, 50), other.BoundsInWindow);
    }

    [Fact]
    public void A_popup_goes_beside_the_part_of_its_anchor_given_and_follows_the_anchor()
    {
        var (ui, anchor, _) = Open(top: 20, left: 20);
        using var _ = ui;
        var menu = Menu(80, 50);
        // At a point in the anchor, as a menu opened where the pointer pressed.
        ui.Window.ShowPopup(menu, anchor, takesFocus: false, anchorRect: new Rect(30, 5, 0, 0));
        ui.Frames();
        Assert.Equal(new Rect(50, 25, 80, 50), menu.BoundsInWindow);
        anchor.Margin = new Thickness(40, 30, 0, 0);
        ui.Frames();
        Assert.Equal(new Rect(70, 35, 80, 50), menu.BoundsInWindow);
        Assert.Throws<ArgumentException>(() => ui.Window.ShowPopup(Menu(), anchor, anchorRect: new Rect(0, 0, -1, 0)));
        Assert.Throws<ArgumentException>(() => ui.Window.ShowPopup(Menu(), anchor, anchorRect: new Rect(float.NaN, 0, 0, 0)));
    }

    [Fact]
    public void A_popup_moves_along_its_anchors_side_by_its_offset_and_stays_inside()
    {
        var (ui, anchor, _) = Open(top: 20, left: 20);
        using var _ = ui;
        // Beside, risen by 6 (a submenu, its first item level with the item it hangs from).
        var submenu = Menu(80, 50);
        var popup = ui.Window.ShowPopup(submenu, anchor, PopupPlacement.End, takesFocus: false, offset: -6);
        ui.Frames();
        Assert.Equal(new Rect(80, 14, 80, 50), submenu.BoundsInWindow);
        popup.Close();
        // Below, moved right by 10; moved far left, kept inside the window.
        var below = Menu(80, 30);
        popup = ui.Window.ShowPopup(below, anchor, takesFocus: false, offset: 10);
        ui.Frames();
        Assert.Equal(new Rect(30, anchor.BoundsInWindow.Bottom, 80, 30), below.BoundsInWindow);
        popup.Close();
        var far = Menu(80, 30);
        ui.Window.ShowPopup(far, anchor, takesFocus: false, offset: -100);
        ui.Frames();
        Assert.Equal(0, far.BoundsInWindow.X);
        Assert.Throws<ArgumentException>(() => ui.Window.ShowPopup(Menu(), anchor, offset: float.NaN));
    }

    [Fact]
    public void A_popup_is_hit_before_the_content_and_covers_it()
    {
        var (ui, anchor, behind) = Open();
        using var _ = ui;
        var item = new Button("Item") { AccessibilityLabel = "Item", HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var menu = new Box(item) { Background = Colors.White, Width = 200, Height = 60 };
        var clicks = new List<string>();
        item.Click += () => clicks.Add("item");
        behind.Click += () => clicks.Add("behind");
        ui.Window.ShowPopup(menu, anchor, takesFocus: false, lightDismiss: false);
        ui.Frames();
        // The menu (20..220, 40..100) covers the middle of the button behind (at 20, 70).
        var middle = behind.BoundsInWindow.Center;
        Assert.True(menu.BoundsInWindow.Contains(middle));
        Assert.NotSame(behind, ui.Window.HitTest(middle));
        Assert.Same(menu, ui.Window.HitTest(new Point(215, 95)));
        ui.Click(item.BoundsInWindow.Center.X, item.BoundsInWindow.Center.Y);
        Assert.Equal(["item"], clicks);
    }

    [Fact]
    public void A_press_outside_closes_a_popup_dismissed_lightly_and_reaches_nothing_else()
    {
        var (ui, anchor, behind) = Open();
        using var _ = ui;
        var clicks = 0;
        behind.Click += () => clicks++;
        PopupCloseReason? reason = null;
        var menu = Menu(60, 20);
        var popup = ui.Window.ShowPopup(menu, anchor, takesFocus: false);
        popup.Closed += why => reason = why;
        ui.Frames();

        // Inside it, nothing closes.
        ui.Click(menu.BoundsInWindow.Center.X, menu.BoundsInWindow.Center.Y);
        Assert.True(popup.IsOpen);

        // The button behind is outside it: the press closes the popup, and the click goes no further.
        var button = behind.BoundsInWindow.Center;
        Assert.False(menu.BoundsInWindow.Contains(button));
        ui.Down(button.X, button.Y);
        Assert.False(popup.IsOpen);
        Assert.Equal(PopupCloseReason.PressedOutside, reason);
        Assert.Empty(ui.Window.Popups);
        Assert.Null(menu.Window);
        Assert.Null(menu.HostPopup);
        ui.Up(button.X, button.Y);
        ui.Frames();
        Assert.Equal(0, clicks);
        // The next press is the user's.
        ui.Click(button.X, button.Y);
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void A_press_outside_a_popup_not_dismissed_lightly_reaches_the_content_and_leaves_it_open()
    {
        var (ui, anchor, behind) = Open();
        using var _ = ui;
        var clicks = 0;
        behind.Click += () => clicks++;
        var popup = ui.Window.ShowPopup(Menu(60, 20), anchor, takesFocus: false, lightDismiss: false);
        ui.Frames();
        ui.Click(behind.BoundsInWindow.Center.X, behind.BoundsInWindow.Center.Y);
        Assert.Equal(1, clicks);
        Assert.True(popup.IsOpen);
        // Nor does Escape or turning to another window close it.
        ui.Press(Key.Escape);
        ui.View.SetFocus(false);
        ui.Frames();
        Assert.True(popup.IsOpen);
    }

    [Fact]
    public void Escape_turning_to_another_window_and_scrolling_outside_close_a_popup_dismissed_lightly()
    {
        var (ui, anchor, _) = Open();
        using var _ = ui;
        var reasons = new List<PopupCloseReason>();
        Popup Show() => Show2(ui.Window.ShowPopup(Menu(), anchor, takesFocus: false));
        Popup Show2(Popup popup)
        {
            popup.Closed += reasons.Add;
            ui.Frames();
            return popup;
        }

        Show();
        Assert.True(ui.Press(Key.Escape));
        Show();
        ui.View.SetFocus(false);
        ui.View.SetFocus(true);
        var popup = Show();
        // A scroll inside it is its own.
        ui.Driver.Scroll(new Point(30, 50), 0, 10);
        Assert.True(popup.IsOpen);
        ui.Driver.Scroll(new Point(250, 180), 0, 10);
        Assert.False(popup.IsOpen);
        ui.Frames();
        Assert.Equal([PopupCloseReason.Escape, PopupCloseReason.WindowDeactivated, PopupCloseReason.PressedOutside], reasons);

        // With two open, Escape closes the top one only.
        var first = Show();
        var second = Show2(ui.Window.ShowPopup(Menu(40, 20), anchor, takesFocus: false));
        ui.Press(Key.Escape);
        Assert.True(first.IsOpen);
        Assert.False(second.IsOpen);
        ui.Frames();
    }

    [Fact]
    public void A_press_in_a_popup_closes_only_the_popups_dismissed_lightly_over_it()
    {
        var (ui, anchor, _) = Open();
        using var _ = ui;
        var menu = Menu(200, 120);
        var outer = ui.Window.ShowPopup(menu, anchor, takesFocus: false);
        ui.Frames();
        var inner = new TestBox(40, 20, Colors.Gray);
        var submenu = ui.Window.ShowPopup(inner, anchor, takesFocus: false);
        ui.Frames();
        // In the outer menu, outside the submenu over it.
        ui.Click(180, 140);
        Assert.True(outer.IsOpen);
        Assert.False(submenu.IsOpen);
        ui.Frames();
    }

    [Fact]
    public void A_popup_closes_when_its_anchor_leaves_is_hidden_or_disabled_and_popups_anchored_in_it_close_with_it()
    {
        var (ui, anchor, _) = Open();
        using var _ = ui;
        var reasons = new List<string>();
        Popup Show(Element at, string name, Element? content = null)
        {
            var popup = ui.Window.ShowPopup(content ?? Menu(), at, takesFocus: false);
            popup.Closed += why => reasons.Add($"{name} {why}");
            ui.Frames();
            return popup;
        }

        Show(anchor, "hidden");
        anchor.IsVisible = false;
        anchor.IsVisible = true;
        Show(anchor, "disabled");
        anchor.IsEnabled = false;
        anchor.IsEnabled = true;
        ui.Frames();

        // A submenu anchored in a menu closes as the menu does, first.
        var item = new TestBox(30, 10, Colors.Gray);
        var menu = new Box(item) { Background = Colors.White };
        Show(anchor, "menu", menu);
        Show(item, "submenu");
        ((Grid)ui.Window.Content!).Remove(anchor);
        ui.Frames();
        Assert.Equal(["hidden AnchorGone", "disabled AnchorGone", "submenu AnchorGone", "menu AnchorGone"], reasons);
        Assert.Empty(ui.Window.Popups);
        // Its element is left to whoever made it.
        Assert.False(menu.IsDisposed);
        menu.Dispose();
    }

    [Fact]
    public void A_popup_the_tree_closes_is_closed_at_once_and_told_once_the_change_is_done()
    {
        var (ui, anchor, _) = Open();
        using var _ = ui;
        PopupCloseReason? reason = null;
        var popup = ui.Window.ShowPopup(Menu(), anchor, takesFocus: false);
        popup.Closed += why => reason = why;
        ui.Frames();
        ((Grid)ui.Window.Content!).Remove(anchor);
        // Out of the window already, but no app code ran while the anchor left.
        Assert.False(popup.IsOpen);
        Assert.Empty(ui.Window.Popups);
        Assert.Null(reason);
        ui.Platform.RunPending();
        Assert.Equal(PopupCloseReason.AnchorGone, reason);
        ui.Frames();
    }

    [Fact]
    public void Closing_the_window_under_a_popup_keeps_nothing_it_held_alive()
    {
        var (ui, anchor, _) = Open();
        using (ui)
        {
            var held = ShowHoveredAndClose(ui, anchor);
            Collect();
            Assert.False(held.TryGetTarget(out _), "The button hovered in the popup is still alive after the window closed and its element was disposed");
            GC.KeepAlive(ui.Window);
        }
    }

    /// <summary>Shows a popup holding a button the pointer hovers over, closes the window, disposes the popup's element; returns the button.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Element> ShowHoveredAndClose(UIHarness ui, Element anchor)
    {
        var button = new Button("Hovered") { AccessibilityLabel = "Hovered" };
        var entered = 0;
        button.PointerEnter += () => entered++;
        var menu = new Box(button) { Background = Colors.White };
        ui.Window.ShowPopup(menu, anchor, takesFocus: false).Closed += _ => menu.Dispose();
        ui.Frames();
        var center = button.BoundsInWindow.Center;
        ui.Move(center.X, center.Y);
        ui.Frames();
        Assert.Equal(1, entered);
        ui.Window.Close();
        Assert.True(menu.IsDisposed);
        return new WeakReference<Element>(button);
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    [Fact]
    public void A_popup_closes_when_its_element_is_disposed_and_when_the_window_closes()
    {
        var (ui, anchor, _) = Open();
        using var _ = ui;
        var reasons = new List<PopupCloseReason>();
        var menu = Menu();
        ui.Window.ShowPopup(menu, anchor, takesFocus: false).Closed += reasons.Add;
        ui.Frames();
        menu.Dispose();
        ui.Frames();
        var last = Menu();
        ui.Window.ShowPopup(last, anchor).Closed += reasons.Add;
        ui.Frames();
        ui.Window.Close();
        Assert.Equal([PopupCloseReason.ContentGone, PopupCloseReason.WindowClosed], reasons);
        Assert.False(last.IsDisposed);
        Assert.False(last.IsModal);
    }

    [Fact]
    public void A_popup_that_takes_focus_holds_it_and_gives_it_back_to_where_it_was()
    {
        var (ui, anchor, behind) = Open();
        using var _ = ui;
        Assert.True(behind.Focus());
        var first = new Button("First") { AccessibilityLabel = "First" };
        var second = new Button("Second") { AccessibilityLabel = "Second" };
        var menu = new StackPanel { first, second };
        menu.Background = Colors.White;
        var popup = ui.Window.ShowPopup(menu, anchor);
        ui.Frames();
        Assert.Same(menu, ui.Window.ActiveModal);
        Assert.Same(first, ui.Window.FocusedElement);
        ui.Press(Key.Tab);
        Assert.Same(second, ui.Window.FocusedElement);
        ui.Press(Key.Tab);
        Assert.Same(first, ui.Window.FocusedElement);
        Assert.False(behind.Focus());

        Assert.True(ui.Press(Key.Escape));
        ui.Frames();
        Assert.False(popup.IsOpen);
        Assert.Null(ui.Window.ActiveModal);
        Assert.Same(behind, ui.Window.FocusedElement);
    }

    /// <summary>
    /// Focus settles for a popup that takes it once the work under way is done; a popup closed before then (by the key
    /// after the one that opened it, which on a desktop always comes after) gives focus back all the same.
    /// </summary>
    [Fact]
    public void A_popup_closed_before_focus_settled_for_it_gives_focus_back_to_where_it_was()
    {
        var (ui, anchor, behind) = Open();
        using var _ = ui;
        Assert.True(behind.Focus());
        var inside = new Button("Inside") { AccessibilityLabel = "Inside" };
        var popup = ui.Window.ShowPopup(new Box(inside) { Background = Colors.White }, anchor);
        Assert.True(inside.Focus());
        Assert.True(ui.Press(Key.Escape));
        Assert.False(popup.IsOpen);
        ui.Frames();
        Assert.Null(ui.Window.ActiveModal);
        Assert.Same(behind, ui.Window.FocusedElement);
    }

    /// <summary>A popup that never got focus, shown and closed before focus settled for it, leaves focus where it is.</summary>
    [Fact]
    public void A_popup_closed_before_focus_settled_for_it_leaves_focus_where_it_is_if_it_never_had_it()
    {
        var (ui, anchor, behind) = Open();
        using var _ = ui;
        Assert.True(behind.Focus());
        ui.Frames();
        var popup = ui.Window.ShowPopup(new Box(new Button("Inside")) { Background = Colors.White }, anchor);
        popup.Close();
        ui.Frames();
        Assert.Same(behind, ui.Window.FocusedElement);
    }

    [Fact]
    public void A_popup_is_modal_while_open_without_writing_the_apps_own_setting_which_stands_whatever_it_is_set_to_meanwhile()
    {
        var (ui, anchor, behind) = Open();
        using var _ = ui;
        Assert.True(behind.Focus());
        var menu = new Box(new Button("Item") { AccessibilityLabel = "Item" }) { Background = Colors.White };
        var popup = ui.Window.ShowPopup(menu, anchor);
        ui.Frames();
        // The popup's modality is its own: the element's setting is untouched.
        Assert.False(menu.IsModal);
        Assert.Same(menu, ui.Window.ActiveModal);

        // Set off and on by the app while open, it stays modal: the popup holds it so.
        menu.IsModal = true;
        menu.IsModal = false;
        ui.Frames();
        Assert.Same(menu, ui.Window.ActiveModal);
        Assert.False(behind.Focus());

        // Set by the app while open, the setting outlives the popup rather than being put back to what it was.
        var other = new Box(new Button("Other") { AccessibilityLabel = "Other" }) { Background = Colors.White };
        var second = ui.Window.ShowPopup(other, anchor);
        ui.Frames();
        other.IsModal = true;
        // Both closed in one go: focus goes back past the first, where it was before either.
        second.Close();
        popup.Close();
        ui.Frames();
        Assert.True(other.IsModal);
        Assert.False(menu.IsModal);
        Assert.Null(ui.Window.ActiveModal);
        Assert.Same(behind, ui.Window.FocusedElement);
    }

    [Fact]
    public void A_popup_opened_from_a_modal_is_part_of_it_and_in_charge_until_it_closes()
    {
        var anchor = new Button("Open") { AccessibilityLabel = "Open", HorizontalAlignment = Alignment.Start };
        var dialog = new StackPanel { anchor, new Button("Done") { AccessibilityLabel = "Done" } };
        dialog.IsModal = true;
        dialog.Background = Colors.White;
        using var ui = new UIHarness(new Grid { new Button("Behind") { AccessibilityLabel = "Behind" }, dialog }, new Size(300, 200));
        ui.Frames();
        Assert.True(anchor.Focus());

        var item = new Button("Item") { AccessibilityLabel = "Item" };
        // One that doesn't take focus is part of the dialog: what is in it can take focus, and is read.
        var plain = ui.Window.ShowPopup(new Box(item) { Background = Colors.White }, anchor, takesFocus: false);
        ui.Frames();
        Assert.Same(dialog, ui.Window.ActiveModal);
        Assert.True(item.Focus());
        Assert.Contains(Children(ui.View.Accessibility!), node => node.Label == "Item");
        plain.Close();
        ui.Frames();

        // One that takes focus is in charge, over the dialog, and gives focus back into it.
        Assert.True(anchor.Focus());
        var choice = new Button("Choice") { AccessibilityLabel = "Choice" };
        var menu = new Box(choice) { Background = Colors.White };
        var popup = ui.Window.ShowPopup(menu, anchor);
        ui.Frames();
        Assert.Same(menu, ui.Window.ActiveModal);
        Assert.Same(choice, ui.Window.FocusedElement);
        // Read alone, as a dialog.
        var read = Assert.Single(Children(ui.View.Accessibility!));
        Assert.Equal(AccessibilityRole.Dialog, read.Role);
        Assert.Equal("Choice", Assert.Single(Children(read)).Label);
        popup.Close();
        ui.Frames();
        Assert.Same(dialog, ui.Window.ActiveModal);
        Assert.Same(anchor, ui.Window.FocusedElement);
    }

    [Fact]
    public void A_popup_is_read_after_the_content_and_ends_when_it_closes()
    {
        var (ui, anchor, _) = Open();
        using var _ = ui;
        var tree = ui.View.Accessibility!;
        Assert.Equal(["Behind"], Children(tree).Select(node => node.Label));
        var menu = new Box(new Label("Copied")) { Background = Colors.White };
        var popup = ui.Window.ShowPopup(menu, anchor, takesFocus: false);
        ui.Frames();
        var nodes = Children(tree);
        Assert.Equal(["Behind", "Copied"], nodes.Select(node => node.Label));
        Assert.Null(nodes[1].Parent);
        // Found where it is, over the content.
        Assert.Same(nodes[1], tree.NodeAt(menu.BoundsInWindow.Center));
        popup.Close();
        ui.Frames();
        Assert.Equal(["Behind"], Children(tree).Select(node => node.Label));
    }

    [Fact]
    public void A_popup_takes_its_theme_and_text_color_from_its_anchor_and_follows_them()
    {
        var label = new Label("Inside");
        var anchor = new Box(new Label("Anchor")) { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var themed = new Box(anchor) { Background = Colors.White };
        using var ui = new UIHarness(themed, new Size(300, 200));
        ui.Frames();
        var menu = new Box(label) { Background = Colors.Gray };
        ui.Window.ShowPopup(menu, anchor, takesFocus: false);
        ui.Frames();
        Assert.Same(Theme.Light, label.Theme);

        themed.Theme = Theme.Dark;
        ui.Frames();
        Assert.Same(Theme.Dark, label.Theme);
        Assert.Equal((Brush)Theme.Dark.Foreground, label.InheritedForeground);

        Brush red = Color.FromRgb(200, 0, 0);
        anchor.Foreground = red;
        ui.Frames();
        Assert.Equal(red, label.InheritedForeground);

        ui.Window.Theme = Theme.Light;
        themed.ClearTheme();
        ui.Frames();
        Assert.Same(Theme.Light, label.Theme);
    }

    [Fact]
    public void A_popup_is_audited_and_described_with_the_window()
    {
        var (ui, anchor, _) = Open();
        using var _ = ui;
        ui.Window.ShowPopup(new Box(new Label("Copied")) { Background = Colors.White }, anchor, takesFocus: false);
        ui.Frames();
        var description = ui.Window.DescribeLayout();
        Assert.Contains("Popup beside Grid > TestBox[1]:", description);
        Assert.Contains("Label \"Copied\"", description);
        Assert.Empty(ui.Window.AuditLayout());
    }

    [Fact]
    public void Showing_a_popup_checks_its_element_and_anchor()
    {
        var (ui, anchor, behind) = Open();
        using var _ = ui;
        Assert.Throws<InvalidOperationException>(() => ui.Window.ShowPopup(behind, anchor));
        Assert.Throws<InvalidOperationException>(() => ui.Window.ShowPopup(Menu(), new TestBox()));
        var closed = new Window();
        Assert.Throws<InvalidOperationException>(() => closed.ShowPopup(Menu(), anchor));
    }

    private static List<IAccessibilityNode> Children(IAccessibilityTree tree)
    {
        var children = new List<IAccessibilityNode>();
        tree.GetChildren(children);
        return children;
    }

    private static List<IAccessibilityNode> Children(IAccessibilityNode node)
    {
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        return children;
    }
}
