using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using static Cis.UI.Markup;
using static Cis.UI.Testing.Expectations;

namespace Cis.UI.Testing.Tests;

/// <summary>Expectations, which wait until they hold and then say what they expected and what there was.</summary>
public sealed class ExpectationTests
{
    private static readonly TimeSpan s_short = TimeSpan.FromMilliseconds(100);

    // How a failure says it waited s_short: stretched by CIS_WAIT_SCALE, as every wait is (set on CI).
    private static readonly string s_waited = $"after {HeadlessPlatform.ScaledWait(s_short).TotalSeconds:0.#} s";

    [Fact]
    public void An_expectation_waits_for_work_from_another_thread()
    {
        var count = new Signal<int>(0);
        using var ui = AppSession.Open(Apps.Counter(count), Apps.Options());
        var dispatcher = ui.Platform.Dispatcher;

        var cancellation = TestContext.Current.CancellationToken;
        var worker = Task.Run(async () =>
        {
            await Task.Delay(100, cancellation);
            dispatcher.Post(() => count.Value = 7);
        }, cancellation);

        Expect(ui.GetByText("7")).ToBeVisible();
        ui.WaitFor(worker);
    }

    [Fact]
    public void One_that_never_holds_says_what_it_expected_how_long_it_waited_and_what_there_was()
    {
        using var ui = AppSession.Open(Apps.Counter(), Apps.Options());

        var missing = Assert.Throws<ExpectationException>(() => Expect(ui.GetByText("5")).ToBeVisible(s_short));
        Assert.StartsWith($"Expecting read as \"5\" with role Text to be visible: {s_waited}, Nothing in the window is", missing.Message, StringComparison.Ordinal);
        Assert.Contains("The window has:", missing.Message, StringComparison.Ordinal);

        var wrong = Assert.Throws<ExpectationException>(() => Expect(ui.GetByRole(AccessibilityRole.Button, "Clear")).ToBeEnabled(s_short));
        Assert.StartsWith($"Expecting read as \"Clear\" with role Button to be enabled: {s_waited}, it is disabled: Button \"Clear\"", wrong.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void States_counts_and_their_opposites()
    {
        using var ui = AppSession.Open(Apps.Counter(), Apps.Options());
        var add = ui.GetByRole(AccessibilityRole.Button, "Add");
        var clear = ui.GetByRole(AccessibilityRole.Button, "Clear");

        Expect(ui.GetByRole(AccessibilityRole.Button)).ToHaveCount(2);
        Expect(ui.GetByRole(AccessibilityRole.Button)).Not.ToHaveCount(3);
        Expect(clear).ToBeDisabled();
        Expect(ui.GetByText("9")).Not.ToBeVisible();
        Expect(ui.GetByText("9")).ToBeHidden();
        add.Click();
        Expect(clear).ToBeEnabled();
        Expect(clear).Not.ToBeDisabled();
        Expect(ui.GetByText("1")).ToHaveLabel("1");
        add.Focus();
        Expect(add).ToBeFocused();
        Expect(clear).Not.ToBeFocused();
    }

    [Fact]
    public void A_range_is_expected_by_its_number_or_by_its_words()
    {
        var level = new Signal<double>(0.25);
        var window = Window("Progress", size: new Size(240, 100), content: () =>
            StackPanel(padding: 12, content: () => ProgressBar(value: Bind(() => level.Value), accessibilityLabel: "Progress")));
        using var ui = AppSession.Open(window, Apps.Options());
        var progress = ui.GetByRole(AccessibilityRole.ProgressIndicator, "Progress");

        Expect(progress).ToHaveValue(0.25);
        Assert.Equal(0.25, progress.RangeValue);
        level.Value = 0.5;
        Expect(progress).ToHaveValue(0.5);
        var failure = Assert.Throws<ExpectationException>(() => Expect(progress).ToHaveValue(0.75, s_short));
        Assert.Contains($"to have the range value 0.75: {s_waited}, its value is", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_value_is_expected_by_part_and_a_difference_in_it_is_shown_where_it_is()
    {
        var words = string.Concat(Enumerable.Repeat("All work and no play. ", 10)) + "The end.";
        var text = new Signal<string>(words);
        var window = Window("Long", size: new Size(300, 100), content: () =>
            StackPanel(padding: 12, content: () => TextBox(text, accessibilityLabel: "Page")));
        using var ui = AppSession.Open(window, Apps.Options());
        var page = ui.GetByRole(AccessibilityRole.TextField, "Page");

        Expect(page).ToHaveValue("All work and no play. All", LabelMatch.Prefix);
        Expect(page).ToHaveValue("The end.", LabelMatch.Contains);
        Expect(page).Not.ToHaveValue("The start.", LabelMatch.Contains);
        Expect(page).ToHaveLabel("Pa", LabelMatch.Prefix);

        // A value too long to show whole is shown from a little before where it first differs, and what was expected there.
        var failure = Assert.Throws<ExpectationException>(() => Expect(page).ToHaveValue(words.Replace("The end.", "The End.", StringComparison.Ordinal), s_short));
        Assert.Contains($"its value is …\"play. All work", failure.Message, StringComparison.Ordinal);
        Assert.Contains($"no play. The end.\" ({words.Length} characters), which differs from what is expected at character {words.Length - 4}: …\"play.",
            failure.Message, StringComparison.Ordinal);
        Assert.Contains($"no play. The End.\" ({words.Length} characters)", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(words, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_layout_expectation_names_each_problem_and_describes_the_layout()
    {
        var window = Window("Tight", size: new Size(240, 120), content: () =>
            StackPanel(width: 60, padding: 4, content: () => Button("Wide", width: 120)));
        // The layout means to overflow: the session doesn't audit it on every frame, the expectation does once.
        using var ui = AppSession.Open(window, Apps.Options() with { AuditLayout = false });

        var failure = Assert.Throws<ExpectationException>(() => Expect(ui).ToHaveNoLayoutProblems());

        Assert.StartsWith("The window's layout has 1 problem", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Wide", failure.Message, StringComparison.Ordinal);
    }
}
