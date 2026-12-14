using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>How a theme set on an element themes its subtree, alongside the window's.</summary>
public class ThemeTests
{
    private static readonly Theme s_large = Theme.Light with { FontSize = Theme.Light.FontSize * 2, ControlPadding = new Thickness(30, 10) };

    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void Its_text_colors_read_on_the_background_the_surface_and_the_muted_surface(ColorScheme scheme)
    {
        var theme = Theme.For(scheme);
        var texts = new[]
        {
            ("Foreground", theme.Foreground), ("SecondaryForeground", theme.SecondaryForeground), ("Accent", theme.Accent),
            ("Error", theme.Error), ("Success", theme.Success), ("Warning", theme.Warning),
        };
        foreach (var (name, color) in texts)
        {
            foreach (var (under, surface) in new[] { ("Background", theme.Background), ("Surface", theme.Surface), ("Muted", theme.Muted) })
            {
                var ratio = Color.ContrastRatio(color, surface);
                Assert.True(ratio >= 4.5f, $"{name} {color} on {under} {surface}: {ratio:0.00}");
            }
        }
    }

    [Theory]
    [InlineData(ColorScheme.Light, 4.5f)]
    [InlineData(ColorScheme.Dark, 3f)]
    public void What_is_drawn_on_its_accent_and_error_colors_reads_on_them(ColorScheme scheme, float least)
    {
        // The dark theme's accent is light enough to read as a link on its near-black background, so white on it
        // reaches what large text and controls need rather than what body text does.
        var theme = Theme.For(scheme);
        Assert.True(Color.ContrastRatio(theme.AccentForeground, theme.Accent) >= least, $"{theme.AccentForeground} on {theme.Accent}");
        Assert.True(Color.ContrastRatio(theme.ErrorForeground, theme.ErrorFill) >= 4.5f, $"{theme.ErrorForeground} on {theme.ErrorFill}");
    }

    [Theory]
    [InlineData(ColorScheme.Light, 4.5f)]
    [InlineData(ColorScheme.Dark, 3f)]
    public void A_theme_in_another_accent_keeps_its_contrast_and_the_hue_it_was_given(ColorScheme scheme, float least)
    {
        var theme = Theme.For(scheme);
        // macOS's accent colors, and colors that fall short either way: too light, too dark, gray, translucent.
        var accents = new[]
        {
            Color.FromRgb(0x00, 0x7A, 0xFF), Color.FromRgb(0x95, 0x3D, 0x96), Color.FromRgb(0xF7, 0x4F, 0x9E), Color.FromRgb(0xE0, 0x38, 0x3E),
            Color.FromRgb(0xF7, 0x82, 0x1B), Color.FromRgb(0xFF, 0xC7, 0x00), Color.FromRgb(0x62, 0xBA, 0x46), Color.FromRgb(0x8C, 0x8C, 0x8C),
            Colors.White, Colors.Black, Color.FromRgba(0x00, 0x7A, 0xFF, 40),
        };
        foreach (var accent in accents)
        {
            var themed = theme.WithAccent(accent);
            var fitted = themed.Accent;
            Assert.True(fitted.IsOpaque, $"{accent} became {fitted}");
            Assert.True(Color.ContrastRatio(themed.AccentForeground, fitted) >= least, $"{themed.AccentForeground} on {fitted}, from {accent}");
            foreach (var surface in new[] { theme.Background, theme.Surface, theme.Muted })
            {
                Assert.True(Color.ContrastRatio(fitted, surface) >= 4.5f, $"{fitted} on {surface}, from {accent}");
            }
            Assert.Equal(fitted.WithAlpha(theme.FocusRing.A), themed.FocusRing);
            Assert.Equal(fitted.WithAlpha(theme.Selection.A), themed.Selection);
            // The hue stays (a gray stays a gray), within what rounding to 8 bits a channel moves it.
            var (r, g, b) = (accent.R, accent.G, accent.B);
            if (r != g || g != b)
            {
                Assert.Equal(MathF.Atan2(MathF.Sqrt(3) * (g - b), (2 * r) - g - b), MathF.Atan2(MathF.Sqrt(3) * (fitted.G - fitted.B), (2 * fitted.R) - fitted.G - fitted.B), 0.05f);
            }
            else
            {
                Assert.True(MathF.Abs(fitted.R - fitted.G) < 0.01f && MathF.Abs(fitted.G - fitted.B) < 0.01f, $"{accent} became {fitted}");
            }
        }
        // One that keeps the contrast already is kept as it is.
        Assert.Equal(theme.Accent, theme.WithAccent(theme.Accent).Accent);
    }

