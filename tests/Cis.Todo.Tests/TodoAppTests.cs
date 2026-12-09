using Cis.Platform;
using Cis.Testing;

namespace Cis.Todo.Tests;

/// <summary>
/// The app used as a user would: everything is found by what assistive technology reads it as, and changed by clicks,
/// typing and keys, with every frame checked along the way.
/// </summary>
public class TodoAppTests
{
    private const string Empty = "Nothing to do. Type something above and press Enter.";

    [Fact]
    public void Typing_a_title_and_pressing_Enter_adds_it_and_empties_the_box()
    {
        using var ui = new TodoHarness();
        // The box to type in has focus from the start, and there is nothing yet to count or clear.
        Assert.True(ui.Find("New todo").States.HasFlag(AccessibilityStates.Focused));
        Assert.True(ui.Find("Add").States.HasFlag(AccessibilityStates.Disabled));
        Assert.True(ui.Has(Empty));
        Assert.False(ui.Has("Clear completed"));

        ui.Type("Milk");
        Assert.False(ui.Find("Add").States.HasFlag(AccessibilityStates.Disabled));
        Assert.True(ui.Press(Key.Enter));
        Assert.Equal(["Milk"], Titles(ui.List));
        Assert.Equal("", ui.Find("New todo").Value);
        Assert.Equal(["Milk"], ui.Labels(AccessibilityRole.CheckBox));
        Assert.True(ui.Has("1 item left"));
        Assert.False(ui.Has(Empty));

        // Blank titles add nothing.
        ui.Type("   ");
        Assert.True(ui.Find("Add").States.HasFlag(AccessibilityStates.Disabled));
        ui.Press(Key.Enter);
        Assert.Equal(["Milk"], Titles(ui.List));

        // The button adds too.
        ui.Retype(" Eggs ");
        ui.Click("Add");
        Assert.Equal(["Milk", "Eggs"], Titles(ui.List));
        Assert.Equal(["Milk", "Eggs"], ui.Labels(AccessibilityRole.CheckBox));
        Assert.True(ui.Has("2 items left"));
    }

    [Fact]
    public void Ticking_items_counts_them_done_and_clearing_removes_them()
    {
        using var ui = new TodoHarness(List("Milk", "Eggs", "Bread"));
        Assert.True(ui.Has("3 items left"));
        Assert.True(ui.Find("Clear completed").States.HasFlag(AccessibilityStates.Disabled));

        ui.Click("Eggs", AccessibilityRole.CheckBox);
        Assert.True(ui.List.Items.Value[1].Done.Value);
        Assert.True(ui.Find("Eggs", AccessibilityRole.CheckBox).States.HasFlag(AccessibilityStates.Checked));
        Assert.True(ui.Has("2 items left"));
        Assert.False(ui.Find("Clear completed").States.HasFlag(AccessibilityStates.Disabled));

        // The clicked box has focus, and Space ticks it as well.
        Assert.True(ui.Press(Key.Space));
        Assert.False(ui.List.Items.Value[1].Done.Value);
        Assert.True(ui.Has("3 items left"));
        ui.Press(Key.Space);
        ui.Click("Bread", AccessibilityRole.CheckBox);
        Assert.True(ui.Has("1 item left"));

        ui.Click("Clear completed");
        Assert.Equal(["Milk"], Titles(ui.List));
        Assert.Equal(["Milk"], ui.Labels(AccessibilityRole.CheckBox));
        Assert.True(ui.Has("1 item left"));
        Assert.True(ui.Find("Clear completed").States.HasFlag(AccessibilityStates.Disabled));

        // With the last one gone, so is the footer.
        ui.Click("Delete Milk");
        Assert.Empty(ui.List.Items.Value);
        Assert.True(ui.Has(Empty));
        Assert.False(ui.Has("0 items left"));
        Assert.False(ui.Has("Clear completed"));
    }

