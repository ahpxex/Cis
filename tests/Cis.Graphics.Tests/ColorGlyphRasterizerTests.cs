using System.Numerics;
using Cis.Graphics.Rasterization;

namespace Cis.Graphics.Tests;

/// <summary>
/// The color glyph compositor on paint sequences whose pixels follow from the COLR rules by hand: fills and clips,
/// the three gradients and their extend modes, interpolation in linear light with premultiplied alpha, layers and
/// composite modes, images, and the nesting limit.
/// </summary>
public sealed class ColorGlyphRasterizerTests
{
    /// <summary>10 x 10 pixels showing font units 0 to 1000 in both directions, y flipped so font y points up.</summary>
    private static readonly Matrix3x2 s_toPixels = new(0.01f, 0, 0, -0.01f, 0, 10);

    private static readonly Color s_red = new(1, 0, 0);
    private static readonly Color s_blue = new(0, 0, 1);

    [Fact]
    public void A_solid_fill_covers_its_clip_and_nothing_else()
    {
        // The left half of the em, filled red.
        var pixels = Render(s =>
        {
            s.PushClipRect(Rect.FromLTRB(0, 0, 500, 1000));
            s.FillSolid(GlyphColor.Palette(s_red));
            s.PopClip();
        });
        Assert.Equal((255, 0, 0, 255), Pixel(pixels, 2, 5));
        Assert.Equal((0, 0, 0, 0), Pixel(pixels, 7, 5));
    }

    [Fact]
    public void Glyph_clips_use_the_outline_and_nest_by_intersecting()
    {
        // Glyph 1 is the lower half of the em; intersected with the left half, only the lower-left quarter remains.
        var pixels = Render(s =>
        {
            s.PushClipGlyph(FakeColorTypeface.LowerHalf);
            s.PushClipRect(Rect.FromLTRB(0, 0, 500, 1000));
            s.FillSolid(GlyphColor.Palette(s_red));
            s.PopClip();
            s.PopClip();
        });
        Assert.Equal((255, 0, 0, 255), Pixel(pixels, 2, 8));
        Assert.Equal((0, 0, 0, 0), Pixel(pixels, 7, 8));
        Assert.Equal((0, 0, 0, 0), Pixel(pixels, 2, 2));
    }

    [Fact]
    public void The_foreground_color_is_the_runs_color_with_the_glyphs_alpha()
    {
        var rasterizer = new ColorGlyphRasterizer();
        var face = new FakeColorTypeface(s => s.FillSolid(GlyphColor.Foreground(0.5f)));
        var pixels = new byte[10 * 10 * 4];
        Assert.True(rasterizer.Render(face, FakeColorTypeface.Color, s_toPixels, s_blue, pixels, 10, 10, 40, out var usesForeground));
        Assert.True(usesForeground);
        Assert.Equal((0, 0, 128, 128), Pixel(pixels, 5, 5));

        face = new FakeColorTypeface(s => s.FillSolid(GlyphColor.Palette(s_red)));
        Assert.True(rasterizer.Render(face, FakeColorTypeface.Color, s_toPixels, s_blue, pixels, 10, 10, 40, out usesForeground));
        Assert.False(usesForeground);
    }

    [Fact]
    public void Gradients_interpolate_in_linear_light_with_premultiplied_alpha()
    {
        // Red to transparent blue across the em. Premultiplied, the transparent stop adds no blue: halfway is red
        // at half alpha. (Interpolating straight colors would give purple.)
        var stops = new[] { new GradientStop(0, GlyphColor.Palette(s_red)), new GradientStop(1, GlyphColor.Palette(s_blue with { A = 0 })) };
        var pixels = Render(s => s.FillLinearGradient(new Point(0, 0), new Point(1000, 0), new Point(0, 1000), stops, GradientExtend.Pad));
        var (r, g, b, a) = Pixel(pixels, 4, 5); // x = 450 units: t = 0.45
        Assert.Equal(0, b);
        Assert.Equal(0, g);
        Assert.Equal(Byte(0.55f), a);
        Assert.Equal(a, r);

        // Opaque red to opaque blue: halfway is the linear-light average, encoded back to sRGB (188, not 128).
        stops = [new GradientStop(0, GlyphColor.Palette(s_red)), new GradientStop(1, GlyphColor.Palette(s_blue))];
        pixels = Render(s => s.FillLinearGradient(new Point(50, 0), new Point(1050, 0), new Point(50, 1000), stops, GradientExtend.Pad));
        Assert.Equal((Srgb(0.5f), 0, Srgb(0.5f), 255), Pixel(pixels, 5, 5));
    }