    [Fact]
    public void An_elements_theme_reaches_its_subtree_and_nothing_else_and_clearing_it_inherits_again()
    {
        var themedLabel = new Label("Text");
        var button = new Button("Go");
        var themed = new StackPanel { themedLabel, button };
        var plainLabel = new Label("Text");
        var plain = new TestBox(10, 10, Colors.Red);
        using var ui = new UIHarness(new StackPanel { themed, plainLabel, plain }, new Size(300, 300));
        ui.Frames();
        var small = plainLabel.DesiredSize;
        var buttonSize = button.DesiredSize;
        Assert.Equal(small, themedLabel.DesiredSize);
        var renders = plain.Renders;

        themed.Theme = s_large;
        ui.Frames();
        Assert.Same(s_large, button.Theme);
        Assert.Same(Theme.Light, plainLabel.Theme);
        Assert.InRange(themedLabel.DesiredSize.Width, small.Width * 1.9f, small.Width * 2.1f);
        Assert.Equal(small, plainLabel.DesiredSize);
        Assert.Equal(new Thickness(30, 10), button.Padding);
        Assert.True(button.DesiredSize.Width > buttonSize.Width + 30);
        // What is outside the themed subtree isn't drawn again.
        Assert.Equal(renders, plain.Renders);

        // The window's theme doesn't reach past an element's own.
        ui.Window.Theme = Theme.Dark;
        ui.Frames();
        Assert.Same(s_large, themedLabel.Theme);
        Assert.Same(Theme.Dark, plainLabel.Theme);

        themed.ClearTheme();
        ui.Frames();
        Assert.Same(Theme.Dark, button.Theme);
        Assert.Equal(small, themedLabel.DesiredSize);
        Assert.Equal(buttonSize, button.DesiredSize);
    }

    [Fact]
    public void An_element_moved_under_a_themed_one_takes_its_theme_and_moved_out_leaves_it()
    {
        var label = new Label("Text");
        var themed = new Box { Theme = s_large };
        var plain = new Box { label };
        using var ui = new UIHarness(new StackPanel { themed, plain }, new Size(300, 300));
        ui.Frames();
        var small = label.DesiredSize;

        plain.Remove(label);
        themed.Add(label);
        ui.Frames();
        Assert.Same(s_large, label.Theme);
        Assert.InRange(label.DesiredSize.Width, small.Width * 1.9f, small.Width * 2.1f);

        themed.Remove(label);
        plain.Add(label);
        ui.Frames();
        Assert.Same(Theme.Light, label.Theme);
        Assert.Equal(small, label.DesiredSize);

        // Moved while out of any window, it takes the theme where it lands.
        plain.Remove(label);
        var detached = new Box { label };
        detached.Theme = s_large;
        themed.Add(detached);
        ui.Frames();
        Assert.InRange(label.DesiredSize.Width, small.Width * 1.9f, small.Width * 2.1f);
    }

    [Fact]
    public void A_theme_set_before_the_element_joins_a_window_is_used_from_its_first_frame()
    {
        var label = new Label("Text") { Theme = s_large };
        var reference = new Label("Text");
        using var ui = new UIHarness(new StackPanel { label, reference }, new Size(300, 300));
        ui.Frames();
        Assert.InRange(label.DesiredSize.Width, reference.DesiredSize.Width * 1.9f, reference.DesiredSize.Width * 2.1f);
        Assert.Throws<ArgumentNullException>(() => label.Theme = null!);
    }

    [Fact]
    public void A_window_follows_the_systems_appearance_until_given_a_theme()
    {
        var label = new Label("Text");
        using var ui = new UIHarness(label, new Size(100, 40), new HeadlessOptions { ColorScheme = ColorScheme.Dark });
        // It opens in the system's appearance.
        Assert.Equal(ColorScheme.Dark, ui.Window.ColorScheme);
        Assert.Same(Theme.Dark, label.Theme);
        Assert.True(ui.Window.ThemeFollowsSystem);
        var heard = new List<ColorScheme>();
        using var watch = new Reactive.Effect(() => heard.Add(ui.Window.ColorScheme));

        ui.View.SetColorScheme(ColorScheme.Light);
        Assert.True(ui.View.IsFrameRequested);
        ui.Frames();
        Assert.Same(Theme.Light, label.Theme);
        Assert.Equal([ColorScheme.Dark, ColorScheme.Light], heard);

        // A theme of the app's own stays, whatever the system does.
        var own = Theme.Light with { FontSize = 20 };
        ui.Window.Theme = own;
        Assert.False(ui.Window.ThemeFollowsSystem);
        ui.View.SetColorScheme(ColorScheme.Dark);
        ui.Frames();
        Assert.Same(own, label.Theme);
        Assert.Equal(ColorScheme.Dark, ui.Window.ColorScheme);

        // Following again takes the system's at once.
        ui.Window.ThemeFollowsSystem = true;
        ui.Frames();
        Assert.Same(Theme.Dark, label.Theme);
    }

