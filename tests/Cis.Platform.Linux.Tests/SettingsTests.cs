using Cis.Interop.Linux;

namespace Cis.Platform.Linux.Tests;

/// <summary>The user's settings read from what the desktop portal gives (<see cref="LinuxSettings"/>).</summary>
public class SettingsTests
{
    private const string Appearance = PortalSettings.AppearanceNamespace;
    private const string Gnome = PortalSettings.GnomeInterfaceNamespace;

    private static LinuxSettings Read(params (string Namespace, string Key, DBusValue Value)[] values)
    {
        var map = values.ToDictionary(v => (v.Namespace, v.Key), v => v.Value);
        return LinuxSettings.Read((string ns, string key, out DBusValue value) => map.TryGetValue((ns, key), out value));
    }

    [Fact]
    public void Nothing_said_is_the_defaults()
    {
        var settings = Read();
        Assert.Equal(LinuxSettings.Default, settings);
        Assert.Equal(ColorScheme.Light, settings.ColorScheme);
        Assert.Null(settings.Accent);
        Assert.Null(settings.GetSystemColors(ColorScheme.Light));
        Assert.Equal(ContrastPreference.Standard, settings.Contrast);
        Assert.False(settings.ReducesMotion);
        Assert.Equal(1, settings.TextScale);
        Assert.Equal(ScrollBarStyle.Always, settings.ScrollBarStyle);
        Assert.Equal(InputSettings.Default.CaretBlink, settings.CaretBlink);
        Assert.True(settings.PastesPrimarySelection);
    }

    [Theory]
    [InlineData(0u, ColorScheme.Light)]
    [InlineData(1u, ColorScheme.Dark)]
    [InlineData(2u, ColorScheme.Light)]
    [InlineData(7u, ColorScheme.Light)]
    public void Dark_only_when_the_user_prefers_dark(uint value, ColorScheme expected) =>
        Assert.Equal(expected, Read((Appearance, PortalSettings.ColorSchemeKey, DBusValue.UInt32(value))).ColorScheme);

    [Fact]
    public void The_accent_color_and_a_selection_of_it_over_each_scheme()
    {
        var settings = Read((Appearance, PortalSettings.AccentColorKey, DBusValue.Struct(DBusValue.Double(0.2), DBusValue.Double(0.4), DBusValue.Double(0.8))));
        Assert.Equal(new Color(0.2f, 0.4f, 0.8f), settings.Accent);
        var light = settings.GetSystemColors(ColorScheme.Light)!.Value;
        var dark = settings.GetSystemColors(ColorScheme.Dark)!.Value;
        Assert.Equal(settings.Accent, light.Accent);
        Assert.Equal(settings.Accent, dark.Accent);
        // A third of the way from the background to the accent.
        Assert.Equal(1 + ((0.2f - 1) / 3), light.TextSelection.R, 4);
        Assert.Equal(0.14f + ((0.8f - 0.14f) / 3), dark.TextSelection.B, 4);
    }

    [Fact]
    public void An_accent_out_of_range_is_none() =>
        Assert.Null(Read((Appearance, PortalSettings.AccentColorKey, DBusValue.Struct(DBusValue.Double(-1), DBusValue.Double(2), DBusValue.Double(0.5)))).Accent);

    [Fact]
    public void More_contrast_from_the_portal_or_gnome()
    {
        Assert.Equal(ContrastPreference.Increased, Read((Appearance, PortalSettings.ContrastKey, DBusValue.UInt32(1))).Contrast);
        Assert.Equal(ContrastPreference.Increased, Read((LinuxSettings.GnomeAccessibilityNamespace, LinuxSettings.HighContrastKey, DBusValue.Boolean(true))).Contrast);
        Assert.Equal(ContrastPreference.Standard, Read((Appearance, PortalSettings.ContrastKey, DBusValue.UInt32(0))).Contrast);
    }

