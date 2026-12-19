using System.Text;
using Cis.Platform;
using Cis.Reactive;
using Cis.Storage;
using Cis.Testing;
using Cis.UI;

namespace Cis.Settings.Tests;

/// <summary>The settings on their own: the theme they make, starting over, and the file they are kept in.</summary>
public sealed class PreferencesTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"cis-settings-{Guid.NewGuid():N}");

    private PreferencesStorage Storage => new(Path.Combine(_folder, "settings.json"));

    [Fact]
    public void The_theme_follows_the_system_unless_told_light_or_dark_in_the_accent_and_text_size_chosen()
    {
        var p = new Preferences();
        var light = p.ThemeFor(ColorScheme.Light);
        Assert.Equal(ColorScheme.Light, light.ColorScheme);
        Assert.Equal(ColorScheme.Dark, p.ThemeFor(ColorScheme.Dark).ColorScheme);
        // Blue is the framework's own accent, at the framework's own size.
        Assert.Equal(Theme.Light.Accent, light.Accent);
        Assert.Equal(Theme.Dark.Accent, p.ThemeFor(ColorScheme.Dark).Accent);
        Assert.Equal(Preferences.DefaultTextSize, light.FontSize);

        p.Appearance.Value = Appearance.Dark;
        p.Accent.Value = AccentColor.Green;
        p.TextSize.Value = 17;
        var dark = p.ThemeFor(ColorScheme.Light);
        Assert.Equal(ColorScheme.Dark, dark.ColorScheme);
        Assert.Equal(Theme.Dark.Background, dark.Background);
        var green = Preferences.ColorOf(AccentColor.Green, ColorScheme.Dark);
        Assert.Equal(green, dark.Accent);
        // The focus ring and selection are the accent, as see-through as the framework's.
        Assert.Equal(green.WithAlpha(Theme.Dark.FocusRing.A), dark.FocusRing);
        Assert.Equal(green.WithAlpha(Theme.Dark.Selection.A), dark.Selection);
        // Titles move by as much as the body text does.
        Assert.Equal((17f, Theme.Dark.TitleFontSize + (17 - Theme.Dark.FontSize)), (dark.FontSize, dark.TitleFontSize));
        p.Appearance.Value = Appearance.Light;
        Assert.Equal(ColorScheme.Light, p.ThemeFor(ColorScheme.Dark).ColorScheme);
    }

    /// <summary>
    /// With more contrast the theme chosen is made stronger, its accent and size kept; in a high contrast theme of the
    /// system's, the system's colors are the app's whatever appearance and accent are chosen, and only the text size
    /// chosen still applies, so changing the others works nothing out again.
    /// </summary>
    [Fact]
    public void The_theme_takes_what_the_user_asks_of_contrast_the_system_colors_over_the_appearance_and_accent_chosen()
    {
        var p = new Preferences();
        p.Accent.Value = AccentColor.Purple;
        p.TextSize.Value = 17;
        Assert.Equal(p.ThemeFor(ColorScheme.Light), p.ThemeFor(ColorScheme.Light, ContrastPreference.Standard));
        var more = p.ThemeFor(ColorScheme.Dark, ContrastPreference.Increased);
        Assert.Equal(p.ThemeFor(ColorScheme.Dark).WithIncreasedContrast(), more);
        Assert.Equal(Preferences.ColorOf(AccentColor.Purple, ColorScheme.Dark), more.Accent);
        Assert.Equal(17, more.FontSize);
        Assert.Null(more.HighContrastColors);

        var black = ContrastThemes.Black;
        p.Appearance.Value = Appearance.Light;
        var high = p.ThemeFor(ColorScheme.Light, ContrastPreference.HighContrast(black));
        Assert.Equal(Theme.HighContrast(black) with { FontSize = 17, TitleFontSize = Theme.Light.TitleFontSize + 4 }, high);
        Assert.Equal(black, high.HighContrastColors);
        Assert.Equal(ColorScheme.Dark, high.ColorScheme);
        Assert.Equal(black.Highlight, high.Accent);

        var runs = 0;
        Theme? theme = null;
        using var effect = new Effect(() =>
        {
            theme = p.ThemeFor(ColorScheme.Light, ContrastPreference.HighContrast(ContrastThemes.White));
            runs++;
        });
        p.Accent.Value = AccentColor.Green;
        p.Appearance.Value = Appearance.Dark;
        Assert.Equal(1, runs);
        p.TextSize.Value = 14;
        Assert.Equal(2, runs);
        Assert.Equal(14, theme!.FontSize);
        Assert.Equal(ContrastThemes.White.Window, theme.Background);
    }

    [Fact]
    public void Every_accent_is_a_shade_white_text_reads_on_in_light_and_dark()
    {
        foreach (var accent in Enum.GetValues<AccentColor>())
        {
            foreach (var scheme in (ColorScheme[])[ColorScheme.Light, ColorScheme.Dark])
            {
                var color = Preferences.ColorOf(accent, scheme);
                // WCAG's large-text contrast (3:1) for the white text of an accent button.
                Assert.True(Contrast(color, Colors.White) >= 3, $"{accent} in {scheme}: {Contrast(color, Colors.White):0.00}");
            }
            // A little lighter on dark backgrounds.
            Assert.True(Luminance(Preferences.ColorOf(accent, ColorScheme.Dark)) > Luminance(Preferences.ColorOf(accent, ColorScheme.Light)));
        }
    }

    [Fact]
    public void The_theme_is_worked_out_again_as_a_setting_it_reads_changes()
    {
        var p = new Preferences();
        var runs = 0;
        Theme? theme = null;
        using var effect = new Effect(() =>
        {
            theme = p.ThemeFor(ColorScheme.Light);
            runs++;
        });
        p.Accent.Value = AccentColor.Orange;
        Assert.Equal(Preferences.ColorOf(AccentColor.Orange, ColorScheme.Light), theme!.Accent);
        p.TextSize.Value = 15;
        Assert.Equal(15, theme.FontSize);
        // Settings the theme doesn't read leave it be.
        p.Sounds.Value = false;
        Assert.Equal(3, runs);
    }

    [Fact]
    public void Starting_over_puts_every_setting_back_in_one_change()
    {
        var p = Changed();
        Assert.False(p.IsDefault);
        var runs = 0;
        using var effect = new Effect(() =>
        {
            _ = PreferencesStorage.Serialize(p);
            runs++;
        });
        p.Reset();
        Assert.True(p.IsDefault);
        Assert.Equal(2, runs);
        Assert.Equal(PreferencesStorage.Serialize(new Preferences()), PreferencesStorage.Serialize(p));
    }

    [Fact]
    public void Each_setting_on_its_own_is_enough_to_not_be_as_it_started()
    {
        var setters = new Action<Preferences>[]
        {
            p => p.DisplayName.Value = "Ada", p => p.Language.Value = "Deutsch",
            p => p.AutomaticUpdates.Value = false, p => p.Channel.Value = UpdateChannel.Beta, p => p.Appearance.Value = Appearance.Dark,
            p => p.Accent.Value = AccentColor.Pink, p => p.CustomAccent.Value = Color.FromRgb(200, 40, 90), p => p.TextSize.Value = 15, p => p.Notifications.Value = false,
            p => p.Previews.Value = Previews.Never, p => p.Sounds.Value = false, p => p.Badges.Value = false,
            p => p.QuietHours.Value = true, p => p.QuietFrom.Value = 21, p => p.QuietTo.Value = 6,
            p => p.ShareUsage.Value = true, p => p.CrashReports.Value = false, p => p.ConfirmReset.Value = true,
        };
        foreach (var set in setters)
        {
            var p = new Preferences();
            set(p);
            Assert.False(p.IsDefault);
            // And the file holds it: what is read back is the same.
            var loaded = RoundTrip(p);
            Assert.False(loaded.IsDefault);
            Assert.Equal(PreferencesStorage.Serialize(p), PreferencesStorage.Serialize(loaded));
        }
    }

    [Fact]
    public void The_custom_accent_is_the_color_picked_opaque_and_read_back_as_written()
    {
        var p = new Preferences();
        p.Accent.Value = AccentColor.Custom;
        p.CustomAccent.Value = Color.FromRgb(200, 40, 90).WithAlpha(0.5f);
        Assert.Equal(Preferences.ColorOf(AccentColor.Custom, ColorScheme.Light, custom: Color.FromRgb(200, 40, 90)), p.ThemeFor(ColorScheme.Light).Accent);
        var loaded = RoundTrip(p);
        Assert.Equal(AccentColor.Custom, loaded.Accent.Value);
        Assert.Equal(Color.FromRgb(200, 40, 90), loaded.CustomAccent.Value);

        // Picked while another accent is chosen, the theme doesn't change.
        var runs = 0;
        p.Accent.Value = AccentColor.Green;
        using var effect = new Effect(() =>
        {
            _ = p.ThemeFor(ColorScheme.Light);
            runs++;
        });
        p.CustomAccent.Value = Color.FromRgb(10, 120, 200);
        Assert.Equal(1, runs);
    }

    [Theory]
    [InlineData(0, "12 AM")]
    [InlineData(1, "1 AM")]
    [InlineData(11, "11 AM")]
    [InlineData(12, "12 PM")]
    [InlineData(13, "1 PM")]
    [InlineData(23, "11 PM")]
    public void Hours_read_as_a_clock_does(int hour, string text) => Assert.Equal(text, Preferences.HourText(hour));

    [Fact]
    public void Everything_written_reads_back_the_same_and_nothing_is_left_beside_the_file()
    {
        var p = Changed();
        var storage = Storage;
        Assert.False(storage.Exists);
        AtomicFile.Write(storage.Path, PreferencesStorage.Serialize(p));
        Assert.Equal([storage.Path], Directory.GetFiles(_folder));
        var loaded = new Preferences();
        storage.Load(loaded);
        Assert.Equal(PreferencesStorage.Serialize(p), PreferencesStorage.Serialize(loaded));
        // Written again, it is replaced whole.
        p.Reset();
        AtomicFile.Write(storage.Path, PreferencesStorage.Serialize(p));
        storage.Load(loaded);
        Assert.True(loaded.IsDefault);
    }

    [Fact]
    public void A_setting_missing_of_the_wrong_kind_or_out_of_range_keeps_its_default_and_the_rest_still_read()
    {
        var p = Load("""
            {
              "version": 7,
              "displayName": 12,
              "language": "Klingon",
              "openAtLogin": "yes",
              "updateChannel": "Nightly",
              "appearance": "2",
              "accent": "Purple",
              "customAccent": "teal",
              "textSize": 40,
              "previews": "Never",
              "quietHours": true,
              "quietFrom": 24,
              "quietTo": 5.5,
              "somethingNew": { "nested": [1, 2] },
              "crashReports": false
            }
            """);
        Assert.Equal("", p.DisplayName.Value);
        Assert.Equal(Preferences.DefaultLanguage, p.Language.Value);
        Assert.Equal(UpdateChannel.Stable, p.Channel.Value);
        // An enum's number isn't one of its names.
        Assert.Equal(Appearance.System, p.Appearance.Value);
        Assert.Equal(AccentColor.Purple, p.Accent.Value);
        Assert.Equal(Preferences.DefaultCustomAccent, p.CustomAccent.Value);
        Assert.Equal(Preferences.DefaultTextSize, p.TextSize.Value);
        Assert.Equal(Previews.Never, p.Previews.Value);
        Assert.True(p.QuietHours.Value);
        Assert.Equal(Preferences.DefaultQuietFrom, p.QuietFrom.Value);
        Assert.Equal(Preferences.DefaultQuietTo, p.QuietTo.Value);
        Assert.False(p.CrashReports.Value);
        // Within range, a text size is a whole point.
        Assert.Equal(15, Load("""{ "textSize": 15.4 }""").TextSize.Value);
        Assert.True(Load("{}").IsDefault);
    }

    [Fact]
    public void Where_the_window_was_is_kept_with_the_settings_without_being_one()
    {
        var p = new Preferences();
        var placement = new WindowPlacement(new Rect(120.5f, -40, 700, 480), true);
        p.Placement.Value = placement;
        Assert.True(p.IsDefault);
        Assert.Equal(placement, RoundTrip(p).Placement.Peek());
        p.Reset();
        Assert.Equal(placement, p.Placement.Peek());
        Assert.Null(RoundTrip(new Preferences()).Placement.Peek());

        // Anything missing or senseless about it, and there is none: the window opens centered.
        Assert.Equal(new WindowPlacement(new Rect(1, 2, 3, 4), false), Load("""{ "window": { "x": 1, "y": 2, "width": 3, "height": 4 } }""").Placement.Peek());
        // Maximized it is kept so; minimized it opens as it was before.
        var maximized = new WindowPlacement(new Rect(10, 20, 600, 400), false, true);
        p.Placement.Value = maximized;
        Assert.Equal(maximized, RoundTrip(p).Placement.Peek());
        p.Placement.Value = maximized with { IsMinimized = true };
        Assert.Equal(maximized, RoundTrip(p).Placement.Peek());
        Assert.Null(Load("""{ "window": { "x": 1, "y": 2, "width": 3 } }""").Placement.Peek());
        Assert.Null(Load("""{ "window": { "x": 1, "y": 2, "width": 0, "height": 4 } }""").Placement.Peek());
        Assert.Null(Load("""{ "window": { "x": "1", "y": 2, "width": 3, "height": 4 } }""").Placement.Peek());
        Assert.Null(Load("""{ "window": [1, 2, 3, 4] }""").Placement.Peek());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{ \"accent\": ")]
    [InlineData("[1, 2]")]
    [InlineData("\"settings\"")]
    public void A_file_that_isnt_settings_is_refused(string json) =>
        Assert.Throws<InvalidDataException>(() => Load(json));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    /// <summary>Settings with every one changed from how it starts.</summary>
    private static Preferences Changed()
    {
        var p = new Preferences();
        p.DisplayName.Value = "Ada Lovelace";
        p.Language.Value = "日本語";
        p.AutomaticUpdates.Value = false;
        p.Channel.Value = UpdateChannel.Beta;
        p.Appearance.Value = Appearance.Dark;
        p.Accent.Value = AccentColor.Graphite;
        p.TextSize.Value = 18;
        p.Notifications.Value = false;
        p.Previews.Value = Previews.Always;
        p.Sounds.Value = false;
        p.Badges.Value = false;
        p.QuietHours.Value = true;
        p.QuietFrom.Value = 0;
        p.QuietTo.Value = 23;
        p.ShareUsage.Value = true;
        p.CrashReports.Value = false;
        p.ConfirmReset.Value = true;
        return p;
    }

    private Preferences RoundTrip(Preferences p)
    {
        var storage = Storage;
        AtomicFile.Write(storage.Path, PreferencesStorage.Serialize(p));
        return RoundTrip(storage);
    }

    private static Preferences RoundTrip(PreferencesStorage storage)
    {
        var loaded = new Preferences();
        storage.Load(loaded);
        return loaded;
    }

    private Preferences Load(string json)
    {
        Directory.CreateDirectory(_folder);
        var storage = Storage;
        File.WriteAllBytes(storage.Path, Encoding.UTF8.GetBytes(json));
        return RoundTrip(storage);
    }

    private static double Luminance(Color color)
    {
        static double Channel(float c) =>
            c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        return (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));
    }

    private static double Contrast(Color a, Color b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}
