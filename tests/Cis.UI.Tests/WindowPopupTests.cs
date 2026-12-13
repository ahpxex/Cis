using Cis.Graphics;
using Cis.Platform;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// Popups on the window itself (shown with no anchor): placed inside the area the content is laid out in against the
/// edge their placement names, kept whatever becomes of the content, themed by the window, above the popups beside
/// elements, and read with the content.
/// </summary>
public class WindowPopupTests
{
    private static (UIHarness Ui, Button Behind) Open(Size? size = null)
    {
        var behind = new Button("Behind")
        {
            AccessibilityLabel = "Behind",
            HorizontalAlignment = Alignment.Start,
            VerticalAlignment = Alignment.Start,
            Margin = new Thickness(20, 20, 0, 0),
        };
        var ui = new UIHarness(new Grid { behind }, size ?? new Size(300, 200));
        ui.Frames();
        return (ui, behind);
    }

    [Fact]
    public void A_popup_on_the_window_goes_inside_it_against_the_edge_its_placement_names_and_follows_its_size()
    {
        var (ui, _) = Open();
        using var _ = ui;
        var foot = new TestBox(100, 30, Colors.White);
        var top = new TestBox(60, 20, Colors.White);
        var end = new TestBox(40, 50, Colors.White);
        var start = new TestBox(40, 50, Colors.White);
        ui.Window.ShowPopup(foot, null, PopupPlacement.Below, takesFocus: false, lightDismiss: false, alignment: PopupAlignment.Center, gap: 16);
        ui.Window.ShowPopup(top, null, PopupPlacement.Above, takesFocus: false, lightDismiss: false, gap: 8, offset: 10);
        ui.Window.ShowPopup(end, null, PopupPlacement.End, takesFocus: false, lightDismiss: false, alignment: PopupAlignment.End, gap: 4);
        ui.Window.ShowPopup(start, null, PopupPlacement.Start, takesFocus: false, lightDismiss: false, alignment: PopupAlignment.Center);
        ui.Frames();
        Assert.Equal(new Rect(100, 154, 100, 30), foot.BoundsInWindow);
        Assert.Equal(new Rect(10, 8, 60, 20), top.BoundsInWindow);
        Assert.Equal(new Rect(256, 150, 40, 50), end.BoundsInWindow);
        Assert.Equal(new Rect(0, 75, 40, 50), start.BoundsInWindow);

        // The window grows: each stays against its edge.
        ui.View.Resize(new Size(400, 300));
        ui.Frames();
        Assert.Equal(new Rect(150, 254, 100, 30), foot.BoundsInWindow);
        Assert.Equal(new Rect(356, 250, 40, 50), end.BoundsInWindow);
        Assert.Equal(new Rect(0, 125, 40, 50), start.BoundsInWindow);

        // Over the window, all of the area the content is laid out in, whatever it asks for.
        var over = new TestBox(10, 10, Colors.Black);
        ui.Window.ShowPopup(over, null, PopupPlacement.Over, takesFocus: false, lightDismiss: false);
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 400, 300), over.BoundsInWindow);

        // Wider than the window, it is as wide as the window, and moved along to stay inside it.
        ui.Window.Popups[^1].Close();
        var wide = new TestBox(500, 20, Colors.White);
        ui.Window.ShowPopup(wide, null, PopupPlacement.Below, takesFocus: false, lightDismiss: false, alignment: PopupAlignment.Center, offset: 30);
        ui.Frames();
        Assert.Equal(new Rect(0, 280, 400, 20), wide.BoundsInWindow);
    }

    [Fact]
    public void A_popup_on_the_window_stays_whatever_becomes_of_the_content_until_closed_or_the_window_closes()
    {
        var heading = "First";
        var window = Window("Notices", size: new Size(300, 200), content: () => StackPanel(content: () => Label(heading)));
        using var ui = new UIHarness(window);
        ui.Frames();
        var notice = new Box(new Label("Saved")) { Background = Colors.White };
        var popup = ui.Window.ShowPopup(notice, null, takesFocus: false, lightDismiss: false);
        var reasons = new List<PopupCloseReason>();
        popup.Closed += reasons.Add;
        ui.Frames();

        // A hot reload builds the content anew: the popup isn't beside anything in it, and stays.
        heading = "Second";
        Assert.True(ui.Window.Reload().Rebuilt);
        ui.Frames();
        Assert.True(popup.IsOpen);
        Assert.Same(ui.Window, notice.Window);

        // Other content altogether, or none.
        ui.Window.Content = new Label("Other");
        ui.Frames();
        ui.Window.Content = null;
        ui.Frames();
        Assert.True(popup.IsOpen);
        Assert.Equal(new Rect(0, 200 - notice.BoundsInWindow.Height, notice.BoundsInWindow.Width, notice.BoundsInWindow.Height), notice.BoundsInWindow);

        // Closing the window closes it.
        ui.Window.Close();
        Assert.False(popup.IsOpen);
        Assert.Equal([PopupCloseReason.WindowClosed], reasons);
    }

    [Fact]
    public void A_popup_on_the_window_takes_the_windows_theme_and_follows_it()
    {
        var (ui, _) = Open();
        using var _ = ui;
        var label = new Label("Saved");
        ui.Window.ShowPopup(new Box(label), null, takesFocus: false, lightDismiss: false);
        ui.Frames();
        Assert.Same(Theme.Light, label.Theme);
        Assert.Equal((Brush)Theme.Light.Foreground, label.InheritedForeground);

        ui.Window.Theme = Theme.Dark;
        ui.Frames();
        Assert.Same(Theme.Dark, label.Theme);
        Assert.Equal((Brush)Theme.Dark.Foreground, label.InheritedForeground);

        // A theme on the content isn't the window's: the popup isn't in it.
        ui.Window.Content!.Theme = Theme.Light;
        ui.Frames();
        Assert.Same(Theme.Dark, label.Theme);
    }

    [Fact]
    public void A_popup_on_the_window_comes_above_those_beside_elements_whenever_they_opened_but_for_those_shown_from_inside_it()
    {
        var (ui, behind) = Open();
        using var _ = ui;
        var inside = new TestBox(40, 20, Colors.Black) { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        var notice = new Box(inside) { Width = 300, Height = 200, Background = Colors.White };
        var onWindow = ui.Window.ShowPopup(notice, null, PopupPlacement.Over, takesFocus: false, lightDismiss: false);
        ui.Frames();

        // Opened after it, beside the content: under it.
        var menu = new TestBox(80, 50, Colors.Gray);
        var beside = ui.Window.ShowPopup(menu, behind, takesFocus: false, lightDismiss: false);
        // Opened from inside it: over it.
        var tip = new Box { Width = 30, Height = 10, Background = Colors.Gray };
        var fromInside = ui.Window.ShowPopup(tip, inside, takesFocus: false, lightDismiss: false);
        ui.Frames();
        Assert.Equal([beside, onWindow, fromInside], ui.Window.Popups);
        Assert.Same(notice, ui.Window.HitTest(menu.BoundsInWindow.Center));
        Assert.Same(tip, ui.Window.HitTest(tip.BoundsInWindow.Center));
    }

    [Fact]
    public void A_press_on_a_popup_on_the_window_closes_the_popups_dismissed_lightly_under_it_and_goes_no_further()
    {
        var (ui, behind) = Open();
        using var _ = ui;
        var clicks = 0;
        var button = new Button("Undo") { FocusOnPress = false };
        button.Click += () => clicks++;
        ui.Window.ShowPopup(button, null, PopupPlacement.Below, takesFocus: false, lightDismiss: false, alignment: PopupAlignment.Center, gap: 8);
        var menu = ui.Window.ShowPopup(new TestBox(80, 50, Colors.Gray), behind, takesFocus: false);
        ui.Frames();

        var at = button.BoundsInWindow.Center;
        ui.Click(at.X, at.Y);
        ui.Frames();
        Assert.False(menu.IsOpen);
        Assert.Equal(0, clicks);

        // With nothing to close, the press is the button's.
        ui.Click(at.X, at.Y);
        ui.Frames();
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void A_popup_on_the_window_is_read_with_the_content_and_not_while_a_modal_is_shown()
    {
        var (ui, behind) = Open();
        using var _ = ui;
        var tree = ui.View.Accessibility!;
        ui.Window.ShowPopup(new Box(new Label("Saved")) { Background = Colors.White }, null, takesFocus: false, lightDismiss: false);
        ui.Frames();
        var nodes = Children(tree);
        Assert.Equal(["Behind", "Saved"], nodes.Select(node => node.Label));
        Assert.Null(nodes[1].Parent);

        // A modal popup shown beside the content: it is all that is read.
        var modal = ui.Window.ShowPopup(new Button("Inside") { AccessibilityLabel = "Inside" }, behind);
        ui.Frames();
        Assert.Equal(["Inside"], Children(tree).Select(node => node.Label));
        modal.Close();
        ui.Frames();
        Assert.Equal(["Behind", "Saved"], Children(tree).Select(node => node.Label));
    }

    [Fact]
    public void A_popup_on_the_window_that_takes_focus_holds_it_and_gives_it_back()
    {
        var (ui, behind) = Open();
        using var _ = ui;
        behind.Focus();
        ui.Frames();
        var inside = new Button("Inside");
        var popup = ui.Window.ShowPopup(new StackPanel { inside }, null, PopupPlacement.Over);
        ui.Frames();
        Assert.Same(inside, ui.Window.FocusedElement);
        ui.Press(Key.Tab);
        Assert.Same(inside, ui.Window.FocusedElement);

        ui.Press(Key.Escape);
        ui.Frames();
        Assert.False(popup.IsOpen);
        Assert.Same(behind, ui.Window.FocusedElement);
    }

    [Fact]
    public void A_popup_on_the_window_is_described_and_takes_no_options_about_an_anchor()
    {
        var (ui, _) = Open();
        using var _ = ui;
        ui.Window.ShowPopup(new Box(new Label("Saved")) { Background = Colors.White }, null, takesFocus: false, lightDismiss: false);
        ui.Frames();
        Assert.Contains("Popup on the window:", ui.Window.DescribeLayout());
        Assert.Empty(ui.Window.AuditLayout());
        Assert.Contains("on the window", ui.Window.Popups[0].ToString());

        Assert.Throws<ArgumentException>(() => ui.Window.ShowPopup(new TestBox(), null, anchorRect: new Rect(0, 0, 1, 1)));
        Assert.Throws<ArgumentException>(() => ui.Window.ShowPopup(new TestBox(), null, matchAnchorWidth: true));
        Assert.Throws<ArgumentException>(() => ui.Window.ShowPopup(new TestBox(), null, holdsAnchorFocus: true));
    }

    /// <summary>A window with two buttons in its content, and a notice on it with a button of its own that takes no focus.</summary>
    private static (UIHarness Ui, Button First, Button Second, Button Notice, Popup Popup) OpenWithNotice()
    {
        var first = new Button("First");
        var second = new Button("Second");
        var ui = new UIHarness(new StackPanel { first, second }, new Size(300, 200));
        ui.Frames();
        var notice = new Button("Undo");
        var popup = ui.Window.ShowPopup(notice, null, PopupPlacement.Below, takesFocus: false, lightDismiss: false, alignment: PopupAlignment.Center, gap: 8);
        ui.Frames();
        return (ui, first, second, notice, popup);
    }

    [Fact]
    public void Tab_goes_from_the_contents_last_stop_into_a_popup_on_the_window_and_on_to_the_contents_first()
    {
        var (ui, first, second, notice, _) = OpenWithNotice();
        using var _ = ui;
        first.Focus();
        ui.Press(Key.Tab);
        Assert.Same(second, ui.Window.FocusedElement);
        ui.Press(Key.Tab);
        Assert.Same(notice, ui.Window.FocusedElement);
        Assert.True(notice.IsFocusVisible);
        ui.Press(Key.Tab);
        Assert.Same(first, ui.Window.FocusedElement);

        // Back the other way.
        ui.Press(Key.Tab, KeyModifiers.Shift);
        Assert.Same(notice, ui.Window.FocusedElement);
        ui.Press(Key.Tab, KeyModifiers.Shift);
        Assert.Same(second, ui.Window.FocusedElement);

        // With nothing focused, Tab starts at the content's first stop, Shift+Tab at the last popup's last.
        ui.Window.Unfocus(ui.Window.FocusedElement!);
        ui.Press(Key.Tab);
        Assert.Same(first, ui.Window.FocusedElement);
        ui.Window.Unfocus(ui.Window.FocusedElement!);
        ui.Press(Key.Tab, KeyModifiers.Shift);
        Assert.Same(notice, ui.Window.FocusedElement);
    }

    [Fact]
    public void While_a_modal_is_shown_Tab_stays_in_it_and_doesnt_reach_a_popup_on_the_window()
    {
        var (ui, first, _, notice, _) = OpenWithNotice();
        using var _ = ui;
        var one = new Button("One");
        var two = new Button("Two");
        ui.Window.ShowPopup(new StackPanel { one, two }, first);
        ui.Frames();
        Assert.Same(one, ui.Window.FocusedElement);
        ui.Press(Key.Tab);
        Assert.Same(two, ui.Window.FocusedElement);
        ui.Press(Key.Tab);
        Assert.Same(one, ui.Window.FocusedElement);
        Assert.False(notice.Focus());
    }

    [Fact]
    public void Focus_that_went_into_a_popup_taking_no_focus_goes_back_where_it_came_from_when_it_closes()
    {
        var (ui, first, second, notice, popup) = OpenWithNotice();
        using var _ = ui;
        second.Focus();
        ui.Press(Key.Tab);
        Assert.Same(notice, ui.Window.FocusedElement);
        var focusWhenClosed = (Element?)null;
        popup.Closed += _ => focusWhenClosed = ui.Window.FocusedElement;
        popup.Close();
        // Back before it is told it closed, shown as it was.
        Assert.Same(second, focusWhenClosed);
        Assert.Same(second, ui.Window.FocusedElement);
        Assert.True(second.IsFocusVisible);

        // From one notice to another, it goes back to where it was before the first.
        var one = new Button("One");
        var two = new Button("Two");
        var onePopup = ui.Window.ShowPopup(one, null, PopupPlacement.Above, takesFocus: false, lightDismiss: false);
        var twoPopup = ui.Window.ShowPopup(two, null, PopupPlacement.Below, takesFocus: false, lightDismiss: false);
        ui.Frames();
        first.Focus();
        ui.Press(Key.Tab);
        ui.Press(Key.Tab);
        Assert.Same(one, ui.Window.FocusedElement);
        ui.Press(Key.Tab);
        Assert.Same(two, ui.Window.FocusedElement);
        twoPopup.Close();
        // Focus came into the first from the content's second button.
        Assert.Same(second, ui.Window.FocusedElement);

        // Focus that has gone on since stays where it went.
        ui.Press(Key.Tab);
        Assert.Same(one, ui.Window.FocusedElement);
        first.Focus();
        onePopup.Close();
        Assert.Same(first, ui.Window.FocusedElement);
    }

    [Fact]
    public void Focus_goes_nowhere_when_where_it_came_from_has_left_the_tree()
    {
        var (ui, first, second, notice, popup) = OpenWithNotice();
        using var _ = ui;
        second.Focus();
        notice.Focus();
        ((StackPanel)ui.Window.Content!).Remove(second);
        ui.Frames();
        popup.Close();
        Assert.Null(ui.Window.FocusedElement);
        // Disposed with focus in it, it gives focus back once the tree is done changing.
        first.Focus();
        var other = new Button("Other");
        var otherPopup = ui.Window.ShowPopup(other, null, takesFocus: false, lightDismiss: false);
        ui.Frames();
        other.Focus();
        other.Dispose();
        Assert.False(otherPopup.IsOpen);
        ui.Frames();
        Assert.Same(first, ui.Window.FocusedElement);
    }

    private static List<IAccessibilityNode> Children(IAccessibilityTree tree)
    {
        var children = new List<IAccessibilityNode>();
        tree.GetChildren(children);
        return children;
    }
}
