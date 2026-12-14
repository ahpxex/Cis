using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Text;
using Cis.Graphics.Rasterization;

namespace Cis.Text.Tests;

/// <summary>
/// The color glyph checks fontTools cannot make: malformed <c>COLR</c> data (from <c>colr-malformed.ttf</c>, which
/// Cis.Generators <c>synthetic-fonts</c> builds and then patches), paints that use values COLR has not defined yet, and
/// tables whose lists break the order the reader's lookups depend on. Valid paint is checked against fontTools in
/// <see cref="ColorReferenceTests"/>.
/// </summary>
public sealed class ColorGlyphTests
{
    /// <summary>The glyphs of <c>colr-malformed.ttf</c> after .notdef, in order.</summary>
    private static readonly string[] s_malformedGlyphs =
    [
        "square", "blob", "triangle", "ok", "cycle_a", "cycle_b", "self_cycle", "calls_cycle", "deep_ok", "deep", "fan_ok", "fan",
        "colr_glyph_not_color", "bad_palette", "clip_bad", "null_child", "child_outside", "bad_gid", "layers_out_of_range",
        "unknown_format", "unknown_mode", "unknown_extend", "v0_bad_palette",
    ];

    [Theory]
    [InlineData("cycle_a")]
    [InlineData("cycle_b")]
    [InlineData("self_cycle")]
    [InlineData("calls_cycle")]
    [InlineData("deep")]
    [InlineData("fan")]
    [InlineData("colr_glyph_not_color")]
    [InlineData("bad_palette")]
    [InlineData("clip_bad")]
    [InlineData("null_child")]
    [InlineData("child_outside")]
    [InlineData("bad_gid")]
    [InlineData("layers_out_of_range")]
    [InlineData("v0_bad_palette")]
    public void Malformed_color_glyphs_are_color_glyphs_that_draw_nothing(string name)
    {
        var typeface = new Typeface(SyntheticTests.Load("colr-malformed.ttf"));
        var glyph = Glyph(name);
        // Still a color glyph: drawing its outline instead would show something the font never meant to show.
        Assert.True(typeface.IsColorGlyph(glyph));
        var recorder = new PaintRecorder();
        Assert.True(typeface.TryGetColorGlyph(glyph, 64, recorder));
        Assert.Empty(recorder.Lines);
        Assert.True(typeface.GetGlyphBounds(glyph).IsEmpty);
    }

    [Theory]
    [InlineData("ok", 3)]
    // 62 translates around the glyph and its fill: 64 tables deep, the most the reader takes.
    [InlineData("deep_ok", (62 * 2) + 3)]
    // Composites eleven deep over one shared paint: 2^11 fills, each in its glyph's clip, and 2 layers per composite.
    [InlineData("fan_ok", (2048 * 3) + ((2048 - 1) * 4))]
    public void Color_glyphs_at_the_limits_draw(string name, int lines)
    {
        var typeface = new Typeface(SyntheticTests.Load("colr-malformed.ttf"));
        var recorder = new PaintRecorder();
        Assert.True(typeface.TryGetColorGlyph(Glyph(name), 64, recorder));
        Assert.Equal(lines, recorder.Lines.Count);
    }

