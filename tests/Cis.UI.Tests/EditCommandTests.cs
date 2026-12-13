using Cis.Platform;
using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// The Edit menu's commands where no text is being edited: which element they go to, what the menu shows enabled, and
/// that asking does nothing.
/// </summary>
public class EditCommandTests
{
    /// <summary>
    /// A shelf that takes Copy and Paste, with a book in it that takes Copy alone and a search field, then a button that
    /// takes nothing; each reports into <paramref name="log"/>.
    /// </summary>
    private static UIHarness Shelf(List<string> log, Signal<string> search, Signal<bool>? enabled = null)
    {
        enabled ??= new(true);
        var ui = new UIHarness(Window("Edit", size: new Size(400, 300), content: () => StackPanel(padding: 20, spacing: 10, content: () =>
        {
            StackPanel(spacing: 10, accessibilityRole: AccessibilityRole.Group, accessibilityLabel: "Shelf", enabled: Bind(() => enabled.Value),
                onEditCommand: e =>
                {
                    log.Add($"shelf {e.Command} {(e.Performs ? "do" : "ask")}");
                    if (e.Command is EditCommand.Copy or EditCommand.Paste) e.Handled = true;
                },
                content: () =>
                {
                    Button("Book", onEditCommand: e =>
                    {
                        log.Add($"book {e.Command} {(e.Performs ? "do" : "ask")}");
                        if (e.Command == EditCommand.Copy) e.Handled = true;
                    });
                    TextBox(search, accessibilityLabel: "Search");
                });
            Button("Elsewhere");
        })));
        ui.Frames();
        return ui;
    }

    [Fact]
    public void A_command_goes_up_from_focus_to_the_first_element_that_takes_it_and_asking_does_nothing()
    {
        var log = new List<string>();
        using var ui = Shelf(log, new(""));
        ui.Driver.Click("Book");

        // The menu asks, as it shows: enabled where an element takes the command, and nothing is done.
        Assert.True(ui.View.IsEditCommandEnabled(EditCommand.Copy));
        Assert.Equal(["book Copy ask"], log);
        log.Clear();
        Assert.True(ui.View.IsEditCommandEnabled(EditCommand.Paste));
        Assert.Equal(["book Paste ask", "shelf Paste ask"], log);
        log.Clear();
        Assert.False(ui.View.IsEditCommandEnabled(EditCommand.SelectAll));
        Assert.Equal(["book SelectAll ask", "shelf SelectAll ask"], log);
        log.Clear();

        // Chosen, the element that takes it does it.
        Assert.True(ui.View.ChooseEditCommand(EditCommand.Paste));
        Assert.Equal(["book Paste ask", "shelf Paste ask", "book Paste do", "shelf Paste do"], log);
        log.Clear();
        Assert.False(ui.View.ChooseEditCommand(EditCommand.Undo));
        Assert.Equal(["book Undo ask", "shelf Undo ask"], log);
        log.Clear();

        // Its shortcut, which the element doesn't use as a key, is the menu's too.
        Assert.True(ui.Driver.PressShortcut(Key.C));
        Assert.Equal(["book Copy ask", "book Copy do"], log);
        log.Clear();

        // Focus outside them: nothing takes it.
        ui.Driver.Click("Elsewhere");
        Assert.False(ui.View.IsEditCommandEnabled(EditCommand.Paste));
        Assert.False(ui.Driver.PressShortcut(Key.V));
        Assert.Empty(log);
    }

    [Fact]
    public void Text_being_edited_takes_the_commands_itself()
    {
        var log = new List<string>();
        var search = new Signal<string>("Persuasion");
        using var ui = Shelf(log, search);
        ui.Driver.Click("Search");

        Assert.True(ui.View.IsEditCommandEnabled(EditCommand.SelectAll));
        Assert.True(ui.View.ChooseEditCommand(EditCommand.SelectAll));
        ui.Frames();
        var box = Assert.IsType<TextBox>(ui.Window.FocusedElement);
        Assert.Equal(new TextRange(0, "Persuasion".Length), box.Selection);
        Assert.Empty(log);
    }

    [Fact]
    public void Nothing_focused_offers_it_to_the_content_and_a_disabled_one_is_offered_nothing()
    {
        var log = new List<string>();
        var enabled = new Signal<bool>(true);
        using var ui = Shelf(log, new(""), enabled);
        ui.Driver.Click("Book");

        enabled.Value = false;
        ui.Frames();
        // Focus left the book as it was disabled: the content is asked, which is not in the shelf.
        Assert.False(ui.View.IsEditCommandEnabled(EditCommand.Copy));
        Assert.Empty(log);

        enabled.Value = true;
        ui.Frames();
        Assert.False(ui.View.IsEditCommandEnabled(EditCommand.Copy));
        Assert.Empty(log);
    }

    [Fact]
    public void A_list_selecting_several_takes_Select_All_and_one_selecting_one_doesnt()
    {
        var items = new ReactiveList<string>(["Apple", "Banana", "Cherry"]);
        var selection = new ReactiveList<string>();
        using var ui = new UIHarness(Window("Lists", size: new Size(400, 300), content: () => StackPanel(padding: 20, spacing: 10, content: () =>
        {
            ListBox(items, item => Label(() => item.Value), selection: selection, multiple: true, rowHeight: 28, height: 100, accessibilityLabel: "Several");
            ListBox(items, item => Label(() => item.Value), selected: new Signal<string>("Apple"), rowHeight: 28, height: 100, accessibilityLabel: "One");
        })));
        ui.Frames();

        ui.Driver.Click(ui.Driver.FindAll("Banana", AccessibilityRole.Text)[0].Parent!);
        Assert.Equal(["Banana"], selection.Peek());
        Assert.True(ui.View.IsEditCommandEnabled(EditCommand.SelectAll));
        Assert.Equal(["Banana"], selection.Peek());
        Assert.True(ui.View.ChooseEditCommand(EditCommand.SelectAll));
        ui.Frames();
        Assert.Equal(["Apple", "Banana", "Cherry"], selection.Peek().Order());

        ui.Driver.Click(ui.Driver.FindAll("Cherry", AccessibilityRole.Text)[^1].Parent!);
        Assert.False(ui.View.IsEditCommandEnabled(EditCommand.SelectAll));
    }
}
