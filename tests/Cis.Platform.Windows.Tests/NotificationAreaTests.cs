using Cis.Graphics;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows.Tests;

/// <summary>A notification icon's parts that need no running platform: its tooltip, and its template icon fitted to the notification area's size.</summary>
public sealed class NotificationAreaTests
{
    [Theory]
    [InlineData("Due Today", "5", "Due Today: 5")]
    [InlineData("Due Today", "", "Due Today")]
    [InlineData("", "5", "5")]
    [InlineData("Same", "Same", "Same")]
    [InlineData("", "", "Cis Example")]
    public void The_tooltip_is_the_one_given_then_the_text(string toolTip, string text, string expected) =>
        Assert.Equal(expected, WinStatusItem.ToolTipOf(toolTip, text, "Cis Example"));

    [Fact]
    public void A_long_tooltip_is_cut_to_what_the_shell_keeps()
    {
        var tip = WinStatusItem.ToolTipOf(new string('a', 200), "", "App");
        Assert.Equal(127, tip.Length);
        Assert.EndsWith("…", tip, StringComparison.Ordinal);
    }

    [Fact]
    public void A_template_shrinks_to_the_icon_by_its_coverage()
    {
        var full = Square(32, 32, 255);
        Assert.All(WinStatusItem.Coverage(full, 16), alpha => Assert.Equal(255, alpha));
        Assert.All(WinStatusItem.Coverage(full, 24), alpha => Assert.Equal(255, alpha));
        // Half covered in a checkerboard: half everywhere, shrunk by area.
        var checkers = Bitmap.Create(32, 32, 0, static (pixels, _) =>
        {
            for (var i = 0; i < 32 * 32; i++) pixels[(i * 4) + 3] = (byte)(((i % 32) + (i / 32)) % 2 == 0 ? 255 : 0);
        });
        Assert.All(WinStatusItem.Coverage(checkers, 16), alpha => Assert.Equal(128, alpha));
    }

    [Fact]
    public void A_template_not_square_is_fitted_and_centered_and_a_small_one_grows()
    {
        var wide = Square(32, 16, 255);
        var coverage = WinStatusItem.Coverage(wide, 16);
        // 16 × 8, rows 4 to 11.
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 16; x++) Assert.Equal(y is >= 4 and < 12 ? 255 : 0, coverage[(y * 16) + x]);
        }
        Assert.All(WinStatusItem.Coverage(Square(8, 8, 200), 20), alpha => Assert.Equal(200, alpha));
    }

    [Fact]
    public void The_icon_is_made_for_either_taskbar()
    {
        foreach (var light in (bool[])[true, false])
        {
            var icon = WinStatusItem.TemplateIcon(Square(32, 32, 255), 16, light);
            Assert.NotEqual(0, icon);
            Assert.NotEqual(0, Taskbar.DestroyIcon(icon));
        }
    }

    [Fact]
    public void A_partly_covered_template_pixel_draws_in_the_taskbars_color_at_its_coverage()
    {
        // White for a dark taskbar: half covered, mid gray over black, not the quarter a premultiplied pixel gives.
        var icon = WinStatusItem.TemplateIcon(Square(4, 4, 128), 4, lightTaskbar: false);
        try
        {
            Assert.InRange(IconDrawing.DrawOverBlack(icon, 4) & 0xFFu, 126u, 130u);
        }
        finally
        {
            _ = Taskbar.DestroyIcon(icon);
        }
    }

    private static Bitmap Square(int width, int height, byte alpha) =>
        Bitmap.Create(width, height, alpha, static (pixels, a) =>
        {
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = a;
        });
}
