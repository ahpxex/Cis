using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The user's settings that views and controls follow, as the desktop portal's Settings give them
/// (<see cref="PortalSettings"/>): the standard <c>org.freedesktop.appearance</c> keys every portal has, and GNOME's and
/// KDE Plasma's own where the portal passes them on. What no key says is the default each property names.
/// </summary>
/// <remarks>
/// <para>
/// Light or dark is <c>color-scheme</c>: dark when the user prefers dark, light otherwise (GNOME's "default" says no
/// preference, and its apps are light then). The accent color is <c>accent-color</c>, the same in both schemes; text
/// selection is it a third of the way over the scheme's background, as GNOME's own text selection is a translucent
/// accent.
/// </para>
/// <para>
/// More contrast is <c>contrast</c> (portal version 2), or GNOME's <c>high-contrast</c>: both make the app's own look
/// clearer, as no colors of the system's come with them (<see cref="ContrastPreference.Increased"/>).
/// </para>
/// <para>
/// Less motion is GNOME's <c>enable-animations</c> off, or KDE's animation speed at its slowest-but-instant end
/// (<c>AnimationDurationFactor</c> 0). Text grows by GNOME's <c>text-scaling-factor</c> (Large Text is 1.25). Scroll bars
/// hide while unused only where GNOME says so (<c>overlay-scrolling</c>, on by default there); other desktops show them,
/// as KDE's and the rest's toolkits do.
/// </para>
/// <para>
/// The caret blinks as GNOME says: <c>cursor-blink</c> on or off, <c>cursor-blink-time</c> the whole cycle in
/// milliseconds, half shown and half hidden. Key repeat is the compositor's (<c>wl_keyboard.repeat_info</c>), not a
/// setting read here. The middle button pastes the primary selection unless GNOME says not
/// (<c>gtk-enable-primary-paste</c>, which GTK's own fields follow). The pointer's theme and size are GNOME's <c>cursor-theme</c> and <c>cursor-size</c>, used where
/// the compositor can't show a shape by name (<see cref="WaylandCursorTheme"/>).
/// </para>
/// </remarks>
internal sealed record LinuxSettings
{
    public const string GnomeAccessibilityNamespace = "org.gnome.desktop.a11y.interface";
    public const string HighContrastKey = "high-contrast";
    public const string KdeNamespace = "org.kde.kdeglobals.KDE";
    public const string KdeIconsNamespace = "org.kde.kdeglobals.Icons";
    public const string AnimationDurationFactorKey = "AnimationDurationFactor";

    /// <summary>The namespaces read from the portal.</summary>
    public static IReadOnlyList<string> Namespaces { get; } =
        [PortalSettings.AppearanceNamespace, PortalSettings.GnomeInterfaceNamespace, GnomeAccessibilityNamespace, KdeNamespace, KdeIconsNamespace, LinuxRecentDocuments.PrivacyNamespace];

    /// <summary>What the user is taken to want where the desktop says nothing: no portal, or one that has none of these keys.</summary>
    public static LinuxSettings Default { get; } = new();

    public ColorScheme ColorScheme { get; init; } = ColorScheme.Light;

    /// <summary>The user's accent color, opaque; null when the desktop gives none.</summary>
    public Color? Accent { get; init; }

    public ContrastPreference Contrast { get; init; }

    public bool ReducesMotion { get; init; }

    public float TextScale { get; init; } = 1;

    public ScrollBarStyle ScrollBarStyle { get; init; } = ScrollBarStyle.Always;

    /// <summary>The pointer theme the desktop names (GNOME's <c>cursor-theme</c>); null when it doesn't say.</summary>
    public string? CursorTheme { get; init; }

    /// <summary>The pointer's size in pixels at scale 1 the desktop gives (GNOME's <c>cursor-size</c>); null when it doesn't say.</summary>
    public int? CursorSize { get; init; }

    /// <summary>How the caret blinks: <see cref="InputSettings.Default"/>'s when the desktop doesn't say, null when it doesn't blink.</summary>
    public CaretBlink? CaretBlink { get; init; } = InputSettings.Default.CaretBlink;

    /// <summary>Whether the middle button pastes the primary selection (<see cref="InputSettings.PastesPrimarySelection"/>).</summary>
    public bool PastesPrimarySelection { get; init; } = InputSettings.Default.PastesPrimarySelection;

    /// <summary>The colors <see cref="IPlatform.GetSystemColors"/> gives for <paramref name="scheme"/>; null without an accent color.</summary>
    public SystemColors? GetSystemColors(ColorScheme scheme)
    {
        if (Accent is not { } accent) return null;
        var background = scheme == ColorScheme.Dark ? new Color(0.14f, 0.14f, 0.14f) : new Color(1, 1, 1);
        return new SystemColors(accent, Mix(background, accent, 1 / 3f));
    }

