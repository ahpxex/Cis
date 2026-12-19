using Cis.Interop.Windows;
using Microsoft.Win32;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// The user's settings a view follows, read as Windows has them: each agrees with where the system keeps it, read here
/// another way (the registry rather than <c>UISettings</c>: the mode for apps, the accent's shades in Explorer's palette,
/// the scroll bar setting, the text size; the system parameter); a broadcast of a change that changed nothing tells no one; and the
/// frame is drawn in the mode the app asks for, else in the user's. The settings themselves aren't switched: a test
/// doesn't change the user's system (switching them for real was checked by hand, see the roadmap).
/// </summary>
internal sealed partial class WindowScript
{
    private unsafe void UserSettings(WinView view)
    {
        Step("the user's settings");
        // While a contrast theme is on, the system answers with its colors: its mode is the theme's (dark where its text
        // is lighter than its windows), and the accent's shades are all its highlight.
        var contrast = HighContrast(view);
        var appsLight = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", null);
        var scheme = contrast is { } theme
            ? Luminance(theme.WindowText) > Luminance(theme.Window) ? ColorScheme.Dark : ColorScheme.Light
            : appsLight is 0 ? ColorScheme.Dark : ColorScheme.Light;
        Check(view.ColorScheme == scheme, contrast is null
            ? $"the view's color scheme is the user's mode for apps: {view.ColorScheme}, AppsUseLightTheme {appsLight ?? "(none)"}"
            : $"the view's color scheme is the contrast theme's: {view.ColorScheme}, {contrast}");
        var animates = 1;
        _ = SystemParametersInfoW(SPI_GETCLIENTAREAANIMATION, 0, &animates, 0);
        Check(view.ReducesMotion == (animates == 0), $"it reduces motion as Animation effects say: {view.ReducesMotion}, animations {animates}");
        var dynamic = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Accessibility", "DynamicScrollbars", null);
        var style = dynamic is 0 ? ScrollBarStyle.Always : ScrollBarStyle.Overlay;
        Check(view.ScrollBarStyle == style, $"its scroll bars show as Always show scrollbars says: {view.ScrollBarStyle}, DynamicScrollbars {dynamic ?? "(none, hiding)"}");
        // Text size as the registry keeps it: a percentage, absent while it is the standard 100.
        var textSize = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Accessibility", "TextScaleFactor", null);
        var percent = textSize is int kept ? kept : 100;
        Check(MathF.Abs(view.TextScale - (percent / 100f)) < 0.005f,
            $"its text scale is Text size's: {view.TextScale}, TextScaleFactor {textSize ?? "(none, 100)"}");

        var light = _platform!.GetSystemColors(ColorScheme.Light);
        var dark = _platform.GetSystemColors(ColorScheme.Dark);
        if (contrast is { } shown)
        {
            Check(light is { } hl && dark is { } hd && hl.Accent == shown.Highlight && hd.Accent == shown.Highlight,
                $"the accent is the contrast theme's highlight, in either mode: {light}, {dark}, {shown}");
            NotChecked("the accent's shades against Explorer's: a contrast theme is on, whose highlight they all are");
        }
        else
        {
            AccentShades(light, dark);
        }

        // As the system broadcasts a change, though nothing changed.
        _settingsHeard.Clear();
        var hidden = ((WinPlatform)_platform).HiddenWindow;
        fixed (char* area = "ImmersiveColorSet")
        {
            _ = SendMessageW(hidden, WM_SETTINGCHANGE, 0, (nint)area);
        }
        _ = SendMessageW(hidden, WM_SETTINGCHANGE, SPI_SETCLIENTAREAANIMATION, 0);
        _ = SendMessageW(hidden, WM_SETTINGCHANGE, SPI_SETHIGHCONTRAST, 0);
        _ = SendMessageW(hidden, WM_SYSCOLORCHANGE, 0, 0);
        Check(_settingsHeard.Count == 0, $"a broadcast that changed nothing tells no one: {string.Join(", ", _settingsHeard)}");

        // The frame: dark while the app asks for dark, the user's mode again once it no longer asks.
        if (FrameIsDark(view) is not { } frameDark)
        {
            NotChecked("the frame's mode: the DWM doesn't say what DWMWA_USE_IMMERSIVE_DARK_MODE is set to");
            return;
        }
        Check(frameDark == (scheme == ColorScheme.Dark), $"the frame is drawn in the user's mode: {(frameDark ? "dark" : "light")}");
        var other = scheme == ColorScheme.Dark ? ColorScheme.Light : ColorScheme.Dark;
        view.SetAppearance(other);
        Check(FrameIsDark(view) == (other == ColorScheme.Dark) && view.ColorScheme == scheme && _settingsHeard.Count == 0,
            $"the app's appearance draws it {other}, the view's color scheme still the user's, nothing told: {view.ColorScheme}, {string.Join(", ", _settingsHeard)}");
        view.SetAppearance(null);
        Check(FrameIsDark(view) == (scheme == ColorScheme.Dark), "without it, the frame is in the user's mode again");
    }