    [Fact]
    public void A_linear_gradient_is_skewed_by_its_rotation_point()
    {
        // p2 straight up from p0: the color varies with x only. p2 to the upper right: equal colors run diagonally,
        // and the color line is p1 projected onto their perpendicular.
        var stops = new[] { new GradientStop(0, GlyphColor.Palette(new Color(0, 0, 0))), new GradientStop(1, GlyphColor.Palette(new Color(1, 1, 1))) };
        var upright = Render(s => s.FillLinearGradient(new Point(0, 0), new Point(1000, 0), new Point(0, 1000), stops, GradientExtend.Pad));
        Assert.Equal(Pixel(upright, 3, 1), Pixel(upright, 3, 8));
        var skewed = Render(s => s.FillLinearGradient(new Point(0, 0), new Point(1000, 0), new Point(1000, 1000), stops, GradientExtend.Pad));
        // The color line runs along (1, -1): t = (x - y) / 1000 in font units. Pixels (2, 7) and (3, 6) are centered
        // at (250, 250) and (350, 350), on the diagonal t = 0; pixel (7, 7) at (750, 250) has t = 0.5.
        Assert.Equal(0, Pixel(skewed, 2, 7).R);
        Assert.Equal(0, Pixel(skewed, 3, 6).R);
        Assert.Equal(Srgb(0.5f), Pixel(skewed, 7, 7).R);
    }

    [Theory]
    [InlineData(GradientExtend.Pad, 0.0f)]
    [InlineData(GradientExtend.Repeat, 0.5f)]
    [InlineData(GradientExtend.Reflect, 0.5f)]
    public void Extend_modes_continue_the_color_line(GradientExtend extend, float expected)
    {
        // Black to white over the first half of the em: at t = 1.5 (x = 750), pad stays white... and the others
        // come back to mid gray (repeat: 0.5 into a new run; reflect: 0.5 back from the end).
        var stops = new[] { new GradientStop(0, GlyphColor.Palette(new Color(0, 0, 0))), new GradientStop(1, GlyphColor.Palette(new Color(1, 1, 1))) };
        var pixels = Render(s => s.FillLinearGradient(new Point(0, 0), new Point(500, 0), new Point(0, 1000), stops, extend));
        var value = Pixel(pixels, 7, 5).R; // x = 750 units
        Assert.Equal(extend == GradientExtend.Pad ? 255 : Srgb(expected), value);
    }

    [Fact]
    public void Stops_at_one_offset_split_the_line_and_are_sorted_by_offset()
    {
        // Given out of order: blue at 1, then red and green both at 0.5. Below 0.5 the line ends in red; from 0.5 on
        // it starts at green.
        var green = new Color(0, 1, 0);
        var stops = new[]
        {
            new GradientStop(1, GlyphColor.Palette(s_blue)),
            new GradientStop(0.5f, GlyphColor.Palette(s_red)),
            new GradientStop(0.5f, GlyphColor.Palette(green)),
        };
        var pixels = Render(s => s.FillLinearGradient(new Point(0, 0), new Point(1000, 0), new Point(0, 1000), stops, GradientExtend.Pad));
        Assert.Equal((255, 0, 0, 255), Pixel(pixels, 2, 5));
        var right = Pixel(pixels, 5, 5); // t = 0.55: mostly green
        Assert.True(right.G > 200 && right.R == 0, right.ToString());
    }

    [Fact]
    public void Radial_gradients_follow_the_canvas_rule()
    {
        var stops = new[] { new GradientStop(0, GlyphColor.Palette(new Color(0, 0, 0))), new GradientStop(1, GlyphColor.Palette(new Color(1, 1, 1))) };
        // Concentric from radius 0 to 500 around the center: t is the distance over 500.
        var pixels = Render(s => s.FillRadialGradient(new Point(500, 500), 0, new Point(500, 500), 500, stops, GradientExtend.Pad));
        // Pixel (5, 4) is centered at (550, 550), 50 sqrt 2 units from the center.
        Assert.InRange(Pixel(pixels, 5, 4).R, Srgb(0.1f * MathF.Sqrt(2)) - 1, Srgb(0.1f * MathF.Sqrt(2)) + 1);
        Assert.Equal(255, Pixel(pixels, 0, 0).R);

        // Two equal circles side by side: a strip between them; above and below it nothing is painted.
        pixels = Render(s => s.FillRadialGradient(new Point(200, 500), 100, new Point(800, 500), 100, stops, GradientExtend.Pad));
        Assert.Equal(255, Pixel(pixels, 5, 5).A);
        Assert.Equal(0, Pixel(pixels, 5, 1).A);

        // Equal centers and radii paint nothing at all.
        pixels = Render(s => s.FillRadialGradient(new Point(500, 500), 100, new Point(500, 500), 100, stops, GradientExtend.Pad));
        Assert.All(pixels, b => Assert.Equal(0, b));
    }