    [Fact]
    public void Checking_paint_graphs_that_fan_out_takes_time_in_proportion_to_their_tables()
    {
        var data = File.ReadAllBytes(System.IO.Path.Combine(SyntheticTests.Directory, "colr-malformed.ttf"));
        var watch = Stopwatch.StartNew();
        // Loading checks every glyph's graph: fan's visits double with each of its 13 levels, its tables do not.
        for (var i = 0; i < 20; i++) _ = FontFile.Load(data).Faces[0];
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"Loading 20 times took {watch.Elapsed}.");
    }

    [Fact]
    public void A_paint_format_COLR_does_not_define_draws_nothing()
    {
        // A glyph clip around a fill whose format byte is 33.
        Assert.Equal(["clip-glyph 2", "pop-clip"], Paint("unknown_format"));
    }

    [Fact]
    public void A_composite_mode_COLR_does_not_define_composites_as_clear()
    {
        var lines = Paint("unknown_mode");
        Assert.Equal("pop-layer 128", lines[^2]);
        Assert.Equal("pop-layer 3", lines[^1]);

        // Clear leaves nothing of either layer.
        var typeface = new Typeface(SyntheticTests.Load("colr-malformed.ttf"));
        const int Size = 32;
        var pixels = new byte[Size * Size * 4];
        var toPixels = new Matrix3x2(Size / 1000f, 0, 0, -Size / 1000f, 0, Size * 0.8f);
        Assert.True(new ColorGlyphRasterizer().Render(typeface, Glyph("unknown_mode"), toPixels, Colors.Black, pixels, Size, Size, Size * 4, out _));
        Assert.All(pixels, b => Assert.Equal(0, b));

        // The same glyph composited source-over shows both.
        Assert.True(new ColorGlyphRasterizer().Render(typeface, Glyph("ok"), toPixels, Colors.Black, pixels, Size, Size, Size * 4, out _));
        Assert.Contains(pixels, b => b != 0);
    }

    [Fact]
    public void An_extend_mode_COLR_does_not_define_pads()
    {
        var gradient = Paint("unknown_extend")[1];
        Assert.StartsWith("linear 100 100 500 100 100 500 0 2", gradient, StringComparison.Ordinal);
    }

    /// <summary>Breaks one thing about <c>colr.ttf</c>'s COLR or CPAL table.</summary>
    public enum Damage
    {
        Version0RecordsOutOfOrder,
        BaseGlyphListOutOfOrder,
        ClipListOutOfOrder,
        ClipListInAnUnknownFormat,
        PaletteRunsPastTheColors,
        NoPalettes,
    }

    [Theory]
    [InlineData(Damage.Version0RecordsOutOfOrder, "COLR base glyph records are out of order.")]
    [InlineData(Damage.BaseGlyphListOutOfOrder, "The COLR base glyph list is out of order.")]
    [InlineData(Damage.ClipListOutOfOrder, "The COLR clip list is out of order.")]
    [InlineData(Damage.ClipListInAnUnknownFormat, "The COLR clip list has an unknown format.")]
    [InlineData(Damage.PaletteRunsPastTheColors, "A CPAL palette runs past the color records.")]
    [InlineData(Damage.NoPalettes, "CPAL has no palettes.")]
    public void Color_tables_the_lookups_cannot_search_are_rejected(Damage damage, string message)
    {
        var data = File.ReadAllBytes(System.IO.Path.Combine(SyntheticTests.Directory, "colr.ttf"));
        // Lookups binary-search these lists, so out of order they would miss glyphs that are there.
        FontFile.Load(data);
        var colr = data.AsSpan(TableOffset(data, "COLR"));
        var cpal = data.AsSpan(TableOffset(data, "CPAL"));
        switch (damage)
        {
            case Damage.Version0RecordsOutOfOrder:
                SwapFirstTwo(colr[(int)BinaryPrimitives.ReadUInt32BigEndian(colr[4..])..], 6);
                break;
            case Damage.BaseGlyphListOutOfOrder:
                SwapFirstTwo(colr[((int)BinaryPrimitives.ReadUInt32BigEndian(colr[14..]) + 4)..], 6);
                break;
            case Damage.ClipListOutOfOrder:
                SwapFirstTwo(colr[((int)BinaryPrimitives.ReadUInt32BigEndian(colr[22..]) + 5)..], 7);
                break;
            case Damage.ClipListInAnUnknownFormat:
                colr[(int)BinaryPrimitives.ReadUInt32BigEndian(colr[22..])] = 2;
                break;
            case Damage.PaletteRunsPastTheColors:
                // Palette 1 starts at the last color record.
                BinaryPrimitives.WriteUInt16BigEndian(cpal[14..], (ushort)(BinaryPrimitives.ReadUInt16BigEndian(cpal[6..]) - 1));
                break;
            default:
                BinaryPrimitives.WriteUInt16BigEndian(cpal[4..], 0);
                break;
        }
        var error = Assert.Throws<InvalidFontException>(() => FontFile.Load(data));
        Assert.Equal(message, error.Message);
    }

    private static List<string> Paint(string name)
    {
        var recorder = new PaintRecorder();
        Assert.True(new Typeface(SyntheticTests.Load("colr-malformed.ttf")).TryGetColorGlyph(Glyph(name), 64, recorder));
        return recorder.Lines;
    }

    private static ushort Glyph(string name)
    {
        var index = Array.IndexOf(s_malformedGlyphs, name);
        Assert.True(index >= 0);
        return (ushort)(index + 1);
    }

    private static void SwapFirstTwo(Span<byte> records, int size)
    {
        var first = records[..size].ToArray();
        records.Slice(size, size).CopyTo(records);
        first.CopyTo(records.Slice(size, size));
    }

    internal static int TableOffset(byte[] font, string tag)
    {
        var count = (font[4] << 8) | font[5];
        for (var i = 0; i < count; i++)
        {
            var record = 12 + (16 * i);
            if (Encoding.ASCII.GetString(font, record, 4) == tag) return (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(record + 8));
        }
        throw new InvalidOperationException($"The font has no {tag} table.");
    }
}