    /// <summary>The accent's shades as the system gives them, without a contrast theme: the user's accent, lighter in dark mode, as Explorer keeps them.</summary>
    private void AccentShades(SystemColors? light, SystemColors? dark)
    {
        Check(light is { } l && dark is { } d && l.Accent.A == 1 && d.Accent.A == 1 && Luminance(d.Accent) > Luminance(l.Accent),
            $"the accent is the user's, lighter in dark mode: {light}, {dark}");
        Check(light is { } lightColors && Luminance(lightColors.TextSelection) > 0.5 && dark is { } darkColors && Luminance(darkColors.TextSelection) < 0.2,
            $"and the highlight behind selected text pale in light mode, deep in dark: {light?.TextSelection}, {dark?.TextSelection}");
        // The shades as Explorer keeps them: lightest to darkest, four bytes each (red, green, blue, unused).
        if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", null) is byte[] { Length: >= 28 } palette)
        {
            Color Shade(int index) => Color.FromRgba(palette[index * 4], palette[(index * 4) + 1], palette[(index * 4) + 2], 255);
            Check(light is { } lp && dark is { } dp && lp.Accent == Shade(4) && lp.TextSelection == Shade(0) && dp.Accent == Shade(1) && dp.TextSelection == Shade(6),
                $"they're the shades of the accent Explorer keeps (light: the first darker shade and the lightest, dark: the second lighter and the darkest): {light}, {dark}, palette {Convert.ToHexString(palette)}");
        }
        else
        {
            NotChecked("the accent's shades against Explorer's: the registry has no AccentPalette");
        }
    }

    /// <summary>
    /// Whether a contrast theme is on, as the registry keeps it (the <c>Flags</c> of <c>Control Panel\Accessibility\HighContrast</c>,
    /// <c>HCF_HIGHCONTRASTON</c> its lowest bit), and its colors as <c>Control Panel\Colors</c> keeps them ("R G B"),
    /// which the system colors are while it is on: the view reports the same. The theme's colors while one is on.
    /// </summary>
    private HighContrastColors? HighContrast(WinView view)
    {
        var flags = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Accessibility\HighContrast", "Flags", null) as string;
        var on = int.TryParse(flags, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var bits) && (bits & 1) != 0;
        Check(view.Contrast.IsIncreased == on && (view.Contrast.Colors is not null) == on,
            $"the view reports a contrast theme as the registry has it: {view.Contrast}, HighContrast Flags {flags ?? "(none)"}");
        if (!on || view.Contrast.Colors is not { } colors)
        {
            NotChecked("a contrast theme's colors: none is on (turning one on is the user's, checked by hand)");
            return null;
        }
        static Color? Kept(string name) =>
            Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Colors", name, null) is string { } value
            && value.Split(' ') is [var r, var g, var b]
                ? Color.FromRgb(byte.Parse(r, System.Globalization.CultureInfo.InvariantCulture), byte.Parse(g, System.Globalization.CultureInfo.InvariantCulture), byte.Parse(b, System.Globalization.CultureInfo.InvariantCulture))
                : null;
        Check(Kept("Window") == colors.Window && Kept("WindowText") == colors.WindowText && Kept("Hilight") == colors.Highlight
            && Kept("HilightText") == colors.HighlightText && Kept("HotTrackingColor") == colors.HotLight && Kept("GrayText") == colors.GrayText
            && Kept("ButtonFace") == colors.ButtonFace && Kept("ButtonText") == colors.ButtonText,
            $"its colors are the theme's, as Control Panel\\Colors keeps them: {colors}");
        return colors;
    }

    /// <summary>Whether the DWM draws the window's frame dark; null where it doesn't say.</summary>
    private static unsafe bool? FrameIsDark(WinView view)
    {
        var dark = 0;
        return Dwm.DwmGetWindowAttribute(view.Handle, Dwm.DWMWA_USE_IMMERSIVE_DARK_MODE, &dark, sizeof(int)) >= 0 ? dark != 0 : null;
    }

    private static float Luminance(Color color) => (0.2126f * color.R) + (0.7152f * color.G) + (0.0722f * color.B);
}