    [Fact]
    public void Filters_show_the_items_left_or_done_and_follow_ticks()
    {
        var list = List("Milk", "Eggs", "Bread");
        list.Items.Value[1].Done.Value = true;
        using var ui = new TodoHarness(list);
        Assert.Equal(["Milk", "Eggs", "Bread"], ui.Labels(AccessibilityRole.CheckBox));

        ui.Click("Active");
        Assert.Equal(["Milk", "Bread"], ui.Labels(AccessibilityRole.CheckBox));
        // Ticked off in the active view, an item leaves it.
        ui.Click("Milk", AccessibilityRole.CheckBox);
        Assert.Equal(["Bread"], ui.Labels(AccessibilityRole.CheckBox));

        ui.Click("Done");
        Assert.Equal(["Milk", "Eggs"], ui.Labels(AccessibilityRole.CheckBox));
        ui.Click("Milk", AccessibilityRole.CheckBox);
        ui.Click("Eggs", AccessibilityRole.CheckBox);
        Assert.Empty(ui.Labels(AccessibilityRole.CheckBox));
        Assert.True(ui.Has("Nothing done yet."));

        // A new item shows in the views it belongs to.
        ui.Click("All");
        Assert.Equal(["Milk", "Eggs", "Bread"], ui.Labels(AccessibilityRole.CheckBox));
        ui.Click("Active");
        ui.Click("New todo");
        ui.Type("Tea");
        ui.Press(Key.Enter);
        Assert.Equal(["Milk", "Eggs", "Bread", "Tea"], ui.Labels(AccessibilityRole.CheckBox));
        ui.Click("Done");
        Assert.Empty(ui.Labels(AccessibilityRole.CheckBox));
    }

    [Fact]
    public void A_title_double_clicked_is_edited_in_place()
    {
        using var ui = new TodoHarness(List("Milk", "Eggs"));
        var milk = ui.List.Items.Value[0];

        // Enter keeps the change, trimmed.
        ui.Click("Milk", AccessibilityRole.Text, clicks: 2);
        var editor = ui.Find("Edit todo");
        Assert.True(editor.States.HasFlag(AccessibilityStates.Focused));
        Assert.Equal("Milk", editor.Value);
        ui.Retype(" Oat milk ");
        Assert.True(ui.Press(Key.Enter));
        Assert.Equal("Oat milk", milk.Title.Value);
        Assert.False(ui.Has("Edit todo"));
        Assert.Equal(["Oat milk", "Eggs"], ui.Labels(AccessibilityRole.CheckBox));

        // Escape drops it.
        ui.Click("Oat milk", AccessibilityRole.Text, clicks: 2);
        ui.Retype("Juice");
        Assert.True(ui.Press(Key.Escape));
        Assert.Equal("Oat milk", milk.Title.Value);
        Assert.False(ui.Has("Edit todo"));

        // Clicking elsewhere keeps it, and the click still does what it does there.
        ui.Click("Oat milk", AccessibilityRole.Text, clicks: 2);
        ui.Retype("Soy milk");
        ui.Click("Eggs", AccessibilityRole.CheckBox);
        Assert.Equal("Soy milk", milk.Title.Value);
        Assert.True(ui.List.Items.Value[1].Done.Value);
        Assert.False(ui.Has("Edit todo"));

        // A blank title deletes the item.
        ui.Click("Soy milk", AccessibilityRole.Text, clicks: 2);
        ui.Retype(" ");
        ui.Press(Key.Enter);
        Assert.Equal(["Eggs"], Titles(ui.List));
        Assert.Equal(["Eggs"], ui.Labels(AccessibilityRole.CheckBox));
    }

