using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;
using static Cis.UI.Testing.Expectations;

namespace Cis.UI.Tests;

/// <summary>The alerts the UI draws where the system has no message box (<see cref="IPlatform.HasAlerts"/> false, as on Linux).</summary>
public sealed class DrawnAlertTests
{
    private static readonly AlertOptions s_quit = new()
    {
        Title = "Quit while 2 books download?",
        Message = "The downloads stop, and start again next time.",
        Buttons = [new AlertButton("Quit"), new AlertButton("Cancel") { IsCancel = true }],
        SuppressionText = "Don't ask again",
    };

    private static AppSessionOptions Options() => new() { Platform = TestSystemFonts.With(new HeadlessOptions { HasAlerts = false }) };

    private static AppSession Open(string title = "Library") =>
        AppSession.Open(Window(title, size: new Size(420, 280), content: () => StackPanel(content: () =>
        {
            Button("Delete");
            TextBox(new Cis.Reactive.Signal<string>(""), placeholder: "Name");
        })), Options());

    [Fact]
    public void The_platform_says_it_has_no_message_box_and_refuses_one()
    {
        using var ui = Open();
        Assert.False(ui.Platform.HasAlerts);
        Assert.Throws<NotSupportedException>(() => { _ = ui.Platform.ShowAlertAsync(s_quit); });
        Assert.Throws<NotSupportedException>(() => { _ = ui.View.ShowAlertAsync(s_quit); });
    }

    [Fact]
    public async Task A_windows_alert_is_drawn_over_it_focused_on_its_default_and_answers_with_the_check_box()
    {
        using var ui = Open();
        var answer = ui.Window.ShowAlertAsync(s_quit);
        Assert.True(ui.Window.IsDialogUp);
        Assert.Null(ui.View.AlertRequest);
        Expect(ui.GetByRole(AccessibilityRole.Dialog, s_quit.Title)).ToBeVisible();
        Expect(ui.GetByRole(AccessibilityRole.Button, "Quit")).ToBeFocused();
        // Modal: the window's own content isn't there to use, and no other dialog comes up meanwhile.
        Expect(ui.GetByRole(AccessibilityRole.Button, "Delete")).ToHaveCount(0);
        Assert.Throws<InvalidOperationException>(() => { _ = ui.Window.ShowAlertAsync(s_quit); });
        Assert.Throws<InvalidOperationException>(() => { _ = ui.Window.OpenFilesAsync(new OpenFileOptions()); });
        Expect(ui).ToMatchScreenshot("drawn-alert");

        ui.GetByRole(AccessibilityRole.CheckBox, "Don't ask again").Click();
        ui.GetByRole(AccessibilityRole.Button, "Quit").Focus();
        ui.Press(Key.Enter);
        Assert.Equal(new AlertResult(0, true), ui.WaitFor(answer));
        Assert.False(ui.Window.IsDialogUp);
        Expect(ui.GetByRole(AccessibilityRole.Button, "Delete")).ToBeVisible();
    }

    [Fact]
    public async Task Escape_presses_the_cancel_button_and_a_closed_window_answers_none()
    {
        using var ui = Open();
        var cancelled = ui.Window.ShowAlertAsync(s_quit);
        ui.Press(Key.Escape);
        ui.Platform.RunUntil(cancelled);
        Assert.Equal(new AlertResult(1, false), await cancelled);

        var closed = ui.Window.ShowAlertAsync(s_quit);
        ui.Window.Close();
        ui.Platform.RunUntil(closed);
        Assert.Equal(new AlertResult(-1, false), await closed);
    }

    [Fact]
    public async Task Without_a_cancel_button_Escape_does_nothing_and_each_button_answers_its_index()
    {
        using var ui = Open();
        var options = new AlertOptions { Title = "Save changes?", Buttons = [new AlertButton("Save"), new AlertButton("Don't Save"), new AlertButton("Review")] };
        var answer = ui.Window.ShowAlertAsync(options);
        // Read from the default, the others come in their order: Review, Don't Save, then (after the gap) Save.
        Expect(ui.GetByRole(AccessibilityRole.Button)).ToHaveLabels("Review", "Don't Save", "Save");
        ui.Press(Key.Escape);
        ui.Frames();
        Assert.True(ui.Window.IsDialogUp);
        ui.GetByRole(AccessibilityRole.Button, "Review").Click();
        ui.Platform.RunUntil(answer);
        Assert.Equal(new AlertResult(2, false), await answer);

        answer = ui.Window.ShowAlertAsync(options);
        ui.Press(Key.Enter);
        ui.Platform.RunUntil(answer);
        Assert.Equal(0, (await answer).Button);
    }

