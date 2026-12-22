using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;
using static Cis.UI.Testing.Expectations;

namespace Cis.UI.Tests;

/// <summary>
/// The color and font panels the UI draws where the system has none (<see cref="IPlatform.ColorPanel"/> and
/// <see cref="IPlatform.FontPanel"/> null, as on Windows and Linux), kept to the system panels' contract.
/// </summary>
public sealed class DrawnPanelTests
{
    private static AppSessionOptions Options() =>
        new() { Platform = TestSystemFonts.With(new HeadlessOptions { HasSystemPanels = false }, TestSystemFonts.SansWeights) };

    private static void Document()
    {
        Button("Accent");
        TextBox(new Signal<string>(""), placeholder: "Title");
    }

    private static AppSession Launch(out Application app, Func<ColorScheme, Theme>? theme = null)
    {
        app = new Application(() => theme is null
            ? Window("Document", size: new Size(420, 280), content: () => StackPanel(content: Document))
            : Window("Document", size: new Size(420, 280), theme: theme, content: () => StackPanel(content: Document)));
        return AppSession.Launch(app, Options());
    }

    private static Window Panel(AppSession ui, string title) => Assert.Single(ui.Windows, w => w.Title == title);

    [Fact]
    public void Where_the_system_has_no_panels_the_app_draws_them_after_launch()
    {
        var app = new Application();
        Assert.False(app.HasColorPanel);
        Assert.False(app.ShowColorPanel(new Signal<Color>(Colors.Black)));
        using var ui = Launch(out app);
        Assert.Null(ui.Platform.ColorPanel);
        Assert.Null(ui.Platform.FontPanel);
        Assert.True(app.HasColorPanel);
        Assert.True(app.HasFontPanel);
        // Closing them while none is open does nothing.
        app.CloseColorPanel();
        app.CloseFontPanel();
        Assert.Single(ui.Windows);
    }

    [Fact]
    public void The_color_panel_is_a_tool_window_of_the_window_with_the_keyboard_telling_each_pick_until_shown_for_another()
    {
        using var ui = Launch(out var app);
        var document = ui.Window;
        var accent = new Signal<Color>(Color.FromRgb(0x1E, 0x90, 0x8C));
        var highlight = new Signal<Color>(Color.FromRgb(0xFF, 0xD6, 0x0A).WithAlpha(0.5f));
        var closed = new List<string>();

        Assert.True(app.ShowColorPanel(accent, closed: () => closed.Add("accent")));
        var panel = Panel(ui, "Colors");
        Assert.Equal(WindowKind.Utility, panel.Kind);
        Assert.Same(document, panel.Owner);
        Assert.Equal(WindowAbilities.Close, panel.Abilities);
        // The document keeps the keyboard.
        Assert.True(document.HasFocus);
        Assert.False(panel.HasFocus);

        // The user goes to it (after the work the panel posted as it opened).
        ui.Frames();
        ui.SwitchTo(panel);
        Expect(ui.GetByRole(AccessibilityRole.TextField, "Hex")).ToHaveValue("#1E908C");
        // Without opacity to pick, there is no slider for it.
        Expect(ui.GetByRole(AccessibilityRole.Slider, "Opacity")).Not.ToBeVisible();
        ui.GetByRole(AccessibilityRole.TextField, "Hex").Fill("#FF8800");
        ui.Press(Key.Enter);
        Assert.Equal(Color.FromRgb(0xFF, 0x88, 0), accent.Value);
        ui.GetByRole(AccessibilityRole.Slider, "Hue").Click();
        Assert.Equal(180, ColorPicker.ToHsv(accent.Value).H, 3f);
        Assert.Empty(closed);

        // Shown for another: the same window, on its color, with opacity; the first caller hears it closed once.
        Assert.True(app.ShowColorPanel(highlight, showsAlpha: true, closed: () => closed.Add("highlight")));
        Assert.Same(panel, Panel(ui, "Colors"));
        Assert.Equal(["accent"], closed);
        ui.Frames();
        Expect(ui.GetByRole(AccessibilityRole.TextField, "Hex")).ToHaveValue("#FFD60A80");
        var before = accent.Value;
        ui.GetByRole(AccessibilityRole.Slider, "Opacity").Perform(AccessibilityActions.Increment);
        Assert.Equal(before, accent.Value);
        Assert.Equal(0.51f, highlight.Value.A, 0.001f);

        // Closed by the app: the second caller hears it, once.
        app.CloseColorPanel();
        ui.Platform.RunPending();
        Assert.False(panel.IsOpen);
        Assert.Equal(["accent", "highlight"], closed);
        app.CloseColorPanel();
        Assert.Equal(["accent", "highlight"], closed);
    }

