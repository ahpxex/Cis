using Cis.Platform;
using Cis.Reactive;
using static Cis.UI.Markup;
using static Cis.UI.Testing.Expectations;

namespace Cis.UI.Testing.Tests;

/// <summary>Locators: queries found anew on every use, whose actions wait for what they act on as its user would.</summary>
public sealed class LocatorTests
{
    private static readonly TimeSpan s_short = TimeSpan.FromMilliseconds(100);

    [Fact]
    public void A_locator_finds_the_node_as_it_is_now_so_one_built_again_is_still_found()
    {
        var other = new Signal<bool>(false);
        var clicks = 0;
        var window = Window("Swap", size: new Size(200, 120), content: () =>
            Show(() => other.Value,
                then: () => Button("Add", onClick: () => { clicks++; other.Value = false; }),
                otherwise: () => Button("Add", onClick: () => { clicks++; other.Value = true; })));
        using var ui = AppSession.Open(window, Apps.Options());
        var add = ui.GetByRole(AccessibilityRole.Button, "Add");

        var first = add.Node;
        add.Click();
        // The button clicked was replaced by another read the same: the node held is gone, the locator finds the new one.
        Assert.False(first.IsAlive);
        add.Click();

        Assert.Equal(2, clicks);
        Assert.False(other.Peek());
    }

    [Fact]
    public void An_action_waits_for_what_work_from_another_thread_brings()
    {
        var late = new Signal<bool>(false);
        var clicked = false;
        var window = Window("Late", size: new Size(200, 120), content: () =>
            Show(() => late.Value, then: () => Button("Late", onClick: () => clicked = true)));
        using var ui = AppSession.Open(window, Apps.Options());
        var dispatcher = ui.Platform.Dispatcher;

        var cancellation = TestContext.Current.CancellationToken;
        var worker = Task.Run(async () =>
        {
            await Task.Delay(100, cancellation);
            dispatcher.Post(() => late.Value = true);
        }, cancellation);
        ui.GetByRole(AccessibilityRole.Button, "Late").Click();

        Assert.True(clicked);
        ui.WaitFor(worker);
    }

    [Fact]
    public void A_click_on_a_disabled_button_waits_then_says_so_and_force_clicks_it_to_no_effect()
    {
        var count = new Signal<int>(0);
        using var ui = AppSession.Open(Apps.Counter(count), Apps.Options());
        var clear = ui.GetByRole(AccessibilityRole.Button, "Clear");

        var failure = Assert.Throws<ExpectationException>(() => clear.Click(timeout: s_short));
        Assert.StartsWith("Clicking read as \"Clear\" with role Button: after ", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Button \"Clear\"", failure.Message, StringComparison.Ordinal);
        Assert.Contains("is disabled.", failure.Message, StringComparison.Ordinal);

        count.Value = 3;
        clear.Click();
        Assert.Equal(0, count.Peek());
        clear.Click(force: true);
        Assert.Equal(0, count.Peek());
    }

