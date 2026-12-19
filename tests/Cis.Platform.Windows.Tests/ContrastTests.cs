using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.Tests;

/// <summary>What the user asks of contrast on Windows: a contrast theme with the system colors, or the standard look.</summary>
public class ContrastTests
{
    [Fact]
    public void A_colorref_is_read_as_its_red_green_and_blue_bytes_opaque()
    {
        Assert.Equal(Color.FromRgb(0x1A, 0xEB, 0xFF), WinContrast.FromColorRef(0x00FFEB1A));
        // The top byte isn't alpha: a system color is always opaque.
        Assert.Equal(Color.FromRgb(0x11, 0x22, 0x33), WinContrast.FromColorRef(0xFF332211));
    }

    [Fact]
    public void A_contrast_theme_on_is_its_system_colors_each_in_its_role_and_off_is_the_standard_look_read_without_them()
    {
        // High Contrast Black's colors, as GetSysColor gives them.
        var system = new Dictionary<int, uint>
        {
            [COLOR_WINDOW] = 0x000000,
            [COLOR_WINDOWTEXT] = 0xFFFFFF,
            [COLOR_HIGHLIGHT] = 0xFFEB1A,
            [COLOR_HIGHLIGHTTEXT] = 0x000000,
            [COLOR_HOTLIGHT] = 0x00FFFF,
            [COLOR_GRAYTEXT] = 0x3FF23F,
            [COLOR_BTNFACE] = 0x000000,
            [COLOR_BTNTEXT] = 0xFFFFFF,
        };
        var read = new List<int>();
        var contrast = WinContrast.From(true, index =>
        {
            read.Add(index);
            return system[index];
        });
        Assert.True(contrast.IsIncreased);
        Assert.Equal(new HighContrastColors(
            Window: Colors.Black,
            WindowText: Colors.White,
            Highlight: Color.FromRgb(0x1A, 0xEB, 0xFF),
            HighlightText: Colors.Black,
            HotLight: Color.FromRgb(0xFF, 0xFF, 0x00),
            GrayText: Color.FromRgb(0x3F, 0xF2, 0x3F),
            ButtonFace: Colors.Black,
            ButtonText: Colors.White), contrast.Colors);
        Assert.True(contrast.Colors!.Value.IsDark);
        Assert.Equal(system.Keys.Order(), read.Order());

        read.Clear();
        Assert.Equal(ContrastPreference.Standard, WinContrast.From(false, index =>
        {
            read.Add(index);
            return 0;
        }));
        Assert.Empty(read);
    }

    [Fact]
    public void The_view_reports_what_the_system_says_now()
    {
        // The user's setting isn't the test's to change: read here as the platform reads it, it agrees.
        var contrast = WinContrast.Read();
        Assert.Equal(contrast.IsIncreased, contrast.Colors is not null);
        if (contrast.Colors is { } colors) Assert.Equal(WinContrast.FromColorRef(GetSysColor(COLOR_WINDOW)), colors.Window);
    }
}
