namespace Cis.Graphics.Tests;

public class ResourceTests
{
    /// <summary>A typeface whose every glyph is a box from (0, -200) to (500, 800) font units; glyph 0 is blank.</summary>
    internal sealed class BoxTypeface : IGlyphTypeface
    {
        public int CacheId => 1;
        public float UnitsPerEm => 1000;

        public bool TryGetGlyphOutline(ushort glyphId, IPathSink sink)
        {
            if (glyphId == 0) return false;
            sink.MoveTo(new Point(0, -200));
            sink.LineTo(new Point(500, -200));
            sink.LineTo(new Point(500, 800));
            sink.LineTo(new Point(0, 800));
            sink.Close();
            return true;
        }

        public bool IsColorGlyph(ushort glyphId) => false;

        public bool TryGetColorGlyph(ushort glyphId, float pixelsPerEm, IColorGlyphSink sink) => false;

        public Rect GetGlyphBounds(ushort glyphId) => glyphId == 0 ? Rect.Empty : new Rect(0, -200, 500, 1000);
    }

    [Fact]
    public void Glyph_run_bounds_flip_font_units_to_y_down()
    {
        // 20px font: each box spans x 0..10 and y -16..4 around its baseline.
        var run = new GlyphRun(new BoxTypeface(), 20, [new GlyphPlacement(1, 0, 0), new GlyphPlacement(0, 50, 0), new GlyphPlacement(2, 10, 5)]);
        Assert.Equal(Rect.FromLTRB(0, -16, 20, 9), run.Bounds);
    }

    [Fact]
    public void Glyph_run_without_outlines_has_empty_bounds()
    {
        var run = new GlyphRun(new BoxTypeface(), 20, [new GlyphPlacement(0, 0, 0)]);
        Assert.True(run.Bounds.IsEmpty);
    }

    [Fact]
    public void Glyph_run_detects_overlapping_glyph_boxes()
    {
        // At 20px each box is 10 units wide: glyphs 10 apart touch, glyphs 5 apart overlap.
        var face = new BoxTypeface();
        Assert.False(new GlyphRun(face, 20, [new(1, 0, 0), new(1, 10, 0), new(1, 20, 0)]).HasOverlappingGlyphs);
        Assert.True(new GlyphRun(face, 20, [new(1, 0, 0), new(1, 5, 0)]).HasOverlappingGlyphs);
        Assert.True(new GlyphRun(face, 20, [new(1, 20, 0), new(1, 0, 0), new(1, 15, 0)]).HasOverlappingGlyphs);
        // Blank glyphs have no ink and never overlap anything.
        Assert.False(new GlyphRun(face, 20, [new(1, 0, 0), new(0, 2, 0)]).HasOverlappingGlyphs);
    }

    [Theory]
    [InlineData(128)]
    [InlineData(129)]
    [InlineData(5000)]
    public void Glyph_runs_of_any_length_measure_their_glyphs(int count)
    {
        // Short runs measure on the stack and long ones in a rented buffer: both see every glyph, and only those.
        var face = new BoxTypeface();
        var glyphs = Enumerable.Range(0, count).Select(i => new GlyphPlacement(1, i * 10, 0)).ToArray();
        var touching = new GlyphRun(face, 20, glyphs);
        Assert.False(touching.HasOverlappingGlyphs);
        Assert.Equal(Rect.FromLTRB(0, -16, count * 10, 4), touching.Bounds);
        glyphs[^1] = new GlyphPlacement(1, 5, 0);
        Assert.True(new GlyphRun(face, 20, glyphs).HasOverlappingGlyphs);
    }

    [Fact]
    public void Glyph_run_copies_its_glyphs()
    {
        GlyphPlacement[] buffer = [new(1, 0, 0)];
        var run = new GlyphRun(new BoxTypeface(), 20, buffer);
        buffer[0] = new GlyphPlacement(2, 99, 99);
        Assert.Equal(new GlyphPlacement(1, 0, 0), run.Glyphs[0]);
    }

    [Fact]
    public void Bitmap_copies_its_pixels()
    {
        byte[] pixels = [10, 20, 30, 255];
        var bitmap = new Bitmap(1, 1, pixels);
        pixels[0] = 0;
        Assert.Equal(10, bitmap.Pixels[0]);
    }

    [Fact]
    public void Bitmap_create_fills_in_place()
    {
        var bitmap = Bitmap.Create(2, 1, (byte)200, static (span, alpha) =>
        {
            span[3] = alpha;
            span[7] = alpha;
        });
        Assert.Equal([0, 0, 0, 200, 0, 0, 0, 200], bitmap.Pixels.ToArray());
        Assert.NotEqual(bitmap.Id, Bitmap.Create(1, 1, 0, static (_, _) => { }).Id);
    }

    [Fact]
    public void Bitmap_rejects_mismatched_buffers()
    {
        Assert.Throws<ArgumentException>(() => new Bitmap(2, 2, new byte[4]));
        Assert.Throws<ArgumentException>(() => Bitmap.FromStraightRgba(1, 1, new byte[3]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Bitmap(0, 1, []));
    }

    [Fact]
    public void Bitmap_premultiplies_straight_alpha()
    {
        var bitmap = Bitmap.FromStraightRgba(1, 1, [255, 128, 0, 128]);
        Assert.Equal([128, 64, 0, 128], bitmap.Pixels.ToArray());
    }

    [Fact]
    public void Path_bounds_are_computed_up_front()
    {
        var path = new PathBuilder().MoveTo(1, 2).QuadTo(new Point(10, -5), new Point(4, 8)).Build();
        Assert.Equal(Rect.FromLTRB(1, -5, 10, 8), path.Bounds);
    }
}