    [Fact]
    public void Sweep_gradients_run_counter_clockwise_with_y_up()
    {
        // From 0 to 360 degrees around the center, black to white: right of the center is near 0, above it (smaller
        // pixel y, as font y points up) about a quarter, below it about three quarters.
        var stops = new[] { new GradientStop(0, GlyphColor.Palette(new Color(0, 0, 0))), new GradientStop(1, GlyphColor.Palette(new Color(1, 1, 1))) };
        var pixels = Render(s => s.FillSweepGradient(new Point(500, 500), 0, 360, stops, GradientExtend.Pad));
        var above = Pixel(pixels, 5, 1).R;
        var below = Pixel(pixels, 5, 8).R;
        Assert.InRange(above, Srgb(0.2f), Srgb(0.3f));
        Assert.InRange(below, Srgb(0.7f), Srgb(0.8f));
    }

    [Theory]
    [InlineData(CompositeMode.SourceOver, 255, 0, 0)]
    [InlineData(CompositeMode.DestinationOver, 0, 0, 255)]
    [InlineData(CompositeMode.SourceIn, 255, 0, 0)]
    [InlineData(CompositeMode.DestinationOut, 0, 0, 0)]
    [InlineData(CompositeMode.Xor, 0, 0, 0)]
    [InlineData(CompositeMode.Multiply, 0, 0, 0)]
    [InlineData(CompositeMode.Screen, 255, 0, 255)]
    [InlineData(CompositeMode.Clear, 0, 0, 0)]
    public void Layers_composite_with_their_mode(CompositeMode mode, int r, int g, int b)
    {
        // Backdrop blue, source red, both opaque over the whole em.
        var pixels = Render(s =>
        {
            s.PushLayer();
            s.FillSolid(GlyphColor.Palette(s_blue));
            s.PushLayer();
            s.FillSolid(GlyphColor.Palette(s_red));
            s.PopLayer(mode);
            s.PopLayer(CompositeMode.SourceOver);
        });
        var (pr, pg, pb, _) = Pixel(pixels, 5, 5);
        Assert.Equal((r, g, b), (pr, pg, pb));
    }

    [Fact]
    public void Images_stretch_over_their_destination_with_the_first_row_on_top()
    {
        // 2 x 2: top row red, bottom row blue, over the whole em.
        var image = new Bitmap(2, 2, [255, 0, 0, 255, 255, 0, 0, 255, 0, 0, 255, 255, 0, 0, 255, 255]);
        var pixels = Render(s => s.DrawImage(image, Rect.FromLTRB(0, 0, 1000, 1000)));
        Assert.Equal((255, 0, 0, 255), Pixel(pixels, 5, 0));
        Assert.Equal((0, 0, 255, 255), Pixel(pixels, 5, 9));
    }

    [Fact]
    public void Nesting_past_the_limit_draws_nothing_for_the_nested_part()
    {
        var pixels = Render(s =>
        {
            for (var i = 0; i < ColorGlyphRasterizer.MaxDepth + 4; i++) s.PushLayer();
            s.FillSolid(GlyphColor.Palette(s_red));
            for (var i = 0; i < ColorGlyphRasterizer.MaxDepth + 4; i++) s.PopLayer(CompositeMode.SourceOver);
            // After the balanced pops, drawing works again.
            s.PushClipRect(Rect.FromLTRB(0, 0, 100, 100));
            s.FillSolid(GlyphColor.Palette(s_blue));
            s.PopClip();
        });
        Assert.Equal((0, 0, 0, 0), Pixel(pixels, 5, 5));
        Assert.Equal((0, 0, 255, 255), Pixel(pixels, 0, 9));
    }

    [Fact]
    public void A_glyph_that_is_not_a_color_glyph_is_left_alone()
    {
        var pixels = new byte[400];
        pixels.AsSpan().Fill(7);
        Assert.False(new ColorGlyphRasterizer().Render(new FakeColorTypeface(_ => { }), FakeColorTypeface.LowerHalf, s_toPixels, s_red, pixels, 10, 10, 40, out _));
        Assert.All(pixels, b => Assert.Equal(7, b));
    }

    private static byte[] Render(Action<IColorGlyphSink> paint)
    {
        var pixels = new byte[10 * 10 * 4];
        Assert.True(new ColorGlyphRasterizer().Render(new FakeColorTypeface(paint), FakeColorTypeface.Color, s_toPixels, s_red, pixels, 10, 10, 40, out _));
        return pixels;
    }

    private static (int R, int G, int B, int A) Pixel(byte[] pixels, int x, int y)
    {
        var i = ((y * 10) + x) * 4;
        return (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
    }

    private static int Byte(float value) => (int)((value * 255) + 0.5f);

    /// <summary>A linear-light level encoded as an sRGB byte.</summary>
    private static int Srgb(float linear) =>
        Byte(linear <= 0.0031308f ? linear * 12.92f : (1.055f * MathF.Pow(linear, 1 / 2.4f)) - 0.055f);
}
