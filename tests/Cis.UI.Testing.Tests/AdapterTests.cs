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
    public void A_name_given_is_kept()
    {
        using var ui = AppSession.Open(Apps.Counter(), Apps.Options() with { Name = "mine" });

        Assert.Equal("mine", ui.Options.Name);
    }
}