    [Fact]
    public async Task Return_never_presses_a_default_that_destroys_something()
    {
        using var ui = Open();
        var withCancel = new AlertOptions { Title = "Delete “Groceries”?", Buttons = [new AlertButton("Delete") { IsDestructive = true }, new AlertButton("Cancel") { IsCancel = true }] };
        var answer = ui.Window.ShowAlertAsync(withCancel);
        Expect(ui.GetByRole(AccessibilityRole.Button, "Cancel")).ToBeFocused();
        ui.Press(Key.Enter);
        ui.Platform.RunUntil(answer);
        Assert.Equal(1, (await answer).Button);

        var alone = new AlertOptions { Title = "Erase the disk?", Buttons = [new AlertButton("Erase") { IsDestructive = true }, new AlertButton("Keep")] };
        answer = ui.Window.ShowAlertAsync(alone);
        Expect(ui.GetByRole(AccessibilityRole.Button, "Keep")).ToBeFocused();
        ui.GetByRole(AccessibilityRole.Button, "Erase").Focus();
        Assert.True(ui.Window.IsDialogUp);
        // Focus on the destroying button: Return presses that button, as the user aimed it; nothing else presses it.
        ui.Press(Key.Escape);
        ui.Frames();
        Assert.True(ui.Window.IsDialogUp);
        ui.GetByRole(AccessibilityRole.Button, "Keep").Click();
        ui.Platform.RunUntil(answer);
        Assert.Equal(1, (await answer).Button);
    }

    [Fact]
    public async Task An_alert_whose_default_is_its_cancel_button_answers_it_to_both_keys()
    {
        using var ui = Open();
        var options = new AlertOptions { Title = "The book can't be opened.", Buttons = [new AlertButton("OK") { IsCancel = true }] };
        var answer = ui.Window.ShowAlertAsync(options);
        Expect(ui.GetByRole(AccessibilityRole.Button)).ToHaveLabels("OK");
        ui.Press(Key.Enter);
        ui.Platform.RunUntil(answer);
        Assert.Equal(0, (await answer).Button);
        answer = ui.Window.ShowAlertAsync(options);
        ui.Press(Key.Escape);
        ui.Platform.RunUntil(answer);
        Assert.Equal(0, (await answer).Button);
    }

    [Fact]
    public void The_apps_alert_is_drawn_in_its_window_with_the_keyboard_and_the_others_wait()
    {
        var app = new Application(() => Window("First", size: new Size(420, 280), content: () => Button("Open")));
        using var ui = AppSession.Launch(app, Options());
        var first = ui.Window;
        var second = Window("Second", size: new Size(420, 280), content: () => Button("Elsewhere"));
        second.Open(app);
        ui.SwitchTo(second);
        Assert.True(second.HasFocus);

        var answer = app.ShowAlertAsync(s_quit);
        Assert.Throws<InvalidOperationException>(() => { _ = app.ShowAlertAsync(s_quit); });
        Assert.True(second.IsDialogUp);
        Assert.False(first.IsDialogUp);
        // The other window's content is seen but not there to use until it is answered.
        Assert.True(first.Content!.IsInert);
        Expect(ui.GetByRole(AccessibilityRole.Dialog, s_quit.Title)).ToBeVisible();

        ui.Press(Key.Escape);
        Assert.Equal(new AlertResult(1, false), ui.WaitFor(answer));
        Assert.False(first.Content!.IsInert);
        Assert.False(second.IsDialogUp);

        // The window it is drawn in closing answers none.
        answer = app.ShowAlertAsync(s_quit);
        second.Close();
        Assert.Equal(-1, ui.WaitFor(answer).Button);
        Assert.False(first.Content!.IsInert);
    }
}