    /// <summary>
    /// A window's theme worked out from the system's appearance (<c>theme: scheme =&gt; ...</c>): it follows the system
    /// turning light or dark and the signals it reads (the user's choices), and the system's parts follow the theme.
    /// </summary>
    [Fact]
    public void A_window_theme_made_from_the_systems_appearance_follows_it_and_the_signals_it_reads()
    {
        var accent = new Signal<Color>(Colors.Red);
        var forced = new Signal<ColorScheme?>(null);
        var runs = 0;
        Label? label = null;
        using var ui = new UIHarness(Window("Test", size: new Size(100, 40), theme: scheme =>
        {
            runs++;
            return Theme.For(forced.Value ?? scheme) with { Accent = accent.Value };
        }, content: () => label = Label("Text")), new HeadlessOptions { ColorScheme = ColorScheme.Light });
        ui.Frames();
        Assert.Equal(ColorScheme.Light, label!.Theme.ColorScheme);
        Assert.Equal(Colors.Red, label.Theme.Accent);
        Assert.Equal(ColorScheme.Light, ui.View.Appearance);

        ui.View.SetColorScheme(ColorScheme.Dark);
        ui.Frames();
        Assert.Equal(ColorScheme.Dark, label.Theme.ColorScheme);
        Assert.Equal(Colors.Red, label.Theme.Accent);
        Assert.Equal(ColorScheme.Dark, ui.View.Appearance);

        accent.Value = Colors.Green;
        ui.Frames();
        Assert.Equal(Colors.Green, label.Theme.Accent);
        Assert.Equal(ColorScheme.Dark, label.Theme.ColorScheme);

        // The user's choice over the system's: the system changing then changes nothing it shows.
        forced.Value = ColorScheme.Light;
        ui.Frames();
        Assert.Equal(ColorScheme.Light, label.Theme.ColorScheme);
        Assert.Equal(ColorScheme.Light, ui.View.Appearance);

        // Closed, it runs no more.
        ui.Window.Close();
        var before = runs;
        accent.Value = Colors.Blue;
        Assert.Equal(before, runs);
    }

    [Fact]
    public void The_system_draws_its_parts_of_a_window_in_the_theme_the_app_set_and_in_its_own_while_the_theme_follows_it()
    {
        using var ui = new UIHarness(new Label("Text"), new Size(100, 40), new HeadlessOptions { ColorScheme = ColorScheme.Light });
        // Following the system, the window leaves its title bar and dialogs to the system's appearance.
        Assert.Null(ui.View.Appearance);
        Assert.Equal(ColorScheme.Light, Theme.Light.ColorScheme);
        Assert.Equal(ColorScheme.Dark, Theme.Dark.ColorScheme);

        // A dark theme of the app's own, in a light system: they are drawn dark, and the window still hears the system.
        ui.Window.Theme = Theme.Dark with { FontSize = 20 };
        Assert.Equal(ColorScheme.Dark, ui.View.Appearance);
        Assert.Equal(ColorScheme.Light, ui.Window.ColorScheme);
        ui.View.SetColorScheme(ColorScheme.Dark);
        ui.View.SetColorScheme(ColorScheme.Light);
        ui.Frames();
        Assert.Equal(ColorScheme.Light, ui.Window.ColorScheme);
        Assert.Equal(ColorScheme.Dark, ui.View.Appearance);

        // Another theme of the app's, light: they follow it.
        ui.Window.Theme = Theme.Light;
        Assert.Equal(ColorScheme.Light, ui.View.Appearance);

        // Following the system again hands them back to it, also when the theme it takes is the one already shown.
        ui.Window.ThemeFollowsSystem = true;
        Assert.Null(ui.View.Appearance);
    }

    [Fact]
    public void A_window_given_a_theme_before_it_opens_opens_with_the_system_drawing_its_parts_in_it()
    {
        var window = new Window { InitialSize = new Size(100, 40), Content = new Label("Text"), Theme = Theme.Dark };
        using var ui = new UIHarness(window, new HeadlessOptions { ColorScheme = ColorScheme.Light });
        Assert.Equal(ColorScheme.Dark, ui.View.Appearance);
        Assert.Equal(ColorScheme.Light, ui.Window.ColorScheme);
    }

    [Fact]
    public void An_appearance_given_the_window_wins_over_the_themes_until_cleared()
    {
        using var ui = new UIHarness(new Label("Text"), new Size(100, 40), new HeadlessOptions { ColorScheme = ColorScheme.Light });
        ui.Window.Appearance = ColorScheme.Dark;
        Assert.Equal(ColorScheme.Dark, ui.View.Appearance);
        // A theme set, or the theme following the system again, leaves it be.
        ui.Window.Theme = Theme.Light;
        Assert.Equal(ColorScheme.Dark, ui.View.Appearance);
        ui.Window.ThemeFollowsSystem = true;
        Assert.Equal(ColorScheme.Dark, ui.View.Appearance);
        Assert.Same(Theme.Light, ui.Window.Theme);

        // Cleared, the theme's says again: here the system's own.
        ui.Window.Appearance = null;
        Assert.Null(ui.View.Appearance);
        ui.Window.Theme = Theme.Dark;
        ui.Window.Appearance = ColorScheme.Light;
        Assert.Equal(ColorScheme.Light, ui.View.Appearance);
        ui.Window.Appearance = null;
        Assert.Equal(ColorScheme.Dark, ui.View.Appearance);
    }
}