    [Fact]
    public void The_edit_button_edits_without_a_pointer()
    {
        using var ui = new TodoHarness(List("Milk", "Eggs"));
        // Assistive technology presses it.
        Assert.True(ui.Find("Edit Eggs").Perform(AccessibilityActions.Press));
        ui.Frames();
        Assert.True(ui.Find("Edit todo").States.HasFlag(AccessibilityStates.Focused));
        Assert.False(ui.Has("Edit Eggs"));
        ui.Retype("Ten eggs");
        ui.Press(Key.Enter);
        Assert.Equal(["Milk", "Ten eggs"], Titles(ui.List));
        Assert.True(ui.Has("Edit Ten eggs"));

        // From the keyboard: Tab goes from an item's box to its Edit button, and Space presses it.
        ui.Click("Milk", AccessibilityRole.CheckBox);
        ui.Press(Key.Space);
        ui.Press(Key.Tab);
        Assert.True(ui.Find("Edit Milk").States.HasFlag(AccessibilityStates.Focused));
        ui.Press(Key.Space);
        Assert.True(ui.Find("Edit todo").States.HasFlag(AccessibilityStates.Focused));
        ui.Retype("Oat milk");
        ui.Press(Key.Enter);
        Assert.Equal(["Oat milk", "Ten eggs"], Titles(ui.List));
    }

    /// <summary>
    /// Clicking Edit: the press focuses the button, and the click hides it as it builds the editor, which takes focus
    /// from it.
    /// </summary>
    [Fact]
    public void Clicking_the_edit_button_moves_focus_to_the_editor()
    {
        using var ui = new TodoHarness(List("Milk"));
        ui.Click("Edit Milk");
        var editor = ui.Find("Edit todo");
        Assert.True(editor.States.HasFlag(AccessibilityStates.Focused));
        Assert.Equal("Milk", editor.Value);
        Assert.False(ui.Has("Edit Milk"));
        ui.Type(" and eggs");
        ui.Press(Key.Enter);
        Assert.Equal(["Milk and eggs"], Titles(ui.List));
        Assert.True(ui.Has("Edit Milk and eggs"));
    }

    [Fact]
    public void Pressing_another_rows_button_while_editing_keeps_the_edit_and_presses_the_button()
    {
        using var ui = new TodoHarness(List("Milk", "Eggs", "Bread"));
        ui.Click("Milk", AccessibilityRole.Text, clicks: 2);
        ui.Retype("Oat milk");
        ui.Click("Delete Eggs");
        Assert.Equal(["Oat milk", "Bread"], Titles(ui.List));

        // Deleting the item being edited: the edit is kept as focus leaves, then the item goes.
        ui.Click("Bread", AccessibilityRole.Text, clicks: 2);
        ui.Retype("Rye bread");
        ui.Click("Delete Bread");
        Assert.Equal(["Oat milk"], Titles(ui.List));
        Assert.Equal(["Oat milk"], ui.Labels(AccessibilityRole.CheckBox));
    }

    [Fact]
    public void Every_control_says_what_it_is_for()
    {
        var list = List("Milk", "Eggs");
        list.Items.Value[1].Done.Value = true;
        using var ui = new TodoHarness(list);
        ui.Click("Milk", AccessibilityRole.Text, clicks: 2);

        var controls = ui.Nodes().Where(node => node.Role is AccessibilityRole.Button or AccessibilityRole.CheckBox
            or AccessibilityRole.TextField or AccessibilityRole.TextArea).ToList();
        Assert.All(controls, node => Assert.False(string.IsNullOrWhiteSpace(node.Label), $"A {node.Role} has no name."));
        Assert.Equal(
            ["New todo", "Add", "Milk", "Edit todo", "Delete Milk", "Eggs", "Edit Eggs", "Delete Eggs", "All", "Active", "Done", "Clear completed"],
            controls.Select(node => node.Label));
    }

    /// <summary>The window with items left and done, a title long enough to wrap, one being edited, and a filter chosen.</summary>
    [Fact]
    public void The_window_looks_as_it_did()
    {
        var list = List("Milk", "Eggs", "Call the plumber about the kitchen tap, which has been dripping since Tuesday", "Bread");
        list.Items.Value[1].Done.Value = true;
        using var ui = new TodoHarness(list);
        ui.Click("Active");
        ui.Click("Bread", AccessibilityRole.Text, clicks: 2);
        ui.Retype("Rye bread");
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "todos");
    }

    private static TodoList List(params string[] titles)
    {
        var list = new TodoList();
        foreach (var title in titles) list.Add(title);
        return list;
    }

    private static List<string> Titles(TodoList list) => [.. list.Items.Value.Select(item => item.Title.Value)];
}
