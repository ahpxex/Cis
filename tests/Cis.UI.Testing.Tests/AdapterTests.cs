using Cis.UI.Testing.Xunit;

[assembly: CisSessions]

namespace Cis.UI.Testing.Tests;

/// <summary>The xunit adapter: each session a test makes is named after the test and kept for after it, to write its trace if it fails.</summary>
public sealed class AdapterTests
{
    [Fact]
    public void A_session_is_named_after_its_test_and_kept_in_the_tests_context()
    {
        using var ui = AppSession.Open(Apps.Counter(), Apps.Options());

        Assert.Equal(TestContext.Current.Test!.TestDisplayName, ui.Options.Name);
        // Kept under the test's own key: one storage serves every test of the run, some at the same time.
        Assert.True(TestContext.Current.KeyValueStorage.TryGetValue(CisSessionsAttribute.SessionsKey(TestContext.Current.Test.UniqueID), out var kept));
        Assert.Same(ui, Assert.Single(Assert.IsType<List<AppSession>>(kept)));
    }

    [Fact]
    public void After_a_failed_test_each_session_writes_its_trace_naming_why_and_hands_it_over()
    {
        var folder = Directory.CreateTempSubdirectory("cis-adapter-tests-");
        try
        {
            var options = Apps.Options(TraceMode.OnFailure, folder.FullName);
            // Both ended inside the test, before it was known to fail, as a using's sessions do.
            var first = AppSession.Open(Apps.Counter(), options with { Name = "first" });
            first.GetByRole(Cis.Platform.AccessibilityRole.Button, "Add").Click();
            first.Dispose();
            var second = AppSession.Open(Apps.Counter(), options with { Name = "second" });
            second.Dispose();
            Assert.Null(first.TracePath);
            var attached = new List<(string Name, string Path)>();

            CisSessionsAttribute.Finish([first, second], "The test failed: Assert.Equal() Failure", (name, path) => attached.Add((name, path)));

            Assert.Equal(["cis-trace", "cis-trace-2"], attached.Select(each => each.Name));
            Assert.Equal([first.TracePath, second.TracePath], attached.Select(each => each.Path));
            Assert.True(first.HasFailed);
            var html = File.ReadAllText(first.TracePath!);
            Assert.Contains("The test failed: Assert.Equal() Failure", html, StringComparison.Ordinal);
            Assert.Contains("Click read as &quot;Add&quot; with role Button", html, StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void After_a_passed_test_only_a_trace_written_anyway_is_handed_over()
    {
        var folder = Directory.CreateTempSubdirectory("cis-adapter-tests-");
        try
        {
            var quiet = AppSession.Open(Apps.Counter(), Apps.Options(TraceMode.OnFailure, folder.FullName));
            quiet.Dispose();
            var always = AppSession.Open(Apps.Counter(), Apps.Options(TraceMode.Always, folder.FullName));
            always.Dispose();
            var attached = new List<string>();

            CisSessionsAttribute.Finish([quiet, always], failure: null, (name, _) => attached.Add(name));

            Assert.Equal(["cis-trace-2"], attached);
            Assert.False(quiet.HasFailed);
            Assert.Null(quiet.TracePath);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_name_given_is_kept()
    {
        using var ui = AppSession.Open(Apps.Counter(), Apps.Options() with { Name = "mine" });

        Assert.Equal("mine", ui.Options.Name);
    }
}
