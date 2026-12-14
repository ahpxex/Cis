using Cis.Platform;
using static Cis.UI.Markup;
using static Cis.UI.Testing.Expectations;

namespace Cis.UI.Testing.Tests;

/// <summary>An app's second window: waited for by its title, worked from then on, and the first worked again.</summary>
public sealed class WindowsTests
{
    private sealed class TwoWindows() : Application(app => Window("Main", size: new Size(240, 140), content: () =>
        StackPanel(padding: 12, content: () =>
            Button("Open", onClick: () => Window("Second", size: new Size(200, 120), content: () =>
                StackPanel(padding: 12, content: () => Label("In the second"))).Open(app)))));

    [Fact]
    public void A_window_the_app_opens_is_waited_for_by_its_title_and_worked_from_then_on()
    {
        using var ui = AppSession.Launch(new TwoWindows(), Apps.Options());
        var main = ui.Window;

        ui.GetByRole(AccessibilityRole.Button, "Open").Click();
        var second = ui.SwitchTo("Second");

        Assert.Same(second, ui.Window);
        Assert.Equal(2, ui.Windows.Count);
        Expect(ui.GetByText("In the second")).ToBeVisible();
        Expect(ui.GetByRole(AccessibilityRole.Button, "Open")).ToHaveCount(0);

        ui.SwitchTo(main);
        Expect(ui.GetByRole(AccessibilityRole.Button, "Open")).ToBeVisible();
        var failure = Assert.Throws<ExpectationException>(() => ui.SwitchTo("Third", timeout: TimeSpan.FromMilliseconds(100)));
        Assert.Contains("Third", failure.Message, StringComparison.Ordinal);
    }
}