    [Fact]
    public void Several_found_fail_an_action_and_a_scope_or_an_index_picks_one()
    {
        var pressed = "";
        var window = Window("Groups", size: new Size(320, 320), content: () =>
            StackPanel(spacing: 8, padding: 12, content: () =>
            {
                Group(header: "First", content: () => Button("OK", onClick: () => pressed = "first"));
                Group(header: "Second", content: () => Button("OK", onClick: () => pressed = "second"));
            }));
        using var ui = AppSession.Open(window, Apps.Options());
        var ok = ui.GetByRole(AccessibilityRole.Button, "OK");

        var failure = Assert.Throws<ExpectationException>(() => ok.Click(timeout: s_short));
        Assert.Contains("2 nodes are read as \"OK\" with role Button:", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Narrow it", failure.Message, StringComparison.Ordinal);
        Assert.Equal(2, ok.Count);

        ok.Last.Click();
        Assert.Equal("second", pressed);
        ok.First.Click();
        Assert.Equal("first", pressed);
        ok.Nth(-1).Click();
        Assert.Equal("second", pressed);

        var inFirst = ui.GetByRole(AccessibilityRole.Group, "First").GetByRole(AccessibilityRole.Button, "OK");
        Assert.Equal("read as \"OK\" with role Button, inside read as \"First\" with role Group", inFirst.ToString());
        inFirst.Click();
        Assert.Equal("first", pressed);
        Assert.Equal("the last read as \"OK\" with role Button", ok.Last.ToString());
    }

    [Fact]
    public void Nothing_found_says_what_is_close_to_it_and_what_the_window_has()
    {
        using var ui = AppSession.Open(Apps.Counter(), Apps.Options());

        var failure = Assert.Throws<ExpectationException>(() => ui.GetByRole(AccessibilityRole.Button, "add").Click(timeout: s_short));

        Assert.Contains("Nothing in the window is read as \"add\" with role Button.", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Close to it:", failure.Message, StringComparison.Ordinal);
        Assert.Contains("The window has:", failure.Message, StringComparison.Ordinal);
        Assert.Equal(0, ui.GetByRole(AccessibilityRole.Button, "add").Count);
    }

    [Fact]
    public void Nothing_found_by_index_or_inside_what_isnt_there_says_which()
    {
        using var ui = AppSession.Open(Apps.Counter(), Apps.Options());
        var buttons = ui.GetByRole(AccessibilityRole.Button).Count;

        // Some are there, fewer than the index needs.
        var past = Assert.Throws<ExpectationException>(() => ui.GetByRole(AccessibilityRole.Button).Nth(buttons).Click(timeout: s_short));
        Assert.Contains($"Only {buttons} nodes are with role Button, so none is number {buttons} (from 0).", past.Message, StringComparison.Ordinal);

        // What it is looked for inside is what is missing, and what is close to that is said.
        var outside = Assert.Throws<ExpectationException>(() => ui.GetByRole(AccessibilityRole.Group, "Steps").GetByRole(AccessibilityRole.Button).Click(timeout: s_short));
        Assert.Contains("What it is inside isn't there. Nothing in the window is read as \"Steps\" with role Group.", outside.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_click_scrolls_what_is_scrolled_away_into_view_first_as_its_user_would()
    {
        var clicked = -1;
        var window = Window("Rows", size: new Size(200, 160), content: () =>
            ScrollView(content: () => StackPanel(spacing: 4, padding: 8, content: () =>
            {
                for (var i = 0; i < 20; i++)
                {
                    var row = i;
                    Button($"Row {row}", onClick: () => clicked = row);
                }
            })));
        using var ui = AppSession.Open(window, Apps.Options());
        var last = ui.GetByRole(AccessibilityRole.Button, "Row 19");

        Expect(last).ToBeHidden();
        Assert.False(last.IsVisible);
        last.Click();

        Assert.Equal(19, clicked);
        Expect(last).ToBeVisible();
        Expect(ui.GetByRole(AccessibilityRole.Button, "Row 0")).ToBeHidden();
        ui.GetByRole(AccessibilityRole.Button, "Row 0").ScrollIntoView();
        Expect(ui.GetByRole(AccessibilityRole.Button, "Row 0")).ToBeVisible();
    }

    [Fact]
    public void Fill_replaces_a_fields_text_and_Type_adds_where_the_caret_is()
    {
        var text = new Signal<string>("old");
        var window = Window("Field", size: new Size(240, 120), content: () =>
            StackPanel(padding: 12, content: () => TextBox(text, accessibilityLabel: "Name")));
        using var ui = AppSession.Open(window, Apps.Options());
        var name = ui.GetByRole(AccessibilityRole.TextField, "Name");

        name.Fill("Ada");
        Expect(name).ToHaveValue("Ada");
        Expect(name).ToBeFocused();
        name.Type(" L");
        Expect(name).ToHaveValue("Ada L");
        Assert.Equal("Ada L", text.Peek());
        name.Fill("");
        Assert.Equal("", text.Peek());
    }

    [Fact]
    public void Check_and_Uncheck_click_only_when_the_box_isnt_already_so()
    {
        var on = new Signal<bool>(false);
        var changes = 0;
        var window = Window("Box", size: new Size(200, 100), content: () =>
            StackPanel(padding: 12, content: () => CheckBox(on, text: "Wi-Fi", onCheckedChanged: _ => changes++)));
        using var ui = AppSession.Open(window, Apps.Options());
        var box = ui.GetByRole(AccessibilityRole.CheckBox, "Wi-Fi");

        box.Check();
        box.Check();
        Expect(box).ToBeChecked();
        Assert.True(on.Peek());
        box.Uncheck();
        Expect(box).Not.ToBeChecked();

        Assert.False(on.Peek());
        Assert.Equal(2, changes);
    }

    [Fact]
    public void SelectOption_opens_a_pop_up_button_and_chooses_its_item()
    {
        var color = new Signal<string>("Red");
        var window = Window("Choice", size: new Size(240, 200), content: () =>
            StackPanel(padding: 12, content: () => ComboBox(color, ["Red", "Green", "Blue"], accessibilityLabel: "Color")));
        using var ui = AppSession.Open(window, Apps.Options());
        var choice = ui.GetByRole(AccessibilityRole.PopUpButton, "Color");

        choice.SelectOption("Blue");

        Expect(choice).ToHaveValue("Blue");
        Assert.Equal("Blue", color.Peek());
        Expect(ui.GetByRole(AccessibilityRole.MenuItem)).ToHaveCount(0);
        var failure = Assert.Throws<ExpectationException>(() => ui.GetByRole(AccessibilityRole.Button, "Missing").SelectOption("x", s_short));
        Assert.Contains("Nothing in the window is", failure.Message, StringComparison.Ordinal);
    }
}
