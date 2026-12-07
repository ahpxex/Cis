using System.Numerics;

namespace Cis.Graphics.Tests;

/// <summary>
/// <see cref="ColorGlyphBounds"/> on paint sequences whose extent follows by hand. Real COLR glyphs are measured
/// against fontTools in Cis.Text's reference tests; these reach what TrueType test fonts cannot (cubic outlines,
/// images) and the edge cases.
/// </summary>
public sealed class ColorGlyphBoundsTests
{
    private static readonly GlyphColor s_red = GlyphColor.Palette(Colors.Red);

    [Fact]
    public void A_fill_covers_its_clip_glyph_measured_by_its_control_points()
    {
        // The arch peaks at 600, its control points at 800: the bounds are conservative, never short.
        Assert.Equal(Rect.FromLTRB(100, 0, 900, 800), Measure(s =>
        {
            s.PushClipGlyph(FakeColorTypeface.Curve);
            s.FillSolid(s_red);
            s.PopClip();
        }));
    }

    [Fact]
    public void Clips_are_measured_where_the_transforms_put_them()
    {
        Assert.Equal(Rect.FromLTRB(-200, 20, 0, 420), Measure(s =>
        {
            // Rotate a quarter turn counter-clockwise, then move up: the lower half (1000 x 500) stands up.
            s.PushTransform(Matrix3x2.CreateTranslation(0, 20));
            s.PushTransform(Matrix3x2.CreateRotation(MathF.PI / 2) * Matrix3x2.CreateScale(0.4f));
            s.PushClipGlyph(FakeColorTypeface.LowerHalf);
            s.FillSolid(s_red);
            s.PopClip();
            s.PopTransform();
            s.PopTransform();
        }), new RectComparer());
    }

    [Fact]
    public void Nested_clips_intersect_and_separate_fills_unite()
    {
        Assert.Equal(Rect.FromLTRB(0, 100, 700, 900), Measure(s =>
        {
            s.PushClipGlyph(FakeColorTypeface.LowerHalf);
            s.PushClipRect(Rect.FromLTRB(-50, 100, 300, 2000));
            s.FillLinearGradient(new Point(0, 0), new Point(1, 0), new Point(0, 1), [new GradientStop(0, s_red)], GradientExtend.Pad);
            s.PopClip();
            s.PopClip();
            s.PushClipRect(Rect.FromLTRB(600, 800, 700, 900));
            s.FillSweepGradient(new Point(0, 0), 0, 360, [new GradientStop(0, s_red)], GradientExtend.Repeat);
            s.PopClip();
        }));
    }

    [Fact]
    public void A_clip_rectangle_is_measured_by_its_transformed_corners()
    {
        // A 100-unit square turned 45 degrees about its corner spans 100 * sqrt(2) across.
        var bounds = Measure(s =>
        {
            s.PushTransform(Matrix3x2.CreateRotation(MathF.PI / 4));
            s.PushClipRect(Rect.FromLTRB(0, 0, 100, 100));
            s.FillRadialGradient(new Point(0, 0), 0, new Point(0, 0), 10, [new GradientStop(0, s_red)], GradientExtend.Reflect);
            s.PopClip();
            s.PopTransform();
        });
        var half = 100 / MathF.Sqrt(2);
        Assert.Equal(Rect.FromLTRB(-half, 0, half, 2 * half), bounds, new RectComparer());
    }

    [Fact]
    public void Images_contribute_where_they_land_within_their_clip()
    {
        var image = new Bitmap(1, 1, [255, 0, 0, 255]);
        Assert.Equal(Rect.FromLTRB(50, 10, 250, 410), Measure(s =>
        {
            s.PushTransform(Matrix3x2.CreateScale(2) * Matrix3x2.CreateTranslation(50, 10));
            s.DrawImage(image, Rect.FromLTRB(0, 0, 100, 200));
            s.PopTransform();
        }));
        Assert.Equal(Rect.FromLTRB(100, 0, 1000, 200), Measure(s =>
        {
            s.PushClipGlyph(FakeColorTypeface.LowerHalf);
            s.DrawImage(image, Rect.FromLTRB(100, -300, 2000, 200));
            s.PopClip();
        }));
        Assert.True(Measure(s => s.DrawImage(image, Rect.Empty)).IsEmpty);
    }

    [Fact]
    public void Fills_with_no_clip_or_an_empty_one_contribute_nothing()
    {
        Assert.True(Measure(s => s.FillSolid(s_red)).IsEmpty);
        Assert.True(Measure(s =>
        {
            s.PushClipRect(Rect.Empty);
            s.FillSolid(s_red);
            s.PopClip();
            // A clip glyph with no outline clips everything away.
            s.PushClipGlyph(FakeColorTypeface.Color);
            s.FillSolid(s_red);
            s.PopClip();
        }).IsEmpty);
    }

    [Fact]
    public void Layers_do_not_change_the_extent_and_extra_pops_are_ignored()
    {
        Assert.Equal(Rect.FromLTRB(0, 0, 1000, 500), Measure(s =>
        {
            s.PopTransform();
            s.PopClip();
            s.PushLayer();
            s.PushClipGlyph(FakeColorTypeface.LowerHalf);
            s.FillSolid(s_red);
            s.PopClip();
            s.PopLayer(CompositeMode.Multiply);
        }));
    }

    [Fact]
    public void A_glyph_that_is_not_a_color_glyph_measures_empty()
    {
        Assert.True(new ColorGlyphBounds().Measure(new FakeColorTypeface(_ => { }), FakeColorTypeface.LowerHalf, 64).IsEmpty);
    }

    private static Rect Measure(Action<IColorGlyphSink> paint) =>
        new ColorGlyphBounds().Measure(new FakeColorTypeface(paint), FakeColorTypeface.Color, 64);

    private sealed class RectComparer : IEqualityComparer<Rect>
    {
        public bool Equals(Rect a, Rect b) =>
            MathF.Abs(a.Left - b.Left) < 1e-3f && MathF.Abs(a.Top - b.Top) < 1e-3f && MathF.Abs(a.Right - b.Right) < 1e-3f && MathF.Abs(a.Bottom - b.Bottom) < 1e-3f;

        public int GetHashCode(Rect r) => 0;
    }
}