    /// <summary>The settings <paramref name="lookup"/> gives: a value by namespace and key, false when it has none.</summary>
    public static LinuxSettings Read(TryGetSetting lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        var settings = Default;

        if (lookup(PortalSettings.AppearanceNamespace, PortalSettings.ColorSchemeKey, out var scheme))
        {
            settings = settings with { ColorScheme = PortalSettings.ParseColorScheme(scheme) == PortalColorScheme.Dark ? ColorScheme.Dark : ColorScheme.Light };
        }
        if (lookup(PortalSettings.AppearanceNamespace, PortalSettings.AccentColorKey, out var accent) && PortalSettings.ParseAccentColor(accent) is { } color)
        {
            settings = settings with { Accent = new Color((float)color.Red, (float)color.Green, (float)color.Blue) };
        }

        var high = lookup(PortalSettings.AppearanceNamespace, PortalSettings.ContrastKey, out var contrast) && PortalSettings.ParseContrast(contrast) == PortalContrast.High;
        high |= Boolean(lookup, GnomeAccessibilityNamespace, HighContrastKey) == true;
        if (high) settings = settings with { Contrast = ContrastPreference.Increased };

        var reduces = Boolean(lookup, PortalSettings.GnomeInterfaceNamespace, PortalSettings.EnableAnimationsKey) == false;
        reduces |= Number(lookup, KdeNamespace, AnimationDurationFactorKey) == 0;
        if (reduces) settings = settings with { ReducesMotion = true };

        if (Number(lookup, PortalSettings.GnomeInterfaceNamespace, PortalSettings.TextScalingFactorKey) is { } factor && double.IsFinite(factor) && factor > 0)
        {
            // Within what any desktop offers (GNOME's setting goes from 0.5 to 3).
            settings = settings with { TextScale = (float)Math.Clamp(factor, 0.5, 4) };
        }

        if (Boolean(lookup, PortalSettings.GnomeInterfaceNamespace, PortalSettings.OverlayScrollingKey) == true)
        {
            settings = settings with { ScrollBarStyle = ScrollBarStyle.Overlay };
        }

        if (lookup(PortalSettings.GnomeInterfaceNamespace, PortalSettings.CursorThemeKey, out var theme) && theme.Signature == "s" && theme.AsString() is { Length: > 0 } name)
        {
            settings = settings with { CursorTheme = name };
        }
        if (Number(lookup, PortalSettings.GnomeInterfaceNamespace, PortalSettings.CursorSizeKey) is { } pixels && pixels is >= 1 and <= 256)
        {
            settings = settings with { CursorSize = (int)pixels };
        }

        if (Boolean(lookup, PortalSettings.GnomeInterfaceNamespace, PortalSettings.CursorBlinkKey) == false)
        {
            settings = settings with { CaretBlink = null };
        }
        else if (Number(lookup, PortalSettings.GnomeInterfaceNamespace, PortalSettings.CursorBlinkTimeKey) is { } cycle && double.IsFinite(cycle) && cycle >= 100)
        {
            var half = TimeSpan.FromMilliseconds(Math.Min(cycle, 10_000) / 2);
            settings = settings with { CaretBlink = new CaretBlink(half, half) };
        }
        if (Boolean(lookup, PortalSettings.GnomeInterfaceNamespace, PortalSettings.PrimaryPasteKey) == false)
        {
            settings = settings with { PastesPrimarySelection = false };
        }
        return settings;
    }

    /// <summary>A setting by namespace and key; false when there is none.</summary>
    public delegate bool TryGetSetting(string @namespace, string key, out DBusValue value);

    private static bool? Boolean(TryGetSetting lookup, string @namespace, string key) =>
        lookup(@namespace, key, out var value) && value.Signature == "b" ? value.AsBoolean() : null;

    /// <summary>A number of any of D-Bus's numeric types (GNOME's are doubles and integers, KDE's are what its file holds).</summary>
    private static double? Number(TryGetSetting lookup, string @namespace, string key)
    {
        if (!lookup(@namespace, key, out var value)) return null;
        return value.Signature switch
        {
            "d" => value.AsDouble(),
            "i" => value.AsInt32(),
            "u" => value.AsUInt32(),
            "x" => value.AsInt64(),
            "t" => value.AsUInt64(),
            "n" => value.AsInt16(),
            "q" => value.AsUInt16(),
            "y" => value.AsByte(),
            "s" => double.TryParse(value.AsString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : null,
            _ => null,
        };
    }

    private static Color Mix(Color under, Color over, float amount) => new(
        under.R + ((over.R - under.R) * amount),
        under.G + ((over.G - under.G) * amount),
        under.B + ((over.B - under.B) * amount));
}
