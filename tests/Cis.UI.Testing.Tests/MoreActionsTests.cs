using Cis.Platform;
using Cis.Reactive;
using static Cis.UI.Markup;
using static Cis.UI.Testing.Expectations;

namespace Cis.UI.Testing.Tests;

/// <summary>The locator actions a pointer or assistive technology makes beside the click, and the states they leave.</summary>
public sealed class MoreActionsTests
{
    [Fact]
    public void RightClick_opens_the_context_menu_and_Hover_moves_the_pointer_over_without_pressing()
    {
        var log = new List<string>();
        var window = Window("Menu", size: new Size(240, 200), content: () =>
            StackPanel(padding: 12, content: () =>
                Button("File", onClick: () => log.Add("clicked"), onPointerEnter: () => log.Add("entered"),
                    contextMenu: () => MenuItem("Rename", onClick: () => log.Add("renamed")))));
        using var ui = AppSession.Open(window, Apps.Options());
        var file = ui.GetByRole(AccessibilityRole.Button, "File");

        file.Hover();
        Assert.Equal(["entered"], log);
        file.RightClick();
        ui.GetByRole(AccessibilityRole.MenuItem, "Rename").Click();

        Assert.Equal(["entered", "renamed"], log);
        Expect(ui.GetByRole(AccessibilityRole.Menu)).ToHaveCount(0);
    }

    [Fact]
    public void Scroll_turns_the_wheel_over_the_node()
    {
        var window = Window("Rows", size: new Size(200, 160), content: () =>
            ScrollView(accessibilityLabel: "Rows", content: () => StackPanel(spacing: 4, padding: 8, content: () =>
            {
                for (var i = 0; i < 20; i++) Label($"Row {i}");
            })));
        using var ui = AppSession.Open(window, Apps.Options());

        Expect(ui.GetByText("Row 0")).ToBeVisible();
        ui.GetByRole(AccessibilityRole.ScrollArea, "Rows").Scroll(2000);

        Expect(ui.GetByText("Row 0")).ToBeHidden();
        Expect(ui.GetByText("Row 19")).ToBeVisible();
    }

    [Fact]
    public void Perform_does_what_assistive_technology_does_and_says_what_a_node_doesnt_offer()
    {
        var open = new Signal<bool>(false);
        var window = Window("Details", size: new Size(240, 200), content: () =>
            StackPanel(padding: 12, content: () => Expander(open, "Details", content: () => Label("Inside"))));
        using var ui = AppSession.Open(window, Apps.Options());
        var details = ui.GetByLabel("Details");

        Expect(details).Not.ToBeExpanded();
        details.Perform(AccessibilityActions.Expand);

        Expect(details).ToBeExpanded();
        Assert.True(open.Peek());
        Expect(ui.GetByText("Inside")).ToBeVisible();
        var failure = Assert.Throws<ExpectationException>(() => ui.GetByText("Inside").Perform(AccessibilityActions.Increment));
        Assert.Contains("doesn't offer Increment", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SelectOption_in_a_radio_group_clicks_the_option_which_is_then_selected()
    {
        var size = new Signal<string>("Small");
        var window = Window("Size", size: new Size(320, 120), content: () =>
            StackPanel(padding: 12, content: () => SegmentedControl(size, ["Small", "Medium", "Large"], accessibilityLabel: "Size")));
        using var ui = AppSession.Open(window, Apps.Options());
        var group = ui.GetByRole(AccessibilityRole.RadioGroup, "Size");

        group.SelectOption("Large");

        // A segment reads as a radio button: chosen is checked.
        Expect(group.GetByLabel("Large")).ToBeChecked();
        Expect(group.GetByLabel("Small")).Not.ToBeChecked();
        Assert.Equal("Large", size.Peek());
    }

    [Fact]
    public void SelectOption_in_a_list_clicks_the_item_which_is_then_selected()
    {
        var fruit = new ReactiveList<string>(["Apples", "Pears", "Plums"]);
        var picked = new Signal<string>("Apples");
        var window = Window("Fruit", size: new Size(240, 200), content: () =>
            ListBox(fruit, item => Label(() => item.Value), selected: picked, accessibilityLabel: "Fruit"));
        using var ui = AppSession.Open(window, Apps.Options());
        var list = ui.GetByRole(AccessibilityRole.List, "Fruit");

        list.SelectOption("Pears");

        // A row is read by what it holds, not by a name of its own.
        var pears = list.GetByRole(AccessibilityRole.ListItem).Has(ui.GetByText("Pears"));
        Assert.Equal("with role ListItem, holding read as \"Pears\" with role Text, inside read as \"Fruit\" with role List", pears.ToString());
        Expect(pears).ToBeSelected();
        Expect(list.GetByRole(AccessibilityRole.ListItem).Has(ui.GetByText("Apples"))).Not.ToBeSelected();
        Expect(list.GetByRole(AccessibilityRole.ListItem).Has(ui.GetByText("Kiwis"))).ToHaveCount(0);
        Assert.Equal("Pears", picked.Peek());

        // Every row holds some text; picking one by index comes after narrowing by what it holds.
        Expect(list.GetByRole(AccessibilityRole.ListItem).Has(ui.GetByRole(AccessibilityRole.Text))).ToHaveCount(3);
        Assert.Throws<InvalidOperationException>(() => list.GetByRole(AccessibilityRole.ListItem).First.Has(ui.GetByText("Pears")));
    }
}
