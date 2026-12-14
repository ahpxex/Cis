using Cis.Platform;
using Cis.UI.Testing;
using Cis.UI.Testing.Xunit;
using static Cis.UI.Testing.Expectations;

[assembly: CisSessions]

namespace Cis.Package.Tests;

/// <summary>The tally's tests, as an app's own are written: a session, locators, expectations, a screenshot, a trace and a script.</summary>
public sealed class TallyTests : IDisposable
{
    private readonly DirectoryInfo _traces = Directory.CreateTempSubdirectory("cis-package-traces-");

    public void Dispose() => _traces.Delete(recursive: true);

    [Fact]
    public void Counting_to_the_goal_fills_the_bar_and_turns_the_button_off()
    {
        using var tally = AppSession.Launch(TallyApp.Create());
        var count = tally.GetByRole(AccessibilityRole.Button, "Count");

        Expect(tally.GetByText("0 of 4")).ToBeVisible();
        count.Click();
        Expect(tally.GetByRole(AccessibilityRole.ProgressIndicator, "Done")).ToHaveValue(0.25);
        for (var i = 1; i < TallyApp.Goal; i++) count.Click();

        Expect(tally.GetByText("4 of 4")).ToBeVisible();
        Expect(count).ToBeDisabled();
        Expect(tally).ToHaveNoLayoutProblems();
    }

    [Fact]
    public void The_bar_half_way_looks_as_it_did()
    {
        using var tally = AppSession.Launch(TallyApp.Create());
        tally.GetByRole(AccessibilityRole.Button, "Count").Click();
        tally.GetByRole(AccessibilityRole.Button, "Count").Click();

        // The bar alone: no text in it, so it draws the same whatever fonts the machine has.
        Expect(tally.GetByRole(AccessibilityRole.ProgressIndicator, "Done")).ToMatchScreenshot("tally-half-way");
    }

    [Fact]
    public void A_failed_expectation_leaves_a_trace_to_look_at()
    {
        using var tally = AppSession.Launch(TallyApp.Create(), new AppSessionOptions { Trace = TraceMode.OnFailure, TraceDirectory = _traces.FullName });

        var failure = Assert.Throws<ExpectationException>(() => Expect(tally.GetByText("5 of 4")).ToBeVisible(TimeSpan.FromMilliseconds(100)));

        Assert.True(File.Exists(failure.TracePath));
        Assert.Contains("5 of 4", File.ReadAllText(failure.TracePath!), StringComparison.Ordinal);
    }

    [Theory]
    [AutomationScripts("Walks/*.cis-automate")]
    public void A_walk_runs_as_a_test(string script)
    {
        using var tally = AppSession.Launch(TallyApp.Create());

        var replies = tally.RunScript(script);

        Assert.All(replies, each => Assert.True(each.Reply.Ok));
    }
}
