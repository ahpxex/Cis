namespace Cis.Core.Tests;

public class GeometryTests
{
    [Fact]
    public void Rect_intersect_and_union()
    {
        var a = new Rect(0, 0, 10, 10);
        var b = new Rect(5, 5, 10, 10);
        Assert.Equal(new Rect(5, 5, 5, 5), a.Intersect(b));
        Assert.Equal(new Rect(0, 0, 15, 15), a.Union(b));
        Assert.True(a.Intersect(new Rect(20, 20, 1, 1)).IsEmpty);
    }

    [Fact]
    public void Rect_contains_is_half_open()
    {
        var r = new Rect(0, 0, 10, 10);
        Assert.True(r.Contains(new Point(0, 0)));
        Assert.False(r.Contains(new Point(10, 5)));
    }

    [Fact]
    public void CornerRadius_clamps_like_css()
    {
        var r = new CornerRadius(50).ClampTo(new Size(40, 100));
        Assert.Equal(20f, r.TopLeft, 3);
        Assert.Equal(20f, r.BottomRight, 3);
    }

    [Theory]
    [InlineData("#fff", 1f, 1f, 1f, 1f)]
    [InlineData("#00000080", 0f, 0f, 0f, 128 / 255f)]
    [InlineData("336699", 0x33 / 255f, 0x66 / 255f, 0x99 / 255f, 1f)]
    public void Color_parses_hex(string hex, float r, float g, float b, float a)
    {
        var c = Color.Parse(hex);
        Assert.Equal(r, c.R, 4);
        Assert.Equal(g, c.G, 4);
        Assert.Equal(b, c.B, 4);
        Assert.Equal(a, c.A, 4);
    }

    [Fact]
    public void Color_hsl_primary()
    {
        var red = Color.FromHsl(0, 1, 0.5f);
        Assert.Equal(1f, red.R, 4);
        Assert.Equal(0f, red.G, 4);
        var blue = Color.FromHsl(240, 1, 0.5f);
        Assert.Equal(1f, blue.B, 4);
    }

    [Fact]
    public void Color_contrast_is_as_WCAG_defines_it()
    {
        Assert.Equal(0f, Colors.Black.RelativeLuminance, 5);
        Assert.Equal(1f, Colors.White.RelativeLuminance, 5);
        Assert.Equal(21f, Color.ContrastRatio(Colors.Black, Colors.White), 3);
        Assert.Equal(21f, Color.ContrastRatio(Colors.White, Colors.Black), 3);
        Assert.Equal(1f, Color.ContrastRatio(Colors.Red, Colors.Red), 5);
        // #767676 is the lightest gray with 4.5:1 on white; #777777 falls just short.
        Assert.Equal(4.54f, Color.ContrastRatio(Color.Parse("#767676"), Colors.White), 2);
        Assert.True(Color.ContrastRatio(Color.Parse("#777777"), Colors.White) < 4.5f);
        // Pure red, green and blue on black, by their weights.
        Assert.Equal(5.25f, Color.ContrastRatio(Color.FromRgb(255, 0, 0), Colors.Black), 2);
        Assert.Equal(15.3f, Color.ContrastRatio(Color.FromRgb(0, 255, 0), Colors.Black), 1);
        Assert.Equal(2.44f, Color.ContrastRatio(Color.FromRgb(0, 0, 255), Colors.Black), 2);
    }
}
