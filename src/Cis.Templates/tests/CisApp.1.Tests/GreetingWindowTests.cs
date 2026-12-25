using Cis.Platform;
using Cis.UI.Testing;
using Cis.UI.Testing.Xunit;
using static Cis.UI.Testing.Expectations;

// Sessions are named after their tests, and a failed test's trace is attached to its results.
[assembly: CisSessions]

namespace CisApp._1.Tests;

/// <summary>
/// The app used as a person uses it, on a platform without windows: controls are found by what a screen reader reads,
/// and expectations wait until they hold.
/// </summary>
public sealed class GreetingWindowTests
{
    [Fact]
    public void The_greeting_follows_the_name_and_Clear_forgets_it()
    {
        using var app = AppSession.Launch(new App());
        var name = app.GetByLabel("Name");
        var clear = app.GetByRole(AccessibilityRole.Button, "Clear");
        Expect(app.GetByText("Hello!")).ToBeVisible();
        Expect(clear).ToBeDisabled();

        name.Fill("Ada");
        Expect(app.GetByText("Hello, Ada!")).ToBeVisible();

        clear.Click();
        Expect(app.GetByText("Hello!")).ToBeVisible();
        Expect(name).ToHaveValue("");
        Expect(app).ToHaveNoLayoutProblems();
    }
}
