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

    /// <summary>
    /// Random polygons (some reaching past the canvas on every side, some with edges on its right border, some small
    /// enough to leave most cells empty) resolve to the bytes of summing every cell of each row, under both rules.
    /// </summary>
    [Theory]
    [InlineData(FillRule.NonZero)]
    [InlineData(FillRule.EvenOdd)]
    public void Resolving_gives_the_bytes_of_summing_every_cell(FillRule rule)
    {
        var random = new Random(11);
        var r = new CoverageRasterizer();
        for (var round = 0; round < 400; round++)
        {
            int w = random.Next(1, 90), h = random.Next(1, 60);
            r.Reset(w, h);
            for (var polygon = random.Next(1, 4); polygon > 0; polygon--)
            {
                var spread = random.Next(3) switch { 0 => 0.2f, 1 => 1f, _ => 1.5f };
                var points = new Point[random.Next(3, 9)];
                for (var i = 0; i < points.Length; i++)
                {
                    var x = random.Next(8) == 0 ? w : (float)(((random.NextDouble() - 0.5) * spread + 0.5) * w);
                    points[i] = new Point(x, (float)(((random.NextDouble() - 0.5) * spread + 0.5) * h));
                }
                r.AddPolygon(points);
            }
            var expected = Definition(r.Cells, w, h, rule);
            var actual = new byte[w * h];
            r.Resolve(actual, w, rule);
            Assert.Equal(expected, actual);
        }

        static byte[] Definition(ReadOnlySpan<float> cells, int w, int h, FillRule rule)
        {
            var bytes = new byte[w * h];
            for (var y = 0; y < h; y++)
            {
                float acc = 0;
                for (var x = 0; x < w; x++)
                {
                    acc += cells[(y * (w + 2)) + x];
                    float cov;
                    if (rule == FillRule.NonZero)
                    {
                        cov = MathF.Min(1f, MathF.Abs(acc));
                    }
                    else
                    {
                        var m = MathF.Abs(acc) % 2f;
                        cov = m > 1f ? 2f - m : m;
                    }
                    bytes[(y * w) + x] = (byte)(cov * 255f + 0.5f);
                }
            }
            return bytes;
        }
    }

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

    [Theory]
    [InlineData(0.1f)]
    [InlineData(-0.37f)]
    [InlineData(3e-4f)]
    public void Edges_from_far_outside_the_canvas_cover_only_their_part_inside(float slope)
    {
        // A slanted band 4 pixels wide whose corners lie ten million pixels above and below the canvas: every row of
        // the canvas holds exactly 4 pixels of it, however the long edges round on their way in.
        const float Far = 1e7f;
        var r = new CoverageRasterizer();
        r.Reset(16, 16);
        r.AddPolygon([new(6 - (slope * Far), -Far), new(10 - (slope * Far), -Far), new(10 + (slope * Far), Far), new(6 + (slope * Far), Far)]);
        var mask = new byte[16 * 16];
        r.Resolve(mask, 16, FillRule.NonZero);
        for (var y = 0; y < 16; y++)
        {
            var row = mask.AsSpan(y * 16, 16).ToArray().Sum(b => b / 255.0);
            Assert.InRange(row, 3.9, 4.1);
        }
    }

    [Fact]
    public void Edges_that_are_not_finite_are_dropped()
    {
        var r = new CoverageRasterizer();
        r.Reset(8, 8);
        r.AddPolygon([new(1, 1), new(float.NaN, 5), new(float.PositiveInfinity, float.NegativeInfinity), new(7, float.NaN)]);
        r.AddLine(new Point(float.MaxValue, -float.MaxValue), new Point(-float.MaxValue, float.MaxValue));
        var mask = new byte[8 * 8];
        r.Resolve(mask, 8, FillRule.NonZero);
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

    private static byte[] Stream(Action<IPathSink> outline, int w, int h, FillRule rule, Matrix3x2? transform = null)
    {
        var r = new CoverageRasterizer();
        r.Reset(w, h);
        var sink = new RasterizerSink();
        sink.Begin(r, transform ?? Matrix3x2.Identity, 0.005f);
        outline(sink);
        sink.End();
        var dst = new byte[w * h];
        r.Resolve(dst, w, rule);
        return dst;
    }

    [Fact]
    public void Streaming_an_outline_matches_flattening_it_first()
    {
        // Quads, cubics, a contour left open and a contour closed explicitly, under a rotation.
        var path = new PathBuilder()
            .MoveTo(4, 4).QuadTo(new(30, 0), new(36, 20)).CubicTo(new(30, 40), new(10, 30), new(6, 36))
            .MoveTo(12, 12).LineTo(24, 14).CubicTo(new(26, 20), new(20, 26), new(14, 22)).Close()
            .Build();
        var transform = Matrix3x2.CreateRotation(0.3f, new Vector2(20, 20));
        Assert.Equal(Fill(path, 40, 40, transform), Stream(path.Replay, 40, 40, path.FillRule, transform));
    }

    [Fact]
    public void Writing_to_a_sink_before_begin_is_rejected()
    {
        Assert.Throws<InvalidOperationException>(() => new RasterizerSink().LineTo(new Point(1, 1)));
    }

    [Theory]
    [InlineData(LineCap.Butt, 20)]
    [InlineData(LineCap.Square, 24)]
    [InlineData(LineCap.Round, 20 + MathF.PI)]
    public void Line_outlines_cover_their_body_and_caps(LineCap cap, float area)
    {
        var mask = Stream(s => Outlines.AddLine(s, new Point(5, 8), new Point(15, 8), 2, cap), 20, 16, FillRule.NonZero);
        Assert.Equal(area, TotalCoverage(mask), 1);
    }

    [Fact]
    public void Zero_length_lines_draw_only_with_caps()
    {
        Assert.Equal(0, TotalCoverage(Stream(s => Outlines.AddLine(s, new Point(5, 5), new Point(5, 5), 4, LineCap.Butt), 10, 10, FillRule.NonZero)));
        Assert.Equal(16, TotalCoverage(Stream(s => Outlines.AddLine(s, new Point(5, 5), new Point(5, 5), 4, LineCap.Square), 10, 10, FillRule.NonZero)), 1);
    }

    /// <summary>
    /// Areas within a fifth of a pixel: curves are flattened to within a tenth of one, a little inside, and coverage is
    /// kept in bytes.
    /// </summary>
    /// <remarks>A third of a turn of a band 4 wide around radius 10, and its caps: square ones a half width square each, round ones a disc between them.</remarks>
    [Theory]
    [InlineData(LineCap.Butt, 0f)]
    [InlineData(LineCap.Square, 2 * 2 * 4f)]
    [InlineData(LineCap.Round, MathF.PI * 4)]
    public void Arc_outlines_cover_their_band_and_caps(LineCap cap, float caps)
    {
        var band = MathF.Tau / 3 / 2 * ((12 * 12) - (8 * 8));
        var turning = Stream(s => Outlines.AddArc(s, new Point(16, 16), 10, 4, 0.5f, MathF.Tau / 3, cap), 32, 32, FillRule.NonZero);
        Assert.Equal(band + caps, TotalCoverage(turning), tolerance: 0.2);
        // The other way round covers as much, mirrored.
        var back = Stream(s => Outlines.AddArc(s, new Point(16, 16), 10, 4, 0.5f + (MathF.Tau / 3), -MathF.Tau / 3, cap), 32, 32, FillRule.NonZero);
        Assert.Equal(TotalCoverage(turning), TotalCoverage(back), tolerance: 0.2);
    }

    [Fact]
    public void A_whole_turn_is_a_ring_and_caps_that_meet_cover_once()
    {
        var ring = Stream(s => Outlines.AddArc(s, new Point(16, 16), 10, 4, 1, MathF.Tau * 1.5f, LineCap.Round), 32, 32, FillRule.NonZero);
        Assert.Equal(MathF.PI * ((12 * 12) - (8 * 8)), TotalCoverage(ring), tolerance: 0.2);
        Assert.Equal(0, ring[(16 * 32) + 16]);
        // Round caps across a gap narrower than the band overlap, wound the same way: covered once, so nothing is
        // darker than full coverage and the total is the ring's less the gap the caps leave.
        var closing = Stream(s => Outlines.AddArc(s, new Point(16, 16), 10, 4, 0, MathF.Tau - 0.05f, LineCap.Round), 32, 32, FillRule.NonZero);
        Assert.True(TotalCoverage(closing) <= TotalCoverage(ring) + 0.5f);
        Assert.True(TotalCoverage(closing) > TotalCoverage(ring) - 1);
    }

    [Fact]
    public void A_zero_sweep_draws_a_dot_only_with_caps_and_a_band_wider_than_the_circle_is_narrowed_to_it()
    {
        Assert.Equal(0, TotalCoverage(Stream(s => Outlines.AddArc(s, new Point(16, 16), 10, 4, 1, 0, LineCap.Butt), 32, 32, FillRule.NonZero)));
        Assert.Equal(MathF.PI * 4, TotalCoverage(Stream(s => Outlines.AddArc(s, new Point(16, 16), 10, 4, 1, 0, LineCap.Round), 32, 32, FillRule.NonZero)), tolerance: 0.2);
        // A quarter as wide as the diameter: a quarter disc of twice the radius.
        var sector = Stream(s => Outlines.AddArc(s, new Point(16, 16), 6, 40, 0, MathF.PI / 2, LineCap.Butt), 32, 32, FillRule.NonZero);
        Assert.Equal(MathF.PI * 12 * 12 / 4, TotalCoverage(sector), tolerance: 0.2);
    }

    [Fact]
    public void Border_outline_covers_the_band_inside_the_rectangle()
    {
        var mask = Stream(s => Outlines.AddBorder(s, new Rect(2, 2, 10, 10), default, 2), 14, 14, FillRule.EvenOdd);
        Assert.Equal(100 - 36, TotalCoverage(mask), 1);
        Assert.Equal(0, mask[7 * 14 + 7]);
        Assert.Equal(255, mask[2 * 14 + 7]);

        // Wider than half the rectangle: the band fills it.
        var full = Stream(s => Outlines.AddBorder(s, new Rect(2, 2, 10, 10), 3, 6), 14, 14, FillRule.EvenOdd);
        var disc = Stream(s => Outlines.AddRoundedRect(s, new Rect(2, 2, 10, 10), 3), 14, 14, FillRule.NonZero);
        Assert.Equal(disc, full);
    }
}
