namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    private static readonly AlertOptions s_deleteList = new()
    {
        Title = "Delete “Groceries”?",
        Message = "Its 12 reminders are deleted with it.",
        Buttons = [new AlertButton("Delete") { IsDestructive = true }, new AlertButton("Cancel") { IsCancel = true }],
        Style = AlertStyle.Warning,
        SuppressionText = "Don't ask again",
    };

    [Fact]
    public void A_views_alert_is_one_of_its_dialogs_and_answers_with_the_button_and_the_check_box()
    {
        var platform = new HeadlessPlatform();
        var app = new RecordingApplication();
        platform.Launch(app);
        var view = platform.Views[0];
        view.SetFocus(true);
        Assert.True(view.IsFocused);

        var answer = view.ShowAlertAsync(s_deleteList);
        Assert.Same(s_deleteList, view.AlertRequest);
        Assert.True(view.IsDialogUp);
        Assert.False(view.IsFocused);
        Assert.Throws<InvalidOperationException>(() => { _ = view.OpenFilesAsync(new OpenFileOptions()); });
        Assert.Throws<InvalidOperationException>(() => view.AnswerFolder("/"));
        Assert.Throws<InvalidOperationException>(() => view.AnswerAlert(2));
        view.AnswerAlert(0, suppressed: true);
        Assert.Null(view.AlertRequest);
        Assert.True(view.IsFocused);
        platform.RunPending();
        Assert.Equal(new AlertResult(0, true), Completed(answer));

        // Escape is its cancel button; without one, it can't be cancelled.
        var cancelled = view.ShowAlertAsync(s_deleteList);
        view.CancelDialog();
        platform.RunPending();
        Assert.Equal(new AlertResult(1, false), Completed(cancelled));
        _ = view.ShowAlertAsync(new AlertOptions { Title = "Saved." });
        Assert.Throws<InvalidOperationException>(view.CancelDialog);
        Assert.Throws<InvalidOperationException>(() => view.AnswerAlert(0, suppressed: true));
        view.AnswerAlert(0);

        // Closing the view with one up answers no button.
        var closed = view.ShowAlertAsync(s_deleteList);
        view.Dispose();
        platform.RunPending();
        Assert.Equal(new AlertResult(-1, false), Completed(closed));
    }

    [Fact]
    public void An_alert_must_say_something_and_have_a_button_and_one_cancel_at_most()
    {
        var platform = new HeadlessPlatform();
        platform.Launch(new RecordingApplication());
        var view = platform.Views[0];
        Assert.Throws<ArgumentException>(() => { _ = view.ShowAlertAsync(new AlertOptions { Title = " " }); });
        Assert.Throws<ArgumentException>(() => { _ = view.ShowAlertAsync(new AlertOptions { Title = "Hi", Buttons = [] }); });
        Assert.Throws<ArgumentException>(() => { _ = view.ShowAlertAsync(new AlertOptions { Title = "Hi", Buttons = [new AlertButton("")] }); });
        Assert.Throws<ArgumentException>(() =>
        {
            _ = view.ShowAlertAsync(new AlertOptions { Title = "Hi", Buttons = [new AlertButton("No") { IsCancel = true }, new AlertButton("Cancel") { IsCancel = true }] });
        });
        Assert.False(view.IsDialogUp);
    }

    [Fact]
    public void The_apps_alert_takes_the_keyboard_and_input_from_every_view_until_answered()
    {
        var platform = new HeadlessPlatform();
        var app = new RecordingApplication { ViewCount = 2 };
        platform.Launch(app);
        platform.Views[1].SetFocus(true);
        var answer = platform.ShowAlertAsync(s_deleteList);
        Assert.Same(s_deleteList, platform.AlertRequest);
        Assert.All(platform.Views, v => Assert.False(v.IsFocused));
        Assert.Throws<InvalidOperationException>(() => ((IViewInput)platform.Views[0]).SendKey(KeyEventKind.Down, Key.A, KeyModifiers.None));
        Assert.Throws<InvalidOperationException>(() => { _ = platform.ShowAlertAsync(s_deleteList); });

        platform.CancelAlert();
        Assert.Null(platform.AlertRequest);
        platform.RunPending();
        Assert.Equal(new AlertResult(1, false), Completed(answer));
        Assert.True(platform.Views[1].IsFocused);
    }

    [Fact]
    public void The_color_panel_tells_each_color_picked_to_whoever_showed_it_last()
    {
        var platform = new HeadlessPlatform();
        platform.Launch(new RecordingApplication { ViewCount = 0 });
        var panel = platform.ColorPanel!;
        var heard = new List<string>();
        panel.Show(new Color(1, 0, 0, 0.5f), showsAlpha: false, c => heard.Add($"a {c}"), () => heard.Add("a closed"));
        Assert.True(panel.IsOpen);
        // Without opacity offered, the color is opaque.
        Assert.Equal(new Color(1, 0, 0), panel.Value);
        panel.Pick(new Color(0, 1, 0, 0.25f));
        Assert.Equal([$"a {new Color(0, 1, 0)}"], heard);

        // Shown for another: the first hears it is no longer its own, the second hears what is picked after.
        panel.Show(new Color(0, 0, 1, 0.5f), showsAlpha: true, c => heard.Add($"b {c}"), () => heard.Add("b closed"));
        panel.Pick(new Color(0, 0, 1, 0.75f));
        panel.Close();
        panel.Close();
        Assert.Equal([$"a {new Color(0, 1, 0)}", "a closed", $"b {new Color(0, 0, 1, 0.75f)}", "b closed"], heard);
        Assert.Throws<InvalidOperationException>(() => panel.Pick(new Color(0, 0, 0)));
        Assert.Null(new HeadlessPlatform(new HeadlessOptions { HasSystemPanels = false }).ColorPanel);
    }

    [Fact]
    public void The_font_panel_tells_each_font_picked()
    {
        var platform = new HeadlessPlatform();
        platform.Launch(new RecordingApplication { ViewCount = 0 });
        var panel = platform.FontPanel!;
        var picked = new List<FontChoice>();
        panel.Show(new FontChoice("Georgia", 400, false, 17), picked.Add);
        Assert.Equal(new FontChoice("Georgia", 400, false, 17), panel.Value);
        panel.Pick(new FontChoice("Avenir Next", 600, true, 19));
        Assert.Equal([new FontChoice("Avenir Next", 600, true, 19)], picked);
        panel.Close();
        Assert.False(panel.IsOpen);
        Assert.Null(new HeadlessPlatform(new HeadlessOptions { HasSystemPanels = false }).FontPanel);
    }

    [Fact]
    public void The_about_panel_shows_what_the_app_said_as_it_opened()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { Identity = new AppIdentity("Notes", "1.2", "com.example.notes") });
        Assert.Equal("Notes", ((IPlatform)platform).Identity.Name);
        var panel = platform.AboutPanel!;
        Assert.Null(panel.Shown);
        Assert.Throws<ArgumentException>(() => new AboutInfo { Website = new Uri("/app", UriKind.Relative) });
        var info = new AboutInfo { Copyright = "© 2026 Example", Website = new Uri("https://example.com/notes/") };
        Assert.Equal("example.com/notes", info.WebsiteText);
        Assert.Equal("", new AboutInfo().WebsiteText);
        panel.Info = info;
        panel.Show();
        Assert.Same(info, panel.Shown);
        panel.Close();
        Assert.Null(panel.Shown);
        Assert.Null(new HeadlessPlatform(new HeadlessOptions { HasSystemPanels = false }).AboutPanel);
    }
}