    [Fact]
    public void Showing_it_turns_it_to_the_color_without_telling_and_without_opacity_it_shows_the_color_opaque()
    {
        using var ui = Launch(out var app);
        var picks = new List<Color>();
        Assert.True(app.ShowColorPanel(Color.FromRgb(10, 20, 30).WithAlpha(0.4f), picks.Add));
        ui.Frames();
        ui.SwitchTo(Panel(ui, "Colors"));
        Expect(ui.GetByRole(AccessibilityRole.TextField, "Hex")).ToHaveValue("#0A141E");
        Assert.True(app.ShowColorPanel(Colors.White, picks.Add));
        ui.Frames();
        Expect(ui.GetByRole(AccessibilityRole.TextField, "Hex")).ToHaveValue("#FFFFFF");
        Assert.Empty(picks);
    }

    [Fact]
    public void The_user_closing_the_panel_tells_its_caller_once_and_showing_it_again_opens_a_new_one()
    {
        using var ui = Launch(out var app);
        var closed = 0;
        var font = new Signal<FontChoice>(new FontChoice("Noto Sans", 400, false, 13));
        Assert.True(app.ShowFontPanel(font, closed: () => closed++));
        var panel = Panel(ui, "Fonts");
        Assert.Equal(WindowKind.Utility, panel.Kind);

        // The user closes it with its button.
        ((HeadlessView)panel.View!).RequestClose();
        ui.Platform.RunPending();
        Assert.False(panel.IsOpen);
        Assert.Equal(1, closed);
        app.CloseFontPanel();
        Assert.Equal(1, closed);

        Assert.True(app.ShowFontPanel(font, closed: () => closed++));
        var again = Panel(ui, "Fonts");
        Assert.NotSame(panel, again);
        Assert.True(again.IsOpen);
        // The window it belongs to closing closes it too.
        ui.Window.Close();
        ui.Platform.RunPending();
        Assert.False(again.IsOpen);
        Assert.Equal(2, closed);
    }

    [Fact]
    public void The_font_panel_tells_each_font_picked_from_the_apps_installed_ones()
    {
        using var ui = Launch(out var app);
        var font = new Signal<FontChoice>(new FontChoice("Noto Sans", 400, false, 13));
        var picks = new List<FontChoice>();
        Assert.True(app.ShowFontPanel(font.Peek(), f =>
        {
            picks.Add(f);
            font.Value = f;
        }));
        ui.Frames();
        ui.SwitchTo(Panel(ui, "Fonts"));
        ui.WaitUntil(() => ColorPickerTests.Find<FontPicker>(ui.Window).ShownFamilies.Count > 0);
        Expect(ui.GetByRole(AccessibilityRole.PopUpButton, "Style")).ToHaveValue("Regular");
        ui.GetByRole(AccessibilityRole.TextField, "Size").Fill("20");
        ui.Press(Key.Enter);
        Assert.Equal(new FontChoice("Noto Sans", 400, false, 20), font.Value);
        ui.GetByText("Noto Sans Arabic").Click();
        Assert.Equal("Noto Sans Arabic", font.Value.Family);
        Assert.Equal(2, picks.Count);

        // Shown on another font: it turns to it, telling nothing.
        Assert.True(app.ShowFontPanel(new FontChoice("Noto Sans", 700, false, 30), picks.Add));
        ui.Frames();
        Expect(ui.GetByRole(AccessibilityRole.PopUpButton, "Style")).ToHaveValue("Bold");
        Expect(ui.GetByRole(AccessibilityRole.TextField, "Size")).ToHaveValue("30.0");
        Assert.Equal(2, picks.Count);
    }

    [Fact]
    public void Where_the_system_gives_the_new_panel_the_keyboard_as_it_opens_the_window_that_had_it_gets_it_back()
    {
        using var ui = Launch(out var app);
        var document = ui.Window;
        Assert.True(document.HasFocus);
        Assert.True(app.ShowColorPanel(new Signal<Color>(Colors.Black)));
        var panel = Panel(ui, "Colors");
        var view = (HeadlessView)panel.View!;
        // As Windows activates a window it shows, in what it posts as it opens.
        ((HeadlessView)document.View!).SetFocus(false);
        view.SetFocus(true);
        ui.Platform.RunPending();
        Assert.True(document.HasFocus);
        Assert.False(panel.HasFocus);

        // Taken later (the user pressing the panel), the panel keeps it.
        ((HeadlessView)document.View!).SetFocus(false);
        view.SetFocus(true);
        ui.Platform.RunPending();
        Assert.True(panel.HasFocus);
        Assert.False(document.HasFocus);
    }

    [Fact]
    public void The_panel_takes_its_windows_theme_and_follows_it()
    {
        var dark = new Signal<bool>(false);
        using var ui = Launch(out var app, _ => dark.Value ? Theme.Dark : Theme.Light);
        Assert.True(app.ShowColorPanel(new Signal<Color>(Colors.Black)));
        var panel = Panel(ui, "Colors");
        Assert.Same(Theme.Light, panel.Theme);
        dark.Value = true;
        ui.Frames();
        Assert.Same(Theme.Dark, panel.Theme);
    }
}
