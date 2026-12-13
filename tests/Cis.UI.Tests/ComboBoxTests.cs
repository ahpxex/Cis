using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// How a combo box opens its list, how the list is moved through and chosen from with the pointer and the keys, how it
/// closes and gives focus back, how the combo box sizes itself, follows its items and selection, and reads and shows.
/// </summary>
public class ComboBoxTests
{
    private static readonly string[] s_fruit = ["Apple", "Banana", "Cherry", "Dragon fruit"];

    /// <summary>A combo box of fruit bound to a signal, with a button before it for focus to come from.</summary>
    private static (UIHarness Ui, Signal<string> Choice, ComboBox Combo) Open(string start = "Banana", IReadOnlyList<string>? items = null,
        Size? size = null, string? placeholder = null)
    {
        var choice = new Signal<string>(start);
        ComboBox? combo = null;
        var ui = new UIHarness(Window("Test", size: size ?? new Size(300, 260), content: () =>
            StackPanel(horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start, spacing: 8, margin: 12, content: () =>
            {
                Button("Before");
                combo = placeholder is null
                    ? ComboBox(choice, items ?? s_fruit, accessibilityLabel: "Fruit")
                    : ComboBox(choice, items ?? s_fruit, placeholder: placeholder, accessibilityLabel: "Fruit");
            })));
        ui.Frames();
        return (ui, choice, combo!);
    }

    private static void ClickOn(UIHarness ui, Element element)
    {
        var center = element.BoundsInWindow.Center;
        ui.Click(center.X, center.Y);
    }

    private static List<MenuItem> Rows(UIHarness ui) =>
        ui.Window.Popups is [{ Content: Menu list }] ? [.. list.OfType<MenuItem>()] : [];

    private static IEnumerable<Element> Descendants(Element element)
    {
        for (var i = 0; i < element.ChildCount; i++)
        {
            var child = element.GetChild(i);
            yield return child;
            foreach (var inner in Descendants(child)) yield return inner;
        }
    }

    [Fact]
    public void A_press_opens_the_list_below_with_focus_on_the_choice_and_choosing_an_item_sets_it_and_gives_focus_back()
    {
        var (ui, choice, combo) = Open();
        using var _ = ui;
        Assert.False(combo.IsDropDownOpen);
        ClickOn(ui, combo);
        ui.Frames();
        Assert.True(combo.IsDropDownOpen);
        var list = Assert.IsType<Menu>(Assert.Single(ui.Window.Popups).Content);
        // Below it, at least as wide.
        Assert.True(list.BoundsInWindow.Y >= combo.BoundsInWindow.Bottom);
        Assert.True(list.BoundsInWindow.Width >= combo.BoundsInWindow.Width);
        var rows = Rows(ui);
        Assert.Equal(s_fruit, rows.Select(row => row.Text));
        Assert.Same(rows[1], ui.Window.FocusedElement);
        Assert.Equal([false, true, false, false], rows.Select(row => row.IsChecked));

        ClickOn(ui, rows[2]);
        ui.Frames();
        Assert.Equal("Cherry", choice.Value);
        Assert.Equal(2, combo.SelectedIndex);
        Assert.False(combo.IsDropDownOpen);
        Assert.Empty(ui.Window.Popups);
        Assert.Same(combo, ui.Window.FocusedElement);
        // Its elements went with it.
        Assert.True(rows[2].IsDisposed);
    }

    [Fact]
    public void The_keys_open_the_list_move_through_it_and_choose_and_escape_closes_it_with_the_choice_as_it_was()
    {
        var (ui, choice, combo) = Open();
        using var _ = ui;
        ui.Press(Key.Tab);
        ui.Press(Key.Tab);
        Assert.Same(combo, ui.Window.FocusedElement);

        Assert.True(ui.Press(Key.ArrowDown));
        ui.Frames();
        var rows = Rows(ui);
        Assert.Same(rows[1], ui.Window.FocusedElement);
        ui.Press(Key.ArrowDown);
        Assert.Same(rows[2], ui.Window.FocusedElement);
        ui.Press(Key.End);
        Assert.Same(rows[3], ui.Window.FocusedElement);
        // At the end it stays there.
        ui.Press(Key.ArrowDown);
        Assert.Same(rows[3], ui.Window.FocusedElement);
        ui.Press(Key.Home);
        Assert.Same(rows[0], ui.Window.FocusedElement);
        // The items are one stop for Tab.
        ui.Press(Key.Tab);
        Assert.Same(rows[0], ui.Window.FocusedElement);
        // Moving doesn't choose.
        Assert.Equal("Banana", choice.Value);

        ui.Press(Key.Escape);
        ui.Frames();
        Assert.False(combo.IsDropDownOpen);
        Assert.Equal("Banana", choice.Value);
        Assert.Same(combo, ui.Window.FocusedElement);

        // Space opens it too, and Enter chooses.
        ui.Press(Key.Space);
        ui.Frames();
        ui.Press(Key.ArrowUp);
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.Equal("Apple", choice.Value);
        Assert.False(combo.IsDropDownOpen);
        Assert.Same(combo, ui.Window.FocusedElement);
    }

