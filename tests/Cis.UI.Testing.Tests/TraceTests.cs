using Cis.Platform;
using static Cis.UI.Testing.Expectations;

namespace Cis.UI.Testing.Tests;

/// <summary>Traces: each step and the window after it, written as a page when a test fails (or always, if asked).</summary>
public sealed class TraceTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-trace-tests-");

    public void Dispose() => _folder.Delete(recursive: true);

    private AppSessionOptions Options(TraceMode trace) => Apps.Options(trace, _folder.FullName) with { Name = "counter" };

    private string[] Traces() => Directory.GetDirectories(_folder.FullName);

    [Fact]
    public void A_failed_expectation_writes_the_trace_and_names_it()
    {
        using var ui = AppSession.Open(Apps.Counter(), Options(TraceMode.OnFailure));
        ui.GetByRole(AccessibilityRole.Button, "Add").Click();

        var failure = Assert.Throws<ExpectationException>(() => Expect(ui.GetByText("5")).ToBeVisible(TimeSpan.FromMilliseconds(100)));

        var path = Assert.IsType<string>(failure.TracePath);
        Assert.EndsWith($"\nTrace: {path}", failure.Message, StringComparison.Ordinal);
        Assert.Equal(path, ui.TracePath);
        Assert.True(ui.HasFailed);
        Assert.True(File.Exists(path));
        var folder = Path.GetDirectoryName(path)!;
        Assert.Equal(_folder.FullName, Path.GetDirectoryName(folder));
        Assert.StartsWith("counter-", Path.GetFileName(folder), StringComparison.Ordinal);

        var html = File.ReadAllText(path);
        Assert.Contains("Open the window", html, StringComparison.Ordinal);
        Assert.Contains("Click read as &quot;Add&quot; with role Button", html, StringComparison.Ordinal);
        Assert.Contains("<section class=\"failed\">", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"failure\">", html, StringComparison.Ordinal);
        Assert.Contains("Accessibility tree", html, StringComparison.Ordinal);
        // A screenshot after each of the three steps, each shown on the page.
        var shots = Directory.GetFiles(folder, "step-*.png");
        Assert.Equal(3, shots.Length);
        foreach (var shot in shots) Assert.Contains(Path.GetFileName(shot), html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_session_that_passes_writes_no_trace_unless_it_traces_always()
    {
        using (var passing = AppSession.Open(Apps.Counter(), Options(TraceMode.OnFailure)))
        {
            passing.GetByRole(AccessibilityRole.Button, "Add").Click();
        }
        Assert.Empty(Traces());

        var always = AppSession.Open(Apps.Counter(), Options(TraceMode.Always));
        always.GetByRole(AccessibilityRole.Button, "Add").Click();
        always.Dispose();

        var path = Assert.IsType<string>(always.TracePath);
        Assert.Single(Traces());
        Assert.DoesNotContain("<div class=\"failure\">", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Off_records_nothing_and_a_failure_names_no_trace()
    {
        using var ui = AppSession.Open(Apps.Counter(), Options(TraceMode.Off));

        var failure = Assert.Throws<ExpectationException>(() => Expect(ui.GetByText("5")).ToBeVisible(TimeSpan.FromMilliseconds(100)));

        Assert.Null(failure.TracePath);
        Assert.DoesNotContain("Trace:", failure.Message, StringComparison.Ordinal);
        Assert.Null(ui.WriteTrace());
        Assert.Empty(Traces());
    }

    [Fact]
    public void A_session_that_doesnt_check_its_frames_records_no_trace_unless_told_to()
    {
        // Recording reads the accessibility tree, which a session measuring the window's own work mustn't make it build.
        var options = Apps.Options() with { Trace = null, TraceDirectory = _folder.FullName, CheckFrames = false };
        using var ui = AppSession.Open(Apps.Counter(), options);

        var failure = Assert.Throws<ExpectationException>(() => Expect(ui.GetByText("5")).ToBeVisible(TimeSpan.FromMilliseconds(100)));

        Assert.Null(failure.TracePath);
        Assert.Empty(Traces());
    }

    [Fact]
    public void Only_the_last_steps_keep_their_screenshots()
    {
        var ui = AppSession.Open(Apps.Counter(), Options(TraceMode.Always) with { TraceScreenshots = 2 });
        for (var i = 0; i < 4; i++) ui.GetByRole(AccessibilityRole.Button, "Add").Click();
        ui.Dispose();

        var folder = Path.GetDirectoryName(ui.TracePath)!;
        Assert.Equal(["step-004.png", "step-005.png"], Directory.GetFiles(folder, "step-*.png").Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Contains("<span class=\"n\">5</span>", File.ReadAllText(ui.TracePath!), StringComparison.Ordinal);
    }

    [Fact]
    public void A_failure_the_session_didnt_see_is_written_once_it_is_told()
    {
        var ui = AppSession.Open(Apps.Counter(), Options(TraceMode.OnFailure));
        ui.GetByRole(AccessibilityRole.Button, "Add").Click();
        ui.MarkFailed("The count was wrong.");
        ui.Dispose();

        Assert.True(ui.HasFailed);
        Assert.Contains("The count was wrong.", File.ReadAllText(Assert.IsType<string>(ui.TracePath)), StringComparison.Ordinal);
    }
}
