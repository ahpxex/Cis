using Cis.Platform;
using Cis.Reactive;
using Cis.UI;

namespace Cis.Settings;

/// <summary>Whether the app looks light, dark, or as the system does.</summary>
public enum Appearance
{
    System,
    Light,
    Dark,
}

/// <summary>The color buttons, the focus ring and selections are drawn in.</summary>
public enum AccentColor
{
    Blue,
    Purple,
    Pink,
    Red,
    Orange,
    Green,
    Graphite,

    /// <summary>The user's choice for the whole system (on macOS, in Appearance settings), kept readable on the app's surfaces.</summary>
    System,

    /// <summary>A color the user picked in the system's color panel (<see cref="Preferences.CustomAccent"/>).</summary>
    Custom,
}

/// <summary>When a notification shows what it says.</summary>
public enum Previews
{
    Always,
    WhenUnlocked,
    Never,
}

/// <summary>Which releases automatic updates bring.</summary>
public enum UpdateChannel
{
    Stable,
    Beta,
}

/// <summary>
/// The app's settings: each a signal the window binds both ways and the file is written from. The theme follows
/// those of them that say how the app looks, and what the user asks the system of contrast
/// (<see cref="ThemeFor(ColorScheme, ContrastPreference)"/>). Nothing here knows of the window, so it is
/// tested on its own.
/// </summary>
public sealed class Preferences
{
    public const double MinTextSize = 12;
    public const double MaxTextSize = 18;

    /// <summary>The framework theme's own body size.</summary>
    public const double DefaultTextSize = 13;
    public const int DefaultQuietFrom = 22;
    public const int DefaultQuietTo = 7;
    public const string DefaultLanguage = "English";

    /// <summary>The languages to choose from, each in its own words.</summary>
    public static readonly string[] Languages = ["English", "Deutsch", "Español", "Français", "日本語", "한국어", "Português", "简体中文"];

    // General.
    public Signal<string> DisplayName { get; } = new("");
    public Signal<string> Language { get; } = new(DefaultLanguage);
    public Signal<bool> AutomaticUpdates { get; } = new(true);
    public Signal<UpdateChannel> Channel { get; } = new(UpdateChannel.Stable);

    // Appearance.
    public Signal<Appearance> Appearance { get; } = new(Settings.Appearance.System);
    public Signal<AccentColor> Accent { get; } = new(AccentColor.Blue);

    /// <summary>
    /// The color <see cref="AccentColor.Custom"/> is, as the user picked it in the system's color panel: opaque, made
    /// as light or dark as the theme needs when drawn (<see cref="ColorOf"/>).
    /// </summary>
    public Signal<Color> CustomAccent { get; } = new(DefaultCustomAccent);

    /// <summary>The custom accent until the user picks one: a teal none of the named accents is.</summary>
    public static readonly Color DefaultCustomAccent = Color.FromRgb(0, 128, 128);
    public Signal<double> TextSize { get; } = new(DefaultTextSize);

    // Notifications.
    public Signal<bool> Notifications { get; } = new(true);
    public Signal<Previews> Previews { get; } = new(Settings.Previews.WhenUnlocked);
    public Signal<bool> Sounds { get; } = new(true);
    public Signal<bool> Badges { get; } = new(true);
    public Signal<bool> QuietHours { get; } = new(false);

    /// <summary>The hour quiet hours start, 0 to 23.</summary>
    public Signal<int> QuietFrom { get; } = new(DefaultQuietFrom);

    /// <summary>The hour quiet hours end, 0 to 23; before the start, they run past midnight.</summary>
    public Signal<int> QuietTo { get; } = new(DefaultQuietTo);

    // Privacy.
    public Signal<bool> ShareUsage { get; } = new(false);
    public Signal<bool> CrashReports { get; } = new(true);
    /// <summary>Whether resetting first asks the user to prove they own the Mac: Touch ID or its password.</summary>
    public Signal<bool> ConfirmReset { get; } = new(false);

    /// <summary>
    /// Where the window was, and whether in full screen, when last open: not a setting (resetting leaves it, and it
    /// doesn't count against <see cref="IsDefault"/>), but kept with them so that the window opens there again.
    /// </summary>
    public Signal<WindowPlacement?> Placement { get; } = new(null);

    /// <summary>
    /// The theme for the system's appearance, <paramref name="system"/>, as these settings have it: light, dark, or
    /// the system's; drawn in the accent chosen (its shade for light or dark), with text of the size chosen. Reading
    /// it tracks the settings it depends on.
    /// </summary>
    public Theme ThemeFor(ColorScheme system) => ThemeFor(system, ContrastPreference.Standard);

    /// <summary>
    /// The theme for the system's appearance, <paramref name="system"/>, and what the user asks the system of contrast,
    /// <paramref name="contrast"/>: while a high contrast theme of the system's is on, the system's colors, whatever
    /// appearance and accent are chosen here (as the system's own apps take them over their own), with text of the size
    /// chosen; otherwise the theme of <see cref="ThemeFor(ColorScheme)"/>, with more contrast while the user asks for
    /// more (<see cref="Theme.WithIncreasedContrast"/>, which keeps the accent: it reads already). Reading it tracks
    /// the settings it depends on, and only those: the appearance and accent aren't read in a high contrast theme.
    /// </summary>
    public Theme ThemeFor(ColorScheme system, ContrastPreference contrast)
    {
        if (contrast.Colors is { } colors) return Sized(Theme.HighContrast(colors));
        var scheme = Appearance.Value switch
        {
            Settings.Appearance.Light => ColorScheme.Light,
            Settings.Appearance.Dark => ColorScheme.Dark,
            _ => system,
        };
        return Sized(Theme.For(scheme).WithAccent(AccentColorOf(Accent.Value, scheme))).WithContrast(contrast);
    }