    [Fact]
    public void A_press_on_the_combo_box_while_the_list_is_open_only_closes_it_and_the_pointer_moves_the_highlight()
    {
        var (ui, choice, combo) = Open();
        using var _ = ui;
        ClickOn(ui, combo);
        ui.Frames();
        var rows = Rows(ui);
        var over = rows[3].BoundsInWindow.Center;
        ui.Move(over.X, over.Y);
        ui.Frames();
        Assert.Same(rows[3], ui.Window.FocusedElement);

        ClickOn(ui, combo);
        ui.Frames();
        Assert.False(combo.IsDropDownOpen);
        Assert.Equal("Banana", choice.Value);
        // A press outside does the same.
        ClickOn(ui, combo);
        ui.Frames();
        ui.Click(290, 250);
        ui.Frames();
        Assert.False(combo.IsDropDownOpen);
        Assert.Same(combo, ui.Window.FocusedElement);
    }

    [Fact]
    public void It_is_as_wide_as_its_widest_item_whatever_is_chosen_and_shows_a_placeholder_in_its_own_color_while_nothing_is()
    {
        var (ui, choice, combo) = Open(start: "Apple", placeholder: "Pick a fruit");
        using var _ = ui;
        var width = combo.Bounds.Width;
        choice.Value = "Dragon fruit";
        ui.Frames();
        Assert.Equal(width, combo.Bounds.Width);
        var label = (Label)combo.GetChild(0);
        Assert.Equal("Dragon fruit", label.Text);
        Assert.False(label.IsTruncated);

        choice.Value = "Durian";
        ui.Frames();
        Assert.Equal(-1, combo.SelectedIndex);
        Assert.Equal("Pick a fruit", label.Text);
        Assert.Equal((Cis.Graphics.Brush)Theme.Light.SecondaryForeground, label.InheritedForeground);
        Assert.Null(combo.SelectedItem);

        // The placeholder's color is its own: the list it opens draws its items in the foreground.
        ClickOn(ui, combo);
        ui.Frames();
        // The list rounds its corners by the theme's radius, and so does the shadow it casts.
        Assert.Equal(new CornerRadius(Theme.Light.ControlCornerRadius + 2), ui.Window.Popups[0].Content.CornerRadius);
        var row = Rows(ui)[1];
        Assert.False(row.IsFocused);
        Assert.Equal((Cis.Graphics.Brush)Theme.Light.Foreground, row.InheritedForeground);
        Assert.Equal((Cis.Graphics.Brush)Theme.Light.Foreground, combo.InheritedForeground);
    }

    [Fact]
    public void It_follows_a_reactive_list_of_items_and_a_choice_taken_away_leaves_none()
    {
        var items = new ReactiveList<string>(["Red", "Green"]);
        var choice = new Signal<string>("Green");
        ComboBox? combo = null;
        using var ui = new UIHarness(Window("Test", size: new Size(300, 200), content: () =>
            StackPanel(horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start, margin: 12, content: () =>
                combo = ComboBox(choice, items, itemText: c => c.ToUpperInvariant(), accessibilityLabel: "Colour"))));
        ui.Frames();
        Assert.Equal(["RED", "GREEN"], combo!.Items);
        Assert.Equal(1, combo.SelectedIndex);

        items.Insert(0, "Blue");
        ui.Frames();
        Assert.Equal(["BLUE", "RED", "GREEN"], combo.Items);
        Assert.Equal(2, combo.SelectedIndex);

        // Open while the items change: the list closes.
        ClickOn(ui, combo);
        ui.Frames();
        Assert.True(combo.IsDropDownOpen);
        items.RemoveAt(2);
        ui.Frames();
        Assert.False(combo.IsDropDownOpen);
        Assert.Equal(-1, combo.SelectedIndex);
        Assert.Equal("Green", choice.Value);
    }