    [Fact]
    public void Less_motion_from_gnome_or_kde()
    {
        Assert.True(Read((Gnome, PortalSettings.EnableAnimationsKey, DBusValue.Boolean(false))).ReducesMotion);
        Assert.False(Read((Gnome, PortalSettings.EnableAnimationsKey, DBusValue.Boolean(true))).ReducesMotion);
        Assert.True(Read((LinuxSettings.KdeNamespace, LinuxSettings.AnimationDurationFactorKey, DBusValue.Double(0))).ReducesMotion);
        Assert.True(Read((LinuxSettings.KdeNamespace, LinuxSettings.AnimationDurationFactorKey, DBusValue.String("0"))).ReducesMotion);
        Assert.False(Read((LinuxSettings.KdeNamespace, LinuxSettings.AnimationDurationFactorKey, DBusValue.Double(0.5))).ReducesMotion);
    }

    [Theory]
    [InlineData(1.25, 1.25f)]
    [InlineData(3.0, 3f)]
    [InlineData(0.1, 0.5f)]
    [InlineData(0.0, 1f)]
    [InlineData(double.NaN, 1f)]
    public void Text_grows_by_gnomes_factor_within_reason(double factor, float expected) =>
        Assert.Equal(expected, Read((Gnome, PortalSettings.TextScalingFactorKey, DBusValue.Double(factor))).TextScale);

    [Fact]
    public void Scroll_bars_hide_only_where_gnome_says_so()
    {
        Assert.Equal(ScrollBarStyle.Overlay, Read((Gnome, PortalSettings.OverlayScrollingKey, DBusValue.Boolean(true))).ScrollBarStyle);
        Assert.Equal(ScrollBarStyle.Always, Read((Gnome, PortalSettings.OverlayScrollingKey, DBusValue.Boolean(false))).ScrollBarStyle);
    }

    [Fact]
    public void The_caret_blinks_as_gnome_says()
    {
        Assert.Null(Read((Gnome, PortalSettings.CursorBlinkKey, DBusValue.Boolean(false))).CaretBlink);
        Assert.False(Read((Gnome, PortalSettings.PrimaryPasteKey, DBusValue.Boolean(false))).PastesPrimarySelection);
        Assert.True(Read((Gnome, PortalSettings.PrimaryPasteKey, DBusValue.Boolean(true))).PastesPrimarySelection);
        var blink = Read((Gnome, PortalSettings.CursorBlinkKey, DBusValue.Boolean(true)), (Gnome, PortalSettings.CursorBlinkTimeKey, DBusValue.Int32(1000))).CaretBlink;
        Assert.Equal(new CaretBlink(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500)), blink);
        // A cycle too short to be one is ignored.
        Assert.Equal(InputSettings.Default.CaretBlink, Read((Gnome, PortalSettings.CursorBlinkTimeKey, DBusValue.Int32(10))).CaretBlink);
    }

    [Fact]
    public void The_pointer_theme_and_size_as_gnome_says()
    {
        var settings = Read((Gnome, PortalSettings.CursorThemeKey, DBusValue.String("Adwaita")), (Gnome, PortalSettings.CursorSizeKey, DBusValue.Int32(32)));
        Assert.Equal("Adwaita", settings.CursorTheme);
        Assert.Equal(32, settings.CursorSize);
        // An empty name and a size no pointer has say nothing.
        settings = Read((Gnome, PortalSettings.CursorThemeKey, DBusValue.String("")), (Gnome, PortalSettings.CursorSizeKey, DBusValue.Int32(0)));
        Assert.Null(settings.CursorTheme);
        Assert.Null(settings.CursorSize);
    }

    [Fact]
    public void A_value_of_another_type_is_ignored()
    {
        Assert.Equal(LinuxSettings.Default, Read(
            (Gnome, PortalSettings.EnableAnimationsKey, DBusValue.String("false")),
            (Gnome, PortalSettings.TextScalingFactorKey, DBusValue.String("x")),
            (Appearance, PortalSettings.ColorSchemeKey, DBusValue.String("dark"))));
    }
}
