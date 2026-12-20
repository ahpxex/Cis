using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using Cis.Graphics;
using Cis.Rendering.Software;
using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// Color bitmap glyphs in CBLC and CBDT: <c>Synthetic/cbdt.ttf</c> and a subset of Noto Color Emoji as Linux has it,
/// drawn as fontTools reads them (<c>Reference/*-fonttools.txt</c>, from <c>make_reference.py</c>), the paint
/// operations behind that, tables that are malformed, a face with no outlines, fallback to such a face in layout, and
/// how the CPU renderer draws them.
/// </summary>
public sealed class CbdtTests
{
    private const ushort Plain = 1, Boxed = 2, Empty = 3, OnlySmall = 4, Corrupt = 5, CorruptBoxed = 6, Big = 7, BigLow = 8,
        Same = 9, SameMirrored = 10, Sparse = 11, Shadowed = 12, SparseMirrored = 13, SparseSame = 14, Gap = 15,
        SparseSameMirrored = 16, Mono = 17;

    public static TheoryData<string> Fonts { get; } = new("cbdt.ttf", "NotoColorEmojiCbdt-Subset.ttf");

    [Theory]
    [MemberData(nameof(Fonts))]
    public void Bitmap_glyphs_draw_as_fontTools_reads_them(string font)
    {
        var typeface = new Typeface(Open(font));
        var reference = File.ReadAllLines(System.IO.Path.Combine(ReferenceTests.Directory, System.IO.Path.GetFileNameWithoutExtension(font) + "-fonttools.txt"))
            .Where(line => !line.StartsWith('#')).ToList();
        var glyphs = new Dictionary<ushort, (string Bounds, List<(float Size, string Drawn)> Sizes)>();
        foreach (var line in reference)
        {
            var parts = line.Split(' ', 3);
            if (parts[0] == "glyph") glyphs[ushort.Parse(parts[1], CultureInfo.InvariantCulture)] = (parts[2], []);
            else glyphs[glyphs.Keys.Last()].Sizes.Add((float.Parse(parts[1], CultureInfo.InvariantCulture), parts[2]));
        }
        Assert.NotEmpty(glyphs);

        var failures = new List<string>();
        for (var id = 0; id < typeface.Face.GlyphCount; id++)
        {
            var glyph = (ushort)id;
            var isBitmap = glyphs.TryGetValue(glyph, out var expected);
            if (typeface.IsColorGlyph(glyph) != isBitmap)
            {
                failures.Add($"glyph {glyph}: IsColorGlyph is {!isBitmap}");
                continue;
            }
            if (!isBitmap) continue;
            var bounds = typeface.GetGlyphBounds(glyph);
            var boundsText = bounds.IsEmpty ? "empty" : string.Join(' ', PaintRecorder.Number(bounds.Left), PaintRecorder.Number(bounds.Top), PaintRecorder.Number(bounds.Right), PaintRecorder.Number(bounds.Bottom));
            if (!ColorReferenceTests.Same(boundsText, expected.Bounds)) failures.Add($"glyph {glyph}: bounds {boundsText}, expected {expected.Bounds}");
            var outlined = typeface.TryGetGlyphOutline(glyph, new PathBuilder());
            foreach (var (size, drawn) in expected.Sizes)
            {
                var recorder = new PaintRecorder();
                Assert.True(typeface.TryGetColorGlyph(glyph, size, recorder));
                // Where no image draws, the outline does, if there is one.
                var wanted = drawn != "none" ? drawn : outlined ? $"clip-glyph {glyph}|solid fg 1|pop-clip" : "";
                var actual = string.Join('|', recorder.Lines);
                if (!ColorReferenceTests.Same(actual, wanted)) failures.Add($"glyph {glyph} at {size}: {actual}, expected {wanted}");
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public void Glyphs_with_a_PNG_record_in_some_strike_are_color_glyphs()
    {
        var typeface = new Typeface(Open("cbdt.ttf"));
        ushort[] color = [Plain, Boxed, OnlySmall, Corrupt, CorruptBoxed, Big, BigLow, Same, SameMirrored, Sparse, SparseMirrored, SparseSame, SparseSameMirrored];
        // An empty record isn't an image, nor is a monochrome one; a glyph left out of a sparse index subtable has
        // none, though a later subtable has one for it, as the first subtable whose range holds a glyph is its own.
        ushort[] other = [0, Empty, Shadowed, Gap, Mono];
        Assert.Equal(typeface.Face.GlyphCount, color.Length + other.Length);
        foreach (var g in color) Assert.True(typeface.IsColorGlyph(g), $"glyph {g}");
        foreach (var g in other) Assert.False(typeface.IsColorGlyph(g), $"glyph {g}");
        Assert.True(typeface.Face.HasColorGlyphs);
    }

    [Theory]
    [InlineData(Plain, 20, "image 15 20 100 -200 850 800")]
    [InlineData(Plain, 21, "image 48 64 93.75 -203.125 843.75 796.875")]
    [InlineData(OnlySmall, 64, "image 15 20 0 0 750 1000")]
    [InlineData(Big, 20, "image 15 20 -50 -100 700 900")]
    [InlineData(BigLow, 64, "image 48 64 187.5 -1093.75 937.5 -93.75")]
    [InlineData(SameMirrored, 64, "image 48 64 46.875 -250 796.875 750")]
    [InlineData(SparseMirrored, 20, "image 15 20 0 -500 750 500")]
    [InlineData(SparseSameMirrored, 20, "image 15 20 200 0 950 1000")]
    [InlineData(Corrupt, 20, "")]
    [InlineData(CorruptBoxed, 64, "clip-glyph 6|solid fg 1|pop-clip")]
    public void Bitmaps_come_from_the_strike_that_suits_the_size_placed_by_their_metrics(ushort glyph, float pixelsPerEm, string expected)
    {
        // Strike 20 for sizes up to 20, then strike 64, the largest. An image's top-left corner lies at its bearings
        // from the origin, in its strike's pixels (1000 / ppem units each), and it spans the metrics' width and height;
        // an outline doesn't move it. One that can't be drawn gives way to the outline, if there is one.
        var recorder = new PaintRecorder();
        Assert.True(new Typeface(Open("cbdt.ttf")).TryGetColorGlyph(glyph, pixelsPerEm, recorder));
        Assert.Equal(expected, string.Join('|', recorder.Lines));
    }

    [Fact]
    public void A_face_with_only_bitmaps_loads_and_draws_from_them()
    {
        // Noto Color Emoji, as Linux distributions install it, has no outlines at all.
        var emoji = new Typeface(Open("NotoColorEmojiCbdt-Subset.ttf"));
        Assert.False(emoji.Face.HasOutlines);
        Assert.True(emoji.Face.TryGetGlyph(0x1F600, out var grin));
        Assert.True(emoji.IsColorGlyph(grin));
        var recorder = new PaintRecorder();
        Assert.True(emoji.TryGetColorGlyph(grin, 32, recorder));
        Assert.Equal("image 136 128 0 -507.3027 2555.3027 1897.688", Assert.Single(recorder.Lines));
        // Text advances by hmtx, as shaping does, not by the bitmap's metrics (136 pixels at 109 per em: 2555.3 units).
        Assert.Equal(2550, emoji.GetAdvanceWidth(grin));

        // The synthetic font without its outlines: what can't be drawn draws nothing.
        var bare = new Typeface(FontFile.Load(SfntBuilder.Build([.. SfntBuilder.Tables(Font()).Where(t => t.Tag is not ("glyf" or "loca"))])).Faces[0]);
        Assert.False(bare.Face.HasOutlines);
        recorder = new PaintRecorder();
        Assert.True(bare.TryGetColorGlyph(CorruptBoxed, 20, recorder));
        Assert.Empty(recorder.Lines);
        Assert.Equal(Rect.FromLTRB(0, 0, 750, 1000), bare.GetGlyphBounds(CorruptBoxed));
        Assert.False(bare.IsColorGlyph(Mono));
    }

    [Theory]
    [InlineData("CBLC")]
    [InlineData("CBDT")]
    public void Tables_of_another_version_are_ignored_and_a_face_drawn_only_from_them_is_rejected(string tag)
    {
        var data = Font();
        data[ColorGlyphTests.TableOffset(data, tag) + 1] = 2;
        // With outlines, the face draws those.
        var typeface = new Typeface(FontFile.Load(data).Faces[0]);
        Assert.False(typeface.IsColorGlyph(Plain));
        Assert.False(typeface.Face.HasColorGlyphs);
        Assert.Equal(Rect.FromLTRB(0, 0, 1000, 1000), typeface.GetGlyphBounds(Boxed));
        // Without, it would draw nothing.
        var bare = SfntBuilder.Build([.. SfntBuilder.Tables(data).Where(t => t.Tag is not ("glyf" or "loca"))]);
        var error = Assert.Throws<InvalidFontException>(() => FontFile.Load(bare));
        Assert.Equal("The font has only embedded bitmaps (CBDT), which are not supported.", error.Message);
    }

    [Fact]
    public void A_strike_for_no_size_has_no_images()
    {
        // With strike 20 at 0 pixels per em, everything draws from strike 64, and the glyph only strike 20 has is no
        // bitmap glyph.
        var data = Font();
        var cblc = ColorGlyphTests.TableOffset(data, "CBLC");
        Assert.Equal(20, data[cblc + 8 + 45]);
        data[cblc + 8 + 45] = 0;
        var typeface = new Typeface(FontFile.Load(data).Faces[0]);
        var recorder = new PaintRecorder();
        Assert.True(typeface.TryGetColorGlyph(Plain, 10, recorder));
        Assert.Equal("image 48 64 93.75 -203.125 843.75 796.875", Assert.Single(recorder.Lines));
        Assert.False(typeface.IsColorGlyph(OnlySmall));
    }

    [Fact]
    public void Of_strikes_of_one_vertical_size_only_the_first_is_read()
    {
        // Strike 64 made a second strike of 20 pixels vertically: every size draws from the first, the glyph only it
        // has included, and the second's images are in no bounds.
        var data = Font();
        var cblc = ColorGlyphTests.TableOffset(data, "CBLC");
        Assert.Equal(64, data[cblc + 8 + 48 + 45]);
        data[cblc + 8 + 48 + 45] = 20;
        var typeface = new Typeface(FontFile.Load(data).Faces[0]);
        var recorder = new PaintRecorder();
        Assert.True(typeface.TryGetColorGlyph(Plain, 64, recorder));
        Assert.Equal("image 15 20 100 -200 850 800", Assert.Single(recorder.Lines));
        Assert.True(typeface.IsColorGlyph(OnlySmall));
        Assert.Equal(Rect.FromLTRB(-50, -100, 700, 900), typeface.GetGlyphBounds(Big));
    }

    [Fact]
    public void An_index_subtable_of_an_unknown_format_locates_nothing_but_holds_its_range()
    {
        // The sparse subtable (format 4) made format 9 in both strikes: its glyphs have no images, and the glyph its
        // range spans, whose image a later subtable has, still belongs to it.
        var data = Font();
        foreach (var strike in Strikes(data)) BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(strike.Subtables[3]), 9);
        var typeface = new Typeface(FontFile.Load(data).Faces[0]);
        Assert.False(typeface.IsColorGlyph(Sparse));
        Assert.False(typeface.IsColorGlyph(SparseMirrored));
        Assert.False(typeface.IsColorGlyph(Shadowed));
        Assert.True(typeface.IsColorGlyph(Plain));
    }

    public enum Damage
    {
        SizesPastTheEnd,
        ArraysOverlap,
        RangeReversed,
        SubtablePastTheEnd,
        SubtablesOverlap,
        OffsetsOutOfOrder,
        OffsetsPastTheData,
        ImagesPastTheData,
        GlyphIdsOutOfOrder,
        FixedSizeImagesShared,
    }

    [Theory]
    [InlineData(Damage.SizesPastTheEnd, "The CBLC bitmap size array runs past the end of its data.")]
    [InlineData(Damage.ArraysOverlap, "The CBLC index subtable arrays overlap.")]
    [InlineData(Damage.RangeReversed, "The CBLC index subtable's glyph range is reversed.")]
    [InlineData(Damage.SubtablePastTheEnd, "The CBLC index subtable runs past the end of its data.")]
    [InlineData(Damage.SubtablesOverlap, "The CBLC index subtables overlap.")]
    [InlineData(Damage.OffsetsOutOfOrder, "The CBLC image offsets are out of order.")]
    [InlineData(Damage.OffsetsPastTheData, "The CBDT image data runs past the end of the table.")]
    [InlineData(Damage.ImagesPastTheData, "The CBDT image data runs past the end of the table.")]
    [InlineData(Damage.GlyphIdsOutOfOrder, "The CBLC glyph ids are out of order.")]
    [InlineData(Damage.FixedSizeImagesShared, "The CBDT images of the CBLC's ranges of images of one size overlap.")]
    public void Malformed_tables_are_rejected(Damage damage, string message)
    {
        var data = Font();
        var cblc = ColorGlyphTests.TableOffset(data, "CBLC");
        var strikes = Strikes(data);
        var (array, subtables) = strikes[1];
        var span = data.AsSpan();
        switch (damage)
        {
            case Damage.SizesPastTheEnd:
                BinaryPrimitives.WriteUInt32BigEndian(span[(cblc + 4)..], 0x00FFFFFF);
                break;
            case Damage.ArraysOverlap:
                // Aliased arrays would repeat the work of every index subtable in them.
                BinaryPrimitives.WriteUInt32BigEndian(span[(cblc + 8 + 48)..], (uint)(strikes[0].Array - cblc));
                break;
            case Damage.RangeReversed:
                BinaryPrimitives.WriteUInt16BigEndian(span[array..], 6);
                BinaryPrimitives.WriteUInt16BigEndian(span[(array + 2)..], 1);
                break;
            case Damage.SubtablePastTheEnd:
                BinaryPrimitives.WriteUInt32BigEndian(span[(array + 4)..], 0x00FFFFFF);
                break;
            case Damage.SubtablesOverlap:
                // Index subtables aliased by records would repeat their work for each one.
                BinaryPrimitives.WriteUInt32BigEndian(span[(array + 8 + 4)..], BinaryPrimitives.ReadUInt32BigEndian(span[(array + 4)..]));
                break;
            case Damage.OffsetsOutOfOrder:
                // The first of format 1's 4-byte offsets.
                BinaryPrimitives.WriteUInt32BigEndian(span[(subtables[0] + 8)..], 0xFFFF);
                break;
            case Damage.OffsetsPastTheData:
                // The last of format 3's 2-byte offsets (two glyphs, three offsets).
                BinaryPrimitives.WriteUInt16BigEndian(span[(subtables[1] + 8 + 4)..], 0xFFFF);
                break;
            case Damage.ImagesPastTheData:
                // Format 2's image size.
                BinaryPrimitives.WriteUInt32BigEndian(span[(subtables[2] + 8)..], 0x00FFFFFF);
                break;
            case Damage.GlyphIdsOutOfOrder:
                // Format 5's two glyph ids, swapped.
                var ids = subtables[4] + 24;
                var first = BinaryPrimitives.ReadUInt16BigEndian(span[ids..]);
                BinaryPrimitives.WriteUInt16BigEndian(span[ids..], BinaryPrimitives.ReadUInt16BigEndian(span[(ids + 2)..]));
                BinaryPrimitives.WriteUInt16BigEndian(span[(ids + 2)..], first);
                break;
            case Damage.FixedSizeImagesShared:
                // The large strike's format 2 subtable over the small one's images: their glyphs' records, which cost
                // nothing in CBLC, must at least have image data of their own.
                BinaryPrimitives.WriteUInt32BigEndian(span[(subtables[2] + 4)..], BinaryPrimitives.ReadUInt32BigEndian(span[(strikes[0].Subtables[2] + 4)..]));
                break;
        }
        var error = Assert.Throws<InvalidFontException>(() => FontFile.Load(data));
        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void Emoji_fall_back_to_a_face_drawn_only_from_bitmaps()
    {
        var notoSans = LayoutFonts.Location("NotoSans-Subset.ttf", "Noto Sans");
        var emoji = LayoutFonts.Location("NotoColorEmojiCbdt-Subset.ttf", "Noto Color Emoji");
        var source = new TestFontSource { Default = notoSans };
        source.Add("Noto Sans", [notoSans]);
        source.Fallback.Add(emoji);
        var layout = new TextLayout(new FontLibrary(source));
        layout.SetText("Hi \U0001F600\U0001F44D\U0001F3FD \u2764\uFE0F!", LayoutFonts.Style());
        var runs = layout.Runs.ToArray().Select(r => (layout.Text[r.Start..r.End], r.Typeface!.Face.PostScriptName, r.Typeface.Face.HasOutlines)).ToArray();
        Assert.Equal(
        [
            ("Hi ", "NotoSans-Regular", true),
            ("\U0001F600\U0001F44D\U0001F3FD", "NotoColorEmoji", false),
            (" ", "NotoSans-Regular", true),
            ("\u2764\uFE0F", "NotoColorEmoji", false),
            ("!", "NotoSans-Regular", true),
        ], runs);
        // Every emoji is one color glyph: the thumb and its skin tone made one by the face's GSUB.
        var emojiGlyphs = layout.Runs.ToArray().Where(r => !r.Typeface!.Face.HasOutlines)
            .SelectMany(r => layout.Glyphs[r.GlyphStart..(r.GlyphStart + r.GlyphCount)].ToArray()).ToArray();
        Assert.Equal(3, emojiGlyphs.Length);
        Assert.All(emojiGlyphs, g => Assert.True(layout.Runs[1].Typeface!.IsColorGlyph(g.GlyphId)));
    }

    [Fact]
    public void Bitmap_glyphs_draw_in_the_CPU_renderer_and_again_without_allocating()
    {
        const int Width = 280, Height = 150;
        var synthetic = new Typeface(Open("cbdt.ttf"));
        var emoji = new Typeface(Open("NotoColorEmojiCbdt-Subset.ttf"));
        var notoSans = LayoutFonts.Location("NotoSans-Subset.ttf", "Noto Sans");
        var source = new TestFontSource { Default = notoSans };
        source.Add("Noto Sans", [notoSans]);
        source.Fallback.Add(LayoutFonts.Location("NotoColorEmojiCbdt-Subset.ttf", "Noto Color Emoji"));
        var layout = new TextLayout(new FontLibrary(source)) { MaxWidth = 260 };
        layout.SetText("Emoji \U0001F600\U0001F44D\U0001F3FD fall back to Noto Color Emoji \u2764\uFE0F\U0001F389\U0001F308\U0001F525\u2728", LayoutFonts.Style(13));
        var scene = TestScenes.Record(context =>
        {
            // Each glyph of the synthetic font at its two strikes' sizes, at 1.5x: 20 pixels draws strike 64 scaled
            // down (30 device pixels), 10 strike 20 scaled down (15), 40 strike 64 (60).
            context.DrawGlyphRun(TextSamples.Run(synthetic, 10, "ABCDEFGHIJKLMNOPQ"), new Point(4, 14), Colors.Black);
            context.DrawGlyphRun(TextSamples.Run(synthetic, 20, "ABEFGHIJKMN"), new Point(4, 40), Colors.Black);
            context.DrawGlyphRun(TextSamples.Run(synthetic, 40, "BIJ"), new Point(4, 90), Colors.Black);
            // The emoji, faded by the brush's alpha, rotated (drawn at the exact transform rather than from the
            // cache), and laid out with fallback among text.
            context.DrawGlyphRun(TextSamples.Run(emoji, 24, "\U0001F600\U0001F389"), new Point(132, 90), Color.FromRgba(0, 0, 0, 128));
            using (context.PushTransform(Matrix3x2.CreateRotation(-0.3f, new Vector2(230, 80))))
            {
                context.DrawGlyphRun(TextSamples.Run(emoji, 24, "\U0001F308\U0001F525"), new Point(200, 90), Colors.Black);
            }
            layout.Draw(context, new Point(4, 100), Colors.Black);
        }, Colors.White);
        using var renderer = new SoftwareRenderer();
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(Width, Height), 1.5f, null));
        Snapshot.Match(renderer.Pixels, renderer.PixelWidth, renderer.PixelHeight, "cbdt-glyphs");

        // Upright, the glyphs come from the color glyph cache: drawing them again allocates nothing.
        var upright = TestScenes.Record(context =>
        {
            context.DrawGlyphRun(TextSamples.Run(synthetic, 20, "ABEFGHIJKMN"), new Point(4, 40), Colors.Black);
            layout.Draw(context, new Point(4, 100), Colors.Black);
        }, Colors.White);
        renderer.Render(upright, new Size(Width, Height), 1.5f, null);
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 10; i++) renderer.Render(upright, new Size(Width, Height), 1.5f, null);
        }));
    }

    private static FontFace Open(string font) =>
        FontFile.Load(font == "cbdt.ttf" ? System.IO.Path.Combine(SyntheticTests.Directory, font) : TestFonts.Font(font)).Faces[0];

    private static byte[] Font() => File.ReadAllBytes(System.IO.Path.Combine(SyntheticTests.Directory, "cbdt.ttf"));

    /// <summary>Where, in the font file, each strike's index subtable array and its index subtables are.</summary>
    private static List<(int Array, int[] Subtables)> Strikes(byte[] font)
    {
        var cblc = ColorGlyphTests.TableOffset(font, "CBLC");
        var span = font.AsSpan();
        var strikes = new List<(int, int[])>();
        for (var i = 0; i < BinaryPrimitives.ReadUInt32BigEndian(span[(cblc + 4)..]); i++)
        {
            var size = cblc + 8 + (48 * i);
            var array = cblc + (int)BinaryPrimitives.ReadUInt32BigEndian(span[size..]);
            var count = (int)BinaryPrimitives.ReadUInt32BigEndian(span[(size + 8)..]);
            var subtables = new int[count];
            for (var j = 0; j < count; j++) subtables[j] = array + (int)BinaryPrimitives.ReadUInt32BigEndian(span[(array + (8 * j) + 4)..]);
            strikes.Add((array, subtables));
        }
        return strikes;
    }
}
