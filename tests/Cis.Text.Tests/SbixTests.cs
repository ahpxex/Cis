using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;

namespace Cis.Text.Tests;

/// <summary>
/// sbix bitmap glyphs: <c>Synthetic/sbix.ttf</c> drawn as CoreText draws it (<c>Reference/render_sbix.swift</c>),
/// the paint operations behind that, and tables that are malformed.
/// </summary>
public sealed class SbixTests
{
    private const int Canvas = 400, Origin = 200;

    private const ushort Plain = 1, Boxed = 2, BoxedOffset = 3, Dupe = 4, DupeChain = 5, DupeCycle = 6, Flip = 7,
        OnlySmall = 8, Jpeg = 9, Corrupt = 10, CorruptBoxed = 11;

    [Fact]
    public void Bitmap_glyphs_draw_where_and_as_CoreText_draws_them()
    {
        var lines = File.ReadAllLines(System.IO.Path.Combine(ReferenceTests.Directory, "sbix-coretext.txt")).Where(line => !line.StartsWith('#')).ToList();
        Assert.Equal(88, lines.Count);
        var typefaces = new Dictionary<string, Typeface>
        {
            ["bitmaps"] = new(SyntheticTests.Load("sbix.ttf")),
            ["outlines"] = new(FontFile.Load(DrawingOutlines()).Faces[0]),
        };
        var pixels = new byte[Canvas * Canvas * 4];
        var failures = new List<string>();
        foreach (var line in lines)
        {
            var parts = line.Split(' ');
            var (typeface, size, glyph) = (typefaces[parts[0]], int.Parse(parts[1], CultureInfo.InvariantCulture), ushort.Parse(parts[2], CultureInfo.InvariantCulture));
            Draw(typeface, glyph, size, pixels);
            var ours = InkBox(pixels);
            if (parts[3] == "none")
            {
                // CoreText follows a dupe record to another dupe in its larger strike but not in its smaller one. The
                // specification says to use the referenced glyph's data, which a dupe is too, so chains are followed.
                if (glyph == DupeChain && size == 20) Assert.NotNull(ours);
                else if (ours is not null) failures.Add($"{line}: drew {ours}");
                continue;
            }
            var box = parts[3..7].Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
            if (ours is not { } o)
            {
                failures.Add($"{line}: drew nothing");
                continue;
            }
            // Anti-aliased edges may reach one pixel further either way.
            if (Math.Abs(o.Left - box[0]) > 1 || Math.Abs(o.Bottom - box[1]) > 1 || Math.Abs(o.Right - box[2]) > 1 || Math.Abs(o.Top - box[3]) > 1)
            {
                failures.Add($"{line}: drew {o}");
                continue;
            }
            // The colors at the same points of CoreText's box: within a pixel of them, as the images are resampled.
            var (width, height) = (box[2] - box[0], box[3] - box[1]);
            (int X, int Y)[] at = [(2, 2), (6, 2), (4, 5)];
            for (var i = 0; i < at.Length; i++)
            {
                var expected = parts[7 + i].Split(',').Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
                var x = Origin + box[0] + (width * at[i].X / 8);
                var y = Origin - box[3] + (height * at[i].Y / 8);
                if (!Near(pixels, x, y, expected)) failures.Add($"{line}: point {i} is not near {parts[7 + i]}");
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public void Glyphs_with_a_PNG_in_some_strike_are_color_glyphs()
    {
        var typeface = new Typeface(SyntheticTests.Load("sbix.ttf"));
        ushort[] color = [Plain, Boxed, BoxedOffset, Dupe, DupeChain, Flip, OnlySmall, Corrupt, CorruptBoxed];
        for (ushort g = 0; g < typeface.Face.GlyphCount; g++)
        {
            // A cycle of references leads to no image, and JPEG data is not read: those draw their outlines.
            Assert.Equal(color.Contains(g), typeface.IsColorGlyph(g));
        }
    }

    [Theory]
    [InlineData(Plain, 20, "image 15 20 100 -150 850 850")]
    [InlineData(Plain, 10, "image 15 20 100 -150 850 850")]
    [InlineData(Plain, 21, "image 48 64 31.25 -46.875 781.25 953.125")]
    [InlineData(Plain, 64, "image 48 64 31.25 -46.875 781.25 953.125")]
    [InlineData(Plain, 1000, "image 48 64 31.25 -46.875 781.25 953.125")]
    [InlineData(Plain, float.NaN, "image 48 64 31.25 -46.875 781.25 953.125")]
    [InlineData(Plain, 0, "image 48 64 31.25 -46.875 781.25 953.125")]
    [InlineData(Plain, float.PositiveInfinity, "image 48 64 31.25 -46.875 781.25 953.125")]
    [InlineData(BoxedOffset, 20, "image 15 20 200 -350 950 650")]
    [InlineData(Dupe, 20, "image 15 20 100 -150 850 850")]
    [InlineData(DupeChain, 20, "image 15 20 100 -150 850 850")]
    [InlineData(OnlySmall, 64, "image 15 20 0 0 750 1000")]
    [InlineData(Flip, 20, "transform -1 0 0 1 950 0|image 15 20 100 -150 850 850|pop-transform")]
    [InlineData(Corrupt, 20, "")]
    [InlineData(CorruptBoxed, 20, "clip-glyph 11|solid fg 1|pop-clip")]
    public void Bitmaps_come_from_the_strike_that_suits_the_size(ushort glyph, float pixelsPerEm, string expected)
    {
        // Strike 20 for sizes up to 20, then strike 64, the largest; each image is placed by its origin offset, in its
        // strike's pixels (1000 / ppem units each), from the outline's corner when the glyph has one.
        var recorder = new PaintRecorder();
        Assert.True(new Typeface(SyntheticTests.Load("sbix.ttf")).TryGetColorGlyph(glyph, pixelsPerEm, recorder));
        Assert.Equal(expected, string.Join('|', recorder.Lines));
    }

    [Fact]
    public void The_draw_outlines_flag_draws_the_outline_over_the_bitmap()
    {
        var recorder = new PaintRecorder();
        Assert.True(new Typeface(FontFile.Load(DrawingOutlines()).Faces[0]).TryGetColorGlyph(Boxed, 20, recorder));
        Assert.Equal("image 15 20 0 0 750 1000|clip-glyph 2|solid fg 1|pop-clip", string.Join('|', recorder.Lines));
    }

    [Fact]
    public void Bounds_cover_the_images_of_every_strike_and_the_outline()
    {
        var typeface = new Typeface(SyntheticTests.Load("sbix.ttf"));
        // Strike 20 places plain's image at x 100..850, y -150..850; strike 64 at x 31.25..781.25, y -46.875..953.125.
        Assert.Equal(Rect.FromLTRB(31.25f, -150, 850, 953.125f), typeface.GetGlyphBounds(Plain));
        Assert.Equal(Rect.FromLTRB(31.25f, -150, 850, 953.125f), typeface.GetGlyphBounds(Flip));
        Assert.Equal(Rect.FromLTRB(0, 0, 750, 1000), typeface.GetGlyphBounds(OnlySmall));
        // The corrupt image's header is intact, so its size counts as well as the outline it falls back to.
        Assert.Equal(Rect.FromLTRB(0, 0, 750, 1000), typeface.GetGlyphBounds(CorruptBoxed));
        Assert.Equal(Rect.FromLTRB(0, 0, 500, 500), typeface.GetGlyphBounds(Jpeg));
        Assert.True(typeface.GetGlyphBounds(DupeCycle).IsEmpty);
    }

    public enum Damage
    {
        StrikesOverlap,
        StrikePastTheEnd,
        OffsetsOutOfOrder,
        DataPastTheEnd,
    }

    [Theory]
    [InlineData(Damage.StrikesOverlap, "The sbix strikes overlap.")]
    [InlineData(Damage.StrikePastTheEnd, "The sbix strike runs past the end of its data.")]
    [InlineData(Damage.OffsetsOutOfOrder, "The sbix glyph data offsets are out of order.")]
    [InlineData(Damage.DataPastTheEnd, "The sbix glyph data runs past the end of the table.")]
    public void Malformed_tables_are_rejected(Damage damage, string message)
    {
        var data = Font();
        var sbix = SbixOf(data);
        var strike0 = (int)BinaryPrimitives.ReadUInt32BigEndian(sbix[8..]);
        var strike1 = (int)BinaryPrimitives.ReadUInt32BigEndian(sbix[12..]);
        switch (damage)
        {
            case Damage.StrikesOverlap:
                // Aliased strikes would let a small table make classifying its glyphs take unbounded work.
                BinaryPrimitives.WriteUInt32BigEndian(sbix[12..], (uint)strike0);
                break;
            case Damage.StrikePastTheEnd:
                BinaryPrimitives.WriteUInt32BigEndian(sbix[12..], 0x00FFFFFF);
                break;
            case Damage.OffsetsOutOfOrder:
                BinaryPrimitives.WriteUInt32BigEndian(sbix[(strike1 + 8)..], 0xFFFF);
                break;
            case Damage.DataPastTheEnd:
                BinaryPrimitives.WriteUInt32BigEndian(sbix[(strike1 + 4 + (4 * 12))..], 0xFFFF);
                break;
        }
        var error = Assert.Throws<InvalidFontException>(() => FontFile.Load(data));
        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void A_table_of_another_version_is_ignored()
    {
        var data = Font();
        var sbix = SbixOf(data);
        sbix[1] = 2;
        var typeface = new Typeface(FontFile.Load(data).Faces[0]);
        Assert.False(typeface.IsColorGlyph(Plain));
        Assert.Equal(Rect.FromLTRB(0, 0, 1000, 1000), typeface.GetGlyphBounds(Boxed));
    }

    [Fact]
    public void A_strike_for_no_size_has_no_images()
    {
        // Its images would be placed at an infinite scale. With strike 20 at ppem 0, everything draws from strike 64,
        // and the glyph only strike 20 has is not a bitmap glyph.
        var data = Font();
        var sbix = SbixOf(data);
        var strike = (int)BinaryPrimitives.ReadUInt32BigEndian(sbix[8..]);
        Assert.Equal(20, BinaryPrimitives.ReadUInt16BigEndian(sbix[strike..]));
        BinaryPrimitives.WriteUInt16BigEndian(sbix[strike..], 0);
        var typeface = new Typeface(FontFile.Load(data).Faces[0]);
        var recorder = new PaintRecorder();
        Assert.True(typeface.TryGetColorGlyph(Plain, 10, recorder));
        Assert.Equal("image 48 64 31.25 -46.875 781.25 953.125", string.Join('|', recorder.Lines));
        Assert.Equal(Rect.FromLTRB(31.25f, -46.875f, 781.25f, 953.125f), typeface.GetGlyphBounds(Plain));
        Assert.False(typeface.IsColorGlyph(OnlySmall));
    }

    [Fact]
    public void A_reference_to_a_glyph_that_does_not_exist_leads_to_no_image()
    {
        var data = Font();
        var sbix = SbixOf(data);
        foreach (var at in new[] { 8, 12 })
        {
            var strike = (int)BinaryPrimitives.ReadUInt32BigEndian(sbix[at..]);
            var record = strike + (int)BinaryPrimitives.ReadUInt32BigEndian(sbix[(strike + 4 + (4 * Dupe))..]);
            BinaryPrimitives.WriteUInt16BigEndian(sbix[(record + 8)..], 0xFFFF);
        }
        Assert.False(new Typeface(FontFile.Load(data).Faces[0]).IsColorGlyph(Dupe));
    }

    [Fact]
    public void Apple_Color_Emoji_draws_where_CoreText_draws_it()
    {
        const string Path = "/System/Library/Fonts/Apple Color Emoji.ttc";
        Assert.SkipUnless(File.Exists(Path), "Apple Color Emoji is not installed.");
        var face = FontFile.Load(Path).Faces[0];
        Assert.True(face.TryGetGlyph(0x1F600, out var glyph));
        var typeface = new Typeface(face);
        Assert.True(typeface.IsColorGlyph(glyph));
        var pixels = new byte[Canvas * Canvas * 4];
        // CoreText's boxes at these sizes; 50 pixels scales down the 52-pixel strike, whose image has a clear border.
        foreach (var (size, left, bottom, right, top) in new[] { (40, 0, 0, 40, 40), (50, 1, 0, 49, 49), (160, 0, 0, 160, 160) })
        {
            Draw(typeface, glyph, size, pixels);
            var box = InkBox(pixels);
            Assert.NotNull(box);
            var b = box.Value;
            Assert.True(Math.Abs(b.Left - left) <= 1 && Math.Abs(b.Bottom - bottom) <= 1 && Math.Abs(b.Right - right) <= 1 && Math.Abs(b.Top - top) <= 1, $"{size}: drew {b}");
            // The face's yellow, at its center.
            Assert.True(Near(pixels, Origin + (size / 2), Origin - (size / 2), [255, 223, 49, 255]), $"{size}: the center is not yellow");
        }
    }

    /// <summary>sbix.ttf with the table's "draw outlines" flag set.</summary>
    private static byte[] DrawingOutlines()
    {
        var data = Font();
        var sbix = SbixOf(data);
        sbix[3] |= 2;
        return data;
    }

    private static byte[] Font() => File.ReadAllBytes(System.IO.Path.Combine(SyntheticTests.Directory, "sbix.ttf"));

    /// <summary>The font's sbix table and what follows it.</summary>
    private static Span<byte> SbixOf(byte[] font) => font.AsSpan(ColorGlyphTests.TableOffset(font, "sbix"));

    /// <summary>Draws the glyph at <paramref name="size"/> pixels per em with its origin at (Origin, Origin), black on clear.</summary>
    private static void Draw(Typeface typeface, ushort glyph, int size, byte[] pixels)
    {
        Array.Clear(pixels);
        var scale = size / typeface.UnitsPerEm;
        var toPixels = new Matrix3x2(scale, 0, 0, -scale, Origin, Origin);
        if (new ColorGlyphRasterizer().Render(typeface, glyph, toPixels, Colors.Black, pixels, Canvas, Canvas, Canvas * 4, out _)) return;
        // Not a color glyph: its outline, in black.
        var coverage = new CoverageRasterizer();
        var sink = new RasterizerSink();
        coverage.Reset(Canvas, Canvas);
        sink.Begin(coverage, toPixels, 0.1f);
        typeface.TryGetGlyphOutline(glyph, sink);
        sink.End();
        var alpha = new byte[Canvas * Canvas];
        coverage.Resolve(alpha, Canvas, FillRule.NonZero);
        for (var i = 0; i < alpha.Length; i++) pixels[(i * 4) + 3] = alpha[i];
    }

    /// <summary>The box of the pixels drawn, relative to the origin with y up, as the reference gives it; null when none are.</summary>
    private static (int Left, int Bottom, int Right, int Top)? InkBox(byte[] pixels)
    {
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (var y = 0; y < Canvas; y++)
        {
            for (var x = 0; x < Canvas; x++)
            {
                if (pixels[(((y * Canvas) + x) * 4) + 3] == 0) continue;
                (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x), Math.Min(top, y), Math.Max(bottom, y));
            }
        }
        return right < 0 ? null : (left - Origin, Origin - bottom - 1, right + 1 - Origin, Origin - top);
    }

    /// <summary>Whether a pixel within one of (x, y) has the straight RGBA color <paramref name="expected"/>, about.</summary>
    private static bool Near(byte[] pixels, int x, int y, int[] expected)
    {
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                var p = ((((y + dy) * Canvas) + x + dx) * 4);
                int a = pixels[p + 3];
                if (Math.Abs(a - expected[3]) > 32) continue;
                var close = true;
                for (var c = 0; c < 3 && close; c++)
                {
                    var straight = a == 0 ? 0 : ((pixels[p + c] * 255) + (a / 2)) / a;
                    close = Math.Abs(straight - expected[c]) <= 24;
                }
                if (close) return true;
            }
        }
        return false;
    }
}