    [Fact]
    public void A_long_list_is_cut_to_the_room_and_scrolls_with_the_choice_in_view()
    {
        var many = Enumerable.Range(1, 60).Select(i => $"Item {i}").ToArray();
        var (ui, _, combo) = Open(start: "Item 50", items: many, size: new Size(300, 600));
        using var __ = ui;
        ClickOn(ui, combo);
        ui.Frames();
        var list = Assert.IsType<Menu>(Assert.Single(ui.Window.Popups).Content);
        Assert.True(list.Bounds.Height <= ComboBox.MaxListHeight + 0.5f, $"{list.Bounds.Height}");
        var rows = Rows(ui);
        var chosen = rows[49].BoundsInWindow;
        Assert.True(list.BoundsInWindow.Contains(chosen), $"{chosen} isn't inside {list.BoundsInWindow}");
        Assert.Empty(ui.Window.AuditLayout());

        // A short one isn't stretched.
        ui.Press(Key.Escape);
        ui.Frames();
        var (small, _, smallCombo) = Open();
        using var ___ = small;
        ClickOn(small, smallCombo);
        small.Frames();
        var smallList = small.Window.Popups[0].Content;
        Assert.True(smallList.Bounds.Height < 4 * 40, $"{smallList.Bounds.Height}");
    }

    [Fact]
    public void It_reads_as_a_pop_up_button_with_its_choice_as_its_value_and_its_list_as_a_menu_of_items()
    {
        var (ui, _, combo) = Open();
        using var _ = ui;
        var button = ui.Driver.Find("Fruit", AccessibilityRole.PopUpButton);
        Assert.Equal("Banana", button.Value);
        Assert.DoesNotContain(ui.Driver.FindAll(role: AccessibilityRole.Text), node => node.Label == "Banana");

        ui.Driver.Click(button);
        ui.Frames();
        var tree = ui.View.Accessibility!;
        var children = new List<IAccessibilityNode>();
        tree.GetChildren(children);
        var menu = Assert.Single(children);
        Assert.Equal(AccessibilityRole.Menu, menu.Role);
        Assert.Equal(s_fruit, ui.Driver.Labels(AccessibilityRole.MenuItem));
        var banana = ui.Driver.Find("Banana", AccessibilityRole.MenuItem);
        Assert.True((banana.States & AccessibilityStates.Checked) != 0);
        Assert.Same(banana, ui.Driver.Focused());

        // Pressing an item through assistive technology chooses it.
        Assert.True(ui.Driver.Find("Cherry", AccessibilityRole.MenuItem).Perform(AccessibilityActions.Press));
        ui.Frames();
        Assert.Equal("Cherry", ui.Driver.Find("Fruit", AccessibilityRole.PopUpButton).Value);
        Assert.False(combo.IsDropDownOpen);
    }

    [Fact]
    public void A_list_the_tree_closes_late_doesnt_close_one_opened_since_and_a_disposed_combo_box_closes_its_list()
    {
        var (ui, _, combo) = Open();
        using var _ = ui;
        ClickOn(ui, combo);
        ui.Frames();
        var first = Rows(ui)[0];
        // Hidden and shown again before the closing is told: opened again meanwhile.
        combo.IsVisible = false;
        combo.IsVisible = true;
        Assert.False(combo.IsDropDownOpen);
        ui.Frames();
        combo.OpenDropDown();
        Assert.True(combo.IsDropDownOpen);
        ui.Platform.RunPending();
        ui.Frames();
        Assert.True(combo.IsDropDownOpen);
        Assert.True(first.IsDisposed);

        var second = Rows(ui)[0];
        combo.Dispose();
        Assert.Empty(ui.Window.Popups);
        // Its elements go once the work under way is done.
        ui.Platform.RunPending();
        Assert.True(second.IsDisposed);
        ui.Frames();
    }

