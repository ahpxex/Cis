using System.Numerics;
using Cis.Graphics.Rasterization;

namespace Cis.Graphics.Tests;

public class RasterizerTests
{
    private static byte[] Fill(Path path, int w, int h, Matrix3x2? transform = null, StrokeStyle? stroke = null)
    {
        var r = new CoverageRasterizer();
        r.Reset(w, h);
        if (stroke is { } s)
        {
            foreach (var poly in Stroker.Stroke(Flattener.Flatten(path, Matrix3x2.Identity, 0.05f), s, 0.05f))
                r.AddPolygon(poly);
        }
        else
        {
            r.AddPolylines(Flattener.Flatten(path, transform ?? Matrix3x2.Identity, 0.005f));
        }
        var dst = new byte[w * h];
        r.Resolve(dst, w, stroke is null ? path.FillRule : FillRule.NonZero);
        return dst;
    }

    private static double TotalCoverage(byte[] mask) => mask.Sum(b => b / 255.0);

    [Theory]
    [InlineData(9, 40)]
    [InlineData(0, 27)]
    [InlineData(6, 31)]
    [InlineData(17, 23)]
    public void Rasterizing_a_window_matches_the_same_pixels_of_a_full_rasterization(int x0, int x1)
    {
        // A star whose edges cross both window borders at many slopes.
        var star = new PathBuilder().MoveTo(20, 1).LineTo(25, 38).LineTo(2, 14).LineTo(38, 14).LineTo(14, 38).Close().Build();
        var full = Fill(star, 40, 40);

        // Rasterize only columns x0..x1: edges cross the window's left border, right border, or both.
        var width = x1 - x0;
        var window = Fill(star, width, 40, Matrix3x2.CreateTranslation(-x0, 0));
        for (var y = 0; y < 40; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                Assert.InRange(window[y * width + (x - x0)] - full[y * 40 + x], -1, 1);
            }
        }
    }

    [Fact]
    public void Pixel_aligned_square_has_full_interior_and_no_bleed()
    {
        var mask = Fill(Path.Rectangle(new Rect(2, 2, 4, 4)), 8, 8);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var expected = x is >= 2 and < 6 && y is >= 2 and < 6 ? (byte)255 : (byte)0;
                Assert.Equal(expected, mask[y * 8 + x]);
            }
        }
    }

    [Fact]
    public void Half_pixel_edges_produce_half_coverage()
    {
        var mask = Fill(Path.Rectangle(new Rect(1.5f, 1, 2, 1)), 5, 3);
        Assert.InRange(mask[1 * 5 + 1], 126, 129);
        Assert.Equal(255, mask[1 * 5 + 2]);
        Assert.InRange(mask[1 * 5 + 3], 126, 129);
    }

    [Fact]
    public void Circle_area_matches_pi_r_squared()
    {
        var mask = Fill(Path.Circle(new Point(20, 20), 15), 40, 40);
        Assert.Equal(Math.PI * 15 * 15, TotalCoverage(mask), 1.0);
    }

    [Fact]
    public void Triangle_area_is_exact()
    {
        var path = new PathBuilder().MoveTo(1.3f, 1.1f).LineTo(17.7f, 4.2f).LineTo(6.1f, 15.9f).Close().Build();
        var expected = Math.Abs((17.7 - 1.3) * (15.9 - 1.1) - (6.1 - 1.3) * (4.2 - 1.1)) / 2;
        Assert.Equal(expected, TotalCoverage(Fill(path, 20, 20)), 0.1);
    }

    [Fact]
    public void Even_odd_leaves_hole_and_non_zero_fills_it()
    {
        Path Build(FillRule rule) => new PathBuilder().SetFillRule(rule)
            .AddRect(new Rect(0, 0, 10, 10))
            .AddRect(new Rect(3, 3, 4, 4)) // same winding as the outer rect
            .Build();
        Assert.Equal(0, Fill(Build(FillRule.EvenOdd), 10, 10)[5 * 10 + 5]);
        Assert.Equal(255, Fill(Build(FillRule.NonZero), 10, 10)[5 * 10 + 5]);
    }

    [Fact]
    public void Geometry_outside_the_canvas_is_clipped_without_artifacts()
    {
        var mask = Fill(Path.Rectangle(new Rect(-5, -5, 8, 8)), 6, 6);
        Assert.Equal(255, mask[0]);
        Assert.Equal(255, mask[2 * 6 + 2]);
        Assert.Equal(0, mask[3 * 6 + 3]);
        Assert.Equal(0, mask[5]);
    }

    [Fact]
    public void Stroke_of_horizontal_line_covers_width()
    {
        var line = new PathBuilder().MoveTo(2, 5).LineTo(18, 5).Build();
        var mask = Fill(line, 20, 10, stroke: new StrokeStyle(2));
        Assert.Equal(16 * 2, TotalCoverage(mask), 0.1);
        var square = Fill(line, 20, 10, stroke: new StrokeStyle(2, LineCap.Square));
        Assert.Equal(18 * 2, TotalCoverage(square), 0.1);
    }

    [Fact]
    public void Closed_square_stroke_with_miter_joins_is_a_frame()
    {
        var mask = Fill(Path.Rectangle(new Rect(4, 4, 10, 10)), 20, 20, stroke: new StrokeStyle(2, Join: LineJoin.Miter));
        // Outer 12x12 minus inner 8x8.
        Assert.Equal(12 * 12 - 8 * 8, TotalCoverage(mask), 0.2);
        Assert.Equal(0, mask[9 * 20 + 9]);
    }

    [Fact]
    public void Svg_arc_semicircle_has_correct_area()
    {
        var path = new PathBuilder().MoveTo(5, 20).ArcTo(10, 10, 0, false, true, new Point(25, 20)).Close().Build();
        Assert.Equal(Math.PI * 100 / 2, TotalCoverage(Fill(path, 30, 30)), 0.3);
    }
}