    /// <summary><paramref name="basis"/> with body text of the size chosen, and titles as much larger or smaller.</summary>
    private Theme Sized(Theme basis)
    {
        var size = (float)Math.Clamp(TextSize.Value, MinTextSize, MaxTextSize);
        return basis with
        {
            FontSize = size,
            TitleFontSize = basis.TitleFontSize + (size - basis.FontSize),
        };
    }

    /// <summary>
    /// The colors the user chose for the system, in an appearance (<see cref="Application.GetSystemColors"/>, which
    /// the app sets): what <see cref="AccentColor.System"/> follows. Unset, or answering null, it is blue.
    /// </summary>
    public Func<ColorScheme, SystemColors?>? SystemColors { get; set; }

    /// <summary>
    /// <paramref name="accent"/> as it is drawn in <paramref name="scheme"/>, the system's as the user has it now
    /// (reading it tracks the user's choice, as <see cref="SystemColors"/> does).
    /// </summary>
    public Color AccentColorOf(AccentColor accent, ColorScheme scheme) =>
        ColorOf(accent, scheme, accent == AccentColor.System ? SystemColors?.Invoke(scheme) : null, accent == AccentColor.Custom ? CustomAccent.Value : null);

    /// <summary>
    /// <paramref name="accent"/> as it is drawn in <paramref name="scheme"/>: a little lighter on dark backgrounds, and
    /// made as light or dark as the theme's contrast needs (<see cref="Theme.WithAccent"/>: it reads as text on the
    /// window, and white text reads on it). Blue is the framework's own; the system's is <paramref name="system"/>'s,
    /// else blue; the custom one is <paramref name="custom"/>, else <see cref="DefaultCustomAccent"/>, opaque.
    /// </summary>
    public static Color ColorOf(AccentColor accent, ColorScheme scheme, SystemColors? system = null, Color? custom = null)
    {
        var dark = scheme == ColorScheme.Dark;
        var theme = Theme.For(scheme);
        var color = accent switch
        {
            AccentColor.Blue => theme.Accent,
            AccentColor.System => system?.Accent ?? theme.Accent,
            AccentColor.Purple => dark ? Color.FromRgb(160, 120, 245) : Color.FromRgb(124, 77, 216),
            AccentColor.Pink => dark ? Color.FromRgb(236, 96, 166) : Color.FromRgb(208, 50, 130),
            AccentColor.Red => dark ? Color.FromRgb(238, 96, 96) : Color.FromRgb(204, 50, 54),
            AccentColor.Orange => dark ? Color.FromRgb(222, 120, 30) : Color.FromRgb(204, 98, 16),
            AccentColor.Green => dark ? Color.FromRgb(60, 160, 90) : Color.FromRgb(30, 138, 72),
            AccentColor.Graphite => dark ? Color.FromRgb(130, 130, 140) : Color.FromRgb(82, 82, 91),
            AccentColor.Custom => (custom ?? DefaultCustomAccent).WithAlpha(1) is var picked && dark ? picked.Lighten(0.2f) : picked,
            _ => throw new ArgumentOutOfRangeException(nameof(accent), accent, null),
        };
        return theme.WithAccent(color).Accent;
    }

    /// <summary>Whether every setting is as it starts. Reading it tracks them all.</summary>
    public bool IsDefault =>
        DisplayName.Value.Length == 0 && Language.Value == DefaultLanguage && AutomaticUpdates.Value
        && Channel.Value == UpdateChannel.Stable
        && Appearance.Value == Settings.Appearance.System && Accent.Value == AccentColor.Blue && CustomAccent.Value == DefaultCustomAccent
        && TextSize.Value == DefaultTextSize
        && Notifications.Value && Previews.Value == Settings.Previews.WhenUnlocked && Sounds.Value && Badges.Value
        && !QuietHours.Value && QuietFrom.Value == DefaultQuietFrom && QuietTo.Value == DefaultQuietTo
        && !ShareUsage.Value && CrashReports.Value && !ConfirmReset.Value;

    /// <summary>Puts every setting back as it starts, in one change.</summary>
    public void Reset() => Reactive.Reactive.Batch(this, static p =>
    {
        p.DisplayName.Value = "";
        p.Language.Value = DefaultLanguage;
        p.AutomaticUpdates.Value = true;
        p.Channel.Value = UpdateChannel.Stable;
        p.Appearance.Value = Settings.Appearance.System;
        p.Accent.Value = AccentColor.Blue;
        p.CustomAccent.Value = DefaultCustomAccent;
        p.TextSize.Value = DefaultTextSize;
        p.Notifications.Value = true;
        p.Previews.Value = Settings.Previews.WhenUnlocked;
        p.Sounds.Value = true;
        p.Badges.Value = true;
        p.QuietHours.Value = false;
        p.QuietFrom.Value = DefaultQuietFrom;
        p.QuietTo.Value = DefaultQuietTo;
        p.ShareUsage.Value = false;
        p.CrashReports.Value = true;
        p.ConfirmReset.Value = false;
    });

    /// <summary>An hour of the day as the quiet hours read it: "10 PM".</summary>
    public static string HourText(int hour) => hour switch
    {
        0 => "12 AM",
        < 12 => $"{hour} AM",
        12 => "12 PM",
        _ => $"{hour - 12} PM",
    };
}