    /// <summary>Taking focus as it opens runs the app's handlers: what they do to the combo box is heeded, not undone.</summary>
    [Fact]
    public void A_focus_handler_that_disposes_or_disables_the_combo_box_as_it_opens_leaves_the_list_closed()
    {
        var (ui, _, combo) = Open();
        using var _ = ui;
        combo.GotFocus += combo.Dispose;
        ClickOn(ui, combo);
        ui.Frames();
        Assert.True(combo.IsDisposed);
        Assert.Empty(ui.Window.Popups);

        var (other, _, disabled) = Open();
        using (other)
        {
            disabled.GotFocus += () => disabled.IsEnabled = false;
            disabled.OpenDropDown();
            other.Frames();
            Assert.False(disabled.IsDropDownOpen);
            Assert.Empty(other.Window.Popups);
        }
    }

    [Fact]
    public void An_open_combo_box_looks_right_in_light_and_dark()
    {
        foreach (var (theme, name) in new[] { (Theme.Light, "combo-box-open"), (Theme.Dark, "combo-box-open-dark") })
        {
            var (ui, _, combo) = Open(size: new Size(220, 240));
            using var _ = ui;
            ui.Window.Theme = theme;
            ui.Press(Key.Tab);
            ui.Press(Key.Tab);
            ui.Press(Key.ArrowDown);
            ui.Frames();
            ui.Press(Key.ArrowDown);
            ui.Frames();
            Assert.True(combo.IsDropDownOpen);
            Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, name);
        }
    }

    /// <summary>A form's missing choice: the markup's <c>invalid:</c> draws the border, and the focus ring, in the error color.</summary>
    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void An_invalid_combo_box_has_its_border_and_focus_ring_in_the_error_color(ColorScheme scheme)
    {
        var choice = new Signal<string>("");
        var invalid = new Signal<bool>(true);
        ComboBox? focused = null;
        using var ui = new UIHarness(Window("Test", sizeToContent: SizeToContent.WidthAndHeight, content: () =>
            StackPanel(horizontalAlignment: Alignment.Start, spacing: 10, margin: 12, content: () =>
            {
                ComboBox(new Signal<string>("Apple"), s_fruit, accessibilityLabel: "Valid");
                ComboBox(new Signal<string>(""), s_fruit, placeholder: "At rest", invalid: true, accessibilityLabel: "At rest");
                focused = ComboBox(choice, s_fruit, placeholder: "Choose a fruit", invalid: invalid, accessibilityLabel: "Fruit");
            })));
        ui.Window.Theme = Theme.For(scheme);
        ui.Frames();
        Assert.True(focused!.IsInvalid);
        ui.Press(Key.Tab);
        ui.Press(Key.Tab);
        ui.Press(Key.Tab);
        ui.Frames();
        Assert.True(focused.IsFocusVisible);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"combo-box-invalid-{scheme.ToString().ToLowerInvariant()}");

        // Chosen, the form finds it right again, and it draws as any combo box.
        invalid.Value = false;
        ui.Frames();
        Assert.False(focused.IsInvalid);
    }

    /// <summary>
    /// The list is part of the combo box: while it is open, the combo box keeps focus to the app (no lost and got focus,
    /// its focus binding stays), as a native pop-up button does; a form checking a field as the user leaves it doesn't
    /// find the combo box left as its list opens. It loses focus when focus really goes elsewhere, or the window goes.
    /// </summary>
    [Fact]
    public void While_its_list_is_open_the_combo_box_keeps_focus_to_the_app()
    {
        var choice = new Signal<string>("Banana");
        var focus = new Signal<string?>(null);
        int got = 0, lost = 0;
        ComboBox? combo = null;
        using var ui = new UIHarness(Window("Test", size: new Size(300, 260), content: () =>
            StackPanel(horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start, spacing: 8, margin: 12, content: () =>
            {
                Button("Before", focused: focus.Is<string?>("before"));
                combo = ComboBox(choice, s_fruit, focused: focus.Is<string?>("combo"), onGotFocus: () => got++, onLostFocus: () => lost++,
                    accessibilityLabel: "Fruit");
                Button("After", focused: focus.Is<string?>("after"));
            })));
        ui.Frames();
        ui.Press(Key.Tab);
        ui.Press(Key.Tab);
        Assert.Same(combo, ui.Window.FocusedElement);
        Assert.Equal((1, 0, "combo"), (got, lost, focus.Peek()));

        // Open, moved through, chosen from: focus went into the list and back, and the combo box was never left.
        ui.Press(Key.ArrowDown);
        ui.Frames();
        Assert.IsType<MenuItem>(ui.Window.FocusedElement);
        Assert.Same(combo, ui.Window.FocusHolder);
        Assert.Equal((1, 0, "combo"), (got, lost, focus.Peek()));
        ui.Press(Key.ArrowDown);
        ui.Press(Key.Enter);
        ui.Frames();
        Assert.Equal("Cherry", choice.Peek());
        Assert.Same(combo, ui.Window.FocusedElement);
        Assert.Null(ui.Window.FocusHolder);
        Assert.Equal((1, 0, "combo"), (got, lost, focus.Peek()));

        // Opened with the pointer and closed with Escape: the same.
        ClickOn(ui, combo!);
        ui.Frames();
        Assert.True(combo!.IsDropDownOpen);
        ui.Press(Key.Escape);
        ui.Frames();
        Assert.Same(combo, ui.Window.FocusedElement);
        Assert.Equal((1, 0, "combo"), (got, lost, focus.Peek()));

        // The window going while the list is open closes it; the combo box lost focus with the window, and gets it back with it.
        ui.Press(Key.ArrowDown);
        ui.Frames();
        ui.View.SetFocus(false);
        ui.Frames();
        Assert.False(combo.IsDropDownOpen);
        Assert.Equal((1, 1, "combo"), (got, lost, focus.Peek()));
        ui.View.SetFocus(true);
        ui.Frames();
        Assert.Same(combo, ui.Window.FocusedElement);
        Assert.Equal((2, 1, "combo"), (got, lost, focus.Peek()));

        // Focus going elsewhere from the combo box, it is left.
        ui.Press(Key.Tab);
        Assert.Equal((2, 2, "after"), (got, lost, focus.Peek()));
    }

    /// <summary>A combo box taken away, hidden or disabled while its list is open lets go of focus as a focused element does: untold, its binding back to the default.</summary>
    [Theory]
    [InlineData("removed")]
    [InlineData("hidden")]
    [InlineData("disabled")]
    public void A_combo_box_that_goes_while_its_list_is_open_lets_go_of_focus_untold(string how)
    {
        var focus = new Signal<string?>(null);
        var shown = new Signal<bool>(true);
        var lost = 0;
        ComboBox? combo = null;
        StackPanel? panel = null;
        using var ui = new UIHarness(Window("Test", size: new Size(300, 260), content: () =>
            panel = StackPanel(horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start, spacing: 8, margin: 12, content: () =>
            {
                Button("Before");
                combo = ComboBox(new Signal<string>("Apple"), s_fruit, focused: focus.Is<string?>("combo"), onLostFocus: () => lost++,
                    accessibilityLabel: "Fruit");
            })));
        ui.Frames();
        focus.Value = "combo";
        ui.Frames();
        ui.Press(Key.ArrowDown);
        ui.Frames();
        Assert.Same(combo, ui.Window.FocusHolder);

        switch (how)
        {
            case "removed": panel!.Remove(combo!); break;
            case "hidden": combo!.IsVisible = false; break;
            default: combo!.IsEnabled = false; break;
        }
        ui.Frames();
        Assert.False(combo!.IsDropDownOpen);
        Assert.Null(ui.Window.FocusHolder);
        Assert.Equal(0, lost);
        Assert.Null(focus.Peek());
        if (how == "removed") combo.Dispose();
    }

    [Fact]
    public void The_app_changing_the_selection_back_and_forth_allocates_nothing()
    {
        var fruit = new Signal<string>("Apple");
        string[] fruits = ["Apple", "Banana", "Cherry"];
        using var ui = new UIHarness(Window("Combo", size: new Size(300, 120), content: () => StackPanel(padding: 10, content: () =>
            ComboBox(fruit, fruits, horizontalAlignment: Alignment.Start, accessibilityLabel: "Fruit"))), checkFrames: false);
        ui.Frames();
        void Change()
        {
            foreach (var name in fruits)
            {
                fruit.Value = name;
                ui.Platform.RenderFrames();
            }
        }
        for (var i = 0; i < 40; i++) Change();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Change));
    }
}
