using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>The system's alert and its color and font panels, through the app and its windows, played by the headless platform.</summary>
public sealed class SystemDialogTests
{
    private static readonly AlertOptions s_quit = new()
    {
        Title = "Quit while 2 books download?",
        Buttons = [new AlertButton("Quit"), new AlertButton("Cancel") { IsCancel = true }],
        SuppressionText = "Don't ask again",
    };

    [Fact]
    public void Before_launch_there_is_no_alert_and_no_panel()
    {
        var app = new Application();
        Assert.Throws<InvalidOperationException>(() => { _ = app.ShowAlertAsync(s_quit); });
        Assert.False(app.HasColorPanel);
        Assert.False(app.HasFontPanel);
        Assert.False(app.ShowColorPanel(new Signal<Color>(new Color(1, 0, 0))));
        Assert.False(app.ShowFontPanel(new Signal<FontChoice>(new FontChoice("Georgia", 400, false, 13))));
        app.CloseColorPanel();
        app.CloseFontPanel();
        Assert.Throws<InvalidOperationException>(() => { _ = Window("Not open", content: () => { }).ShowAlertAsync(s_quit); });
    }

    [Fact]
    public async Task A_windows_alert_keeps_input_from_it_until_answered_and_answers_no_button_when_it_closes()
    {
        using var ui = new UIHarness(Window("Alert", size: new Size(300, 200), content: () => Button("Delete")));
        var window = ui.Window;
        var answer = window.ShowAlertAsync(s_quit);
        Assert.Same(s_quit, ui.View.AlertRequest);
        Assert.Throws<InvalidOperationException>(() => ui.Press(Key.Space));

        ui.View.AnswerAlert(0, suppressed: true);
        ui.Platform.RunUntil(answer);
        Assert.Equal(new AlertResult(0, true), await answer);

        var closed = window.ShowAlertAsync(s_quit);
        window.Close();
        ui.Platform.RunUntil(closed);
        Assert.Equal(-1, (await closed).Button);
    }

    [Fact]
    public async Task The_apps_alert_is_the_platforms()
    {
        var app = new Application(() => Window("Downloads", size: new Size(300, 200), content: () => Label("2 books")));
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
        platform.Launch(app);
        var answer = app.ShowAlertAsync(s_quit);
        Assert.Same(s_quit, platform.AlertRequest);
        platform.CancelAlert();
        platform.RunUntil(answer);
        Assert.Equal(new AlertResult(1, false), await answer);
    }

    [Fact]
    public void The_color_panel_sets_the_signal_it_was_shown_for_until_shown_for_another()
    {
        var app = new Application(() => Window("Colors", size: new Size(300, 200), content: () => Label("Accent")));
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
        platform.Launch(app);
        Assert.True(app.HasColorPanel);
        var accent = new Signal<Color>(new Color(0, 0.4f, 1));
        var highlight = new Signal<Color>(new Color(1, 0.9f, 0.3f, 0.5f));
        var closed = new List<string>();

        Assert.True(app.ShowColorPanel(accent, closed: () => closed.Add("accent")));
        Assert.Equal(accent.Peek(), platform.ColorPanel!.Value);
        platform.ColorPanel.Pick(new Color(0.8f, 0.1f, 0.4f));
        Assert.Equal(new Color(0.8f, 0.1f, 0.4f), accent.Peek());

        Assert.True(app.ShowColorPanel(highlight, showsAlpha: true, closed: () => closed.Add("highlight")));
        Assert.Equal(["accent"], closed);
        platform.ColorPanel.Pick(new Color(0.2f, 0.9f, 0.3f, 0.4f));
        Assert.Equal(new Color(0.8f, 0.1f, 0.4f), accent.Peek());
        Assert.Equal(new Color(0.2f, 0.9f, 0.3f, 0.4f), highlight.Peek());
        app.CloseColorPanel();
        Assert.Equal(["accent", "highlight"], closed);
        Assert.False(platform.ColorPanel.IsOpen);
    }

    [Fact]
    public void The_font_panel_sets_the_signal_and_where_the_system_has_none_the_app_draws_its_own()
    {
        var app = new Application(() => Window("Fonts", size: new Size(300, 200), content: () => Label("Body")));
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
        platform.Launch(app);
        var body = new Signal<FontChoice>(new FontChoice("Georgia", 400, false, 17));
        Assert.True(app.ShowFontPanel(body));
        platform.FontPanel!.Pick(new FontChoice("Avenir Next", 500, false, 17));
        Assert.Equal(new FontChoice("Avenir Next", 500, false, 17), body.Peek());
        app.CloseFontPanel();
        Assert.False(platform.FontPanel.IsOpen);

        var bare = new Application(() => Window("Fonts", size: new Size(300, 200), content: () => Label("Body")));
        var drawing = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions { HasSystemPanels = false }));
        drawing.Launch(bare);
        Assert.True(bare.HasColorPanel);
        Assert.True(bare.HasFontPanel);
        Assert.True(bare.ShowFontPanel(body));
        Assert.Contains(bare.Windows, w => w is { Title: "Fonts", Kind: WindowKind.Utility, IsOpen: true });
        bare.CloseFontPanel();
        drawing.RunPending();
        Assert.DoesNotContain(bare.Windows, w => w.Kind == WindowKind.Utility);
    }
}
