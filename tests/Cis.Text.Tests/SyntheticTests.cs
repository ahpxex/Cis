using System.Runtime.CompilerServices;
using Cis.Graphics;

namespace Cis.Text.Tests;

/// <summary>
/// The synthetic fonts (built by Cis.Generators <c>synthetic-fonts</c>) whose expected results fontTools cannot give
/// (it does not run the charstring arithmetic operators, apply a font matrix, map a symbol font, or blend a charstring
/// with the variation data its private DICT selects), and the malformed ones aimed at the reader's limits. The valid
/// ones fontTools can draw are checked in <see cref="ReferenceTests"/>.
/// </summary>
public sealed class SyntheticTests
{
    /// <summary>The glyphs of <c>cff-arithmetic.otf</c> after .notdef, in order.</summary>
    private static readonly string[] s_arithmeticGlyphs =
    [
        "add", "sub", "mul", "neg", "abs", "sqrt", "dup", "exch", "index", "roll", "ifelse", "eq", "and", "not", "putget", "drop",
        "random", "reserved", "reservedescape", "vsindex",
    ];

    public static string Directory { get; } = System.IO.Path.Combine(SourceDirectory(), "Synthetic");

    [Fact]
    public void Format_0_maps_single_bytes() => AssertMaps("cmap-format0.ttf", (0x41, 1), (0x42, 2), (0xE9, 3), (0x43, 0), (0x141, 0));

    [Fact]
    public void Format_6_maps_a_dense_range() => AssertMaps("cmap-format6.ttf", (0x30, 1), (0x31, 2), (0x32, 0), (0x33, 3), (0x2F, 0), (0x34, 0));

    [Fact]
    public void Format_13_maps_ranges_to_one_glyph() =>
        AssertMaps("cmap-format13.ttf", (0x4E00, 1), (0x4E0F, 1), (0x4E10, 0), (0x1F600, 2), (0x1F607, 2), (0x1F608, 0));

    [Fact]
    public void A_symbol_font_maps_its_private_use_codes_and_the_bytes_they_stand_for() =>
        AssertMaps("cmap-symbol.ttf", (0xF041, 1), (0xF042, 2), (0x41, 1), (0x42, 2), (0x43, 0));

    [Fact]
    public void Variation_sequences_pick_their_own_glyph_or_fall_back_to_the_base_one()
    {
        var face = Load("cmap-format14.ttf");
        Assert.True(face.TryGetGlyph(0x845B, out var plain));
        Assert.Equal(1, plain);
        Assert.True(face.TryGetGlyph(0x845B, 0xE0100, out var variant));
        Assert.Equal(3, variant);
        Assert.True(face.TryGetGlyph(0x8FBA, 0xE0100, out var second));
        Assert.Equal(1, second);
        Assert.True(face.TryGetGlyph(0x8FBA, out var secondPlain));
        Assert.Equal(2, secondPlain);
        // A default variant, an unknown selector and a base without variants all use the plain mapping.
        Assert.True(face.TryGetGlyph(0x845B, 0xE0101, out var defaultVariant));
        Assert.Equal(1, defaultVariant);
        Assert.True(face.TryGetGlyph(0x845B, 0xFE00, out var unknown));
        Assert.Equal(1, unknown);
        Assert.True(face.TryGetGlyph(0x41, 0xE0100, out var noVariants));
        Assert.Equal(2, noVariants);
        Assert.False(face.TryGetGlyph(0x42, 0xE0100, out _));
    }

    // The cmap tests below expect what HarfBuzz maps each code point to in each font (hb-shape --unicodes).

    [Fact]
    public void A_mac_roman_subtable_maps_ascii_as_it_is()
    {
        AssertMaps("cmap-mac-only.ttf", (0x41, 1), (0x42, 2), (0, 0));
        // Without variation sequences, a selector leaves the base mapping.
        Assert.True(Load("cmap-mac-only.ttf").TryGetGlyph(0x41, 0xFE00, out var glyph));
        Assert.Equal(1, glyph);
    }

    [Fact]
    public void A_mac_roman_subtable_maps_the_rest_through_its_encoding() =>
        // U+201C and U+2022 are bytes 0xD2 and 0xA5; U+00D2 and U+00A5 are other bytes, which the font doesn't map.
        AssertMaps("cmap-macroman.ttf", (0x41, 1), (0x201C, 2), (0x2022, 3), (0xD2, 0), (0xA5, 0));

    [Fact]
    public void Other_mac_subtables_map_ascii_only() => AssertMaps("cmap-mac-other.ttf", (0x41, 1), (0x201C, 0), (0xD2, 0));

    [Fact]
    public void Format_10_maps_a_dense_range_of_32_bit_codes() =>
        AssertMaps("cmap-format10.ttf", (0x1F600, 1), (0x1F601, 0), (0x1F602, 2), (0x1F603, 0), (0x1F5FF, 0));

    [Fact]
    public void Legacy_arabic_symbol_fonts_map_arabic_through_their_private_use_codes()
    {
        AssertMaps("cmap-symbol-simplified-arabic.ttf", (0x627, 1), (0x628, 2), (0xF141, 1), (0x41, 3), (0x629, 0));
        AssertMaps("cmap-symbol-traditional-arabic.ttf", (0x627, 1), (0x628, 2), (0xF241, 1));
    }

    [Fact]
    public void Symbol_fonts_for_other_code_pages_map_only_their_own_codes() =>
        AssertMaps("cmap-symbol-other-page.ttf", (0x41, 0), (0xF041, 1), (0x42, 2));

    [Fact]
    public void Subtables_are_chosen_by_platform_and_encoding_in_harfbuzz_order()
    {
        // A symbol subtable before any Unicode one, and full-repertoire Windows Unicode before the others.
        AssertMaps("cmap-preference.ttf", (0x41, 2));
        AssertMaps("cmap-full-repertoire.ttf", (0x41, 3));
    }

    [Fact]
    public void A_character_map_with_a_malformed_subtable_or_an_unknown_version_maps_nothing()
    {
        // Even through a sound subtable: HarfBuzz's sanitizer drops the whole table.
        AssertMaps("cmap-broken.ttf", (0x41, 0));
        AssertMaps("cmap-version1.ttf", (0x41, 0));
    }

    [Fact]
    public void Data_that_is_not_a_font_is_rejected()
    {
        var error = Assert.Throws<InvalidFontException>(() => FontFile.Load("not a font, just some text"u8.ToArray()));
        Assert.StartsWith("The data is not an OpenType font", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_collection_has_each_face_with_its_own_tables()
    {
        var file = FontFile.Load(System.IO.Path.Combine(Directory, "collection.ttc"));
        Assert.Equal(2, file.Faces.Count);
        Assert.Equal("Cis Composites", file.Faces[0].FamilyName);
        Assert.Equal("Cis cmap-format6.ttf", file.Faces[1].FamilyName);
        Assert.Equal([0, 1], file.Faces.Select(f => f.Index));

        // Each face draws exactly as the standalone font it came from.
        foreach (var (face, source) in file.Faces.Zip(["composites.ttf", "cmap-format6.ttf"]))
        {
            var collected = new Typeface(face);
            var standalone = new Typeface(Load(source));
            Assert.Equal(standalone.Face.GlyphCount, face.GlyphCount);
            for (var g = 0; g < face.GlyphCount; g++)
            {
                Assert.Equal(Outline(standalone, (ushort)g), Outline(collected, (ushort)g));
                Assert.Equal(standalone.GetAdvanceWidth((ushort)g), collected.GetAdvanceWidth((ushort)g));
            }
        }
        Assert.True(file.Faces[1].TryGetGlyph(0x30, out var zero));
        Assert.Equal(1, zero);
    }

    [Theory]
    [InlineData("add", 100, 0)]
    [InlineData("sub", 200, 0)]
    [InlineData("mul", 210, 0)]
    [InlineData("neg", 150, 0)]
    [InlineData("abs", 120, 0)]
    [InlineData("sqrt", 100, 0)]
    [InlineData("dup", 60, 60)]
    [InlineData("exch", 90, 10)]
    [InlineData("index", 100, 0)]
    [InlineData("roll", 300, 0)]
    [InlineData("ifelse", 111, 0)]
    [InlineData("eq", 100, 0)]
    [InlineData("and", 50, 0)]
    [InlineData("not", 80, 0)]
    [InlineData("putget", 70, 0)]
    [InlineData("drop", 10, 20)]
    public void Charstring_arithmetic_computes_where_the_square_starts(string glyphName, float x, float y)
    {
        // Each glyph moves to the computed point, then draws a 100-unit square up and right of it.
        var typeface = new Typeface(Load("cff-arithmetic.otf"));
        var glyph = GlyphNamed(typeface.Face, glyphName, s_arithmeticGlyphs);
        Assert.Equal(Square(x, y), Outline(typeface, glyph));
    }

    [Fact]
    public void Random_is_in_range_and_the_same_every_time()
    {
        var face = Load("cff-arithmetic.otf");
        var glyph = GlyphNamed(face, "random", s_arithmeticGlyphs);
        // The glyph starts at 100 times the random number, which lies in (0, 1].
        var x = new Typeface(face).GetGlyphBounds(glyph).Left;
        Assert.InRange(x, float.Epsilon, 100);
        Assert.Equal(Square(x, 0), Outline(new Typeface(face), glyph));
        Assert.Equal(Outline(new Typeface(face), glyph), Outline(new Typeface(Load("cff-arithmetic.otf")), glyph));
    }

    [Theory]
    [InlineData("reserved")]
    [InlineData("reservedescape")]
    [InlineData("vsindex")]
    public void Charstrings_with_reserved_operators_draw_nothing(string glyphName)
    {
        // Operator 0, escaped operator 12 1, and CFF2's vsindex in a CFF font.
        var typeface = new Typeface(Load("cff-arithmetic.otf"));
        var glyph = GlyphNamed(typeface.Face, glyphName, s_arithmeticGlyphs);
        Assert.False(typeface.TryGetGlyphOutline(glyph, new OutlineRecorder()));
        Assert.True(typeface.GetGlyphBounds(glyph).IsEmpty);
    }

    [Theory]
    [InlineData(250, 85)]
    [InlineData(100, 70)]
    public void A_charstring_blends_through_the_variation_data_its_private_dict_selects(float weight, float x)
    {
        // The private DICT selects data 1 (regions heavy and light); glyph 1 inherits it and starts at
        // x = 100 + 50 heavy - 30 light. Glyph 2 switches to data 0 (heavy only) and starts at y = 100 + 80 heavy.
        // On the light side only the inherited data moves anything. (The heavy side is checked against fontTools,
        // which gets the light side wrong: it blends inherited glyphs through data 0.)
        var typeface = new Typeface(Load("cff2-vsindex.otf"), new FontVariation("wght", weight));
        Assert.Equal(Square(x, 100), Outline(typeface, 1));
        Assert.Equal(Square(100, 100), Outline(typeface, 2));
        Assert.Equal(Square(200, 200), Outline(typeface, 3));
    }

    [Fact]
    public void A_font_matrix_scales_charstring_units_to_font_units()
    {
        // The charstrings are in 1/20000 em (the matrix is written as 5E-05); the font has 1000 units per em.
        var typeface = new Typeface(Load("cff-fontmatrix.otf"));
        Assert.Equal("M 50 50 L 50 250 L 250 250 L 250 50 Z", Outline(typeface, 1));
        Assert.Equal(Rect.FromLTRB(50, 50, 250, 250), typeface.GetGlyphBounds(1));
    }

    [Fact]
    public void Composites_that_reference_themselves_or_nest_too_deep_draw_nothing()
    {
        var typeface = new Typeface(Load("composite-cycle.ttf"));
        var face = typeface.Face;
        // Glyphs: .notdef, square, self, ping, pong, then level1 to level18 (each wrapping the previous, shifted by 1).
        foreach (var cyclic in (ReadOnlySpan<ushort>)[2, 3, 4])
        {
            Assert.False(typeface.TryGetGlyphOutline(cyclic, new OutlineRecorder()));
            Assert.True(typeface.GetGlyphBounds(cyclic).IsEmpty);
        }
        for (var level = 1; level <= 18; level++)
        {
            var glyph = (ushort)(4 + level);
            var drawn = typeface.TryGetGlyphOutline(glyph, new OutlineRecorder());
            // Level n puts its innermost composite n - 1 levels down; nesting may reach the limit, not pass it.
            Assert.Equal(level <= GlyfOutlines.MaxDepth, drawn);
            if (drawn) Assert.Equal(Rect.FromLTRB(level, 0, level + 100, 100), typeface.GetGlyphBounds(glyph));
        }
        Assert.Equal(23, face.GlyphCount);
    }

    [Fact]
    public void Runaway_subroutines_draw_nothing_and_stop_quickly()
    {
        var typeface = new Typeface(Load("cff-recursion.otf"));
        Assert.True(typeface.TryGetGlyphOutline(1, new OutlineRecorder()));
        Assert.False(typeface.TryGetGlyphOutline(2, new OutlineRecorder()));
        Assert.False(typeface.TryGetGlyphOutline(3, new OutlineRecorder()));
        Assert.True(typeface.GetGlyphBounds(3).IsEmpty);
        // A subroutine that calls itself hits the nesting limit; one that fans out four ways ten deep, the operation
        // budget. Both are checked before the work they allow, so what stops a glyph bounds its cost.
        Assert.Equal("Charstring subroutines nest too deep.", DecodeError(typeface, 2));
        Assert.Equal("A charstring runs too long.", DecodeError(typeface, 3));
    }

    [Fact]
    public void A_composite_that_multiplies_variation_work_draws_nothing_when_varied()
    {
        var face = Load("gvar-work.ttf");
        // Halfway along the axis every tuple applies (each peaks somewhere between the default and the maximum).
        var varied = new Typeface(face, new FontVariation("wght", 650));
        Assert.True(varied.IsVariationInstance);
        // The small glyph alone (2000 tuples) is fine; 1024 copies of it would apply 2 million tuples.
        Assert.True(varied.TryGetGlyphOutline(1, new OutlineRecorder()));
        Assert.False(varied.TryGetGlyphOutline(2, new OutlineRecorder()));
        // What stops it is the variation budget, which each tuple is charged before its work is done.
        Assert.Contains("too much variation data", DecodeError(varied, 2), StringComparison.Ordinal);
        // At the default instance no tuple applies, and the composite draws.
        Assert.True(new Typeface(face).TryGetGlyphOutline(2, new OutlineRecorder()));
    }

    [Fact]
    public void A_font_with_too_many_axes_is_rejected()
    {
        var error = Assert.Throws<InvalidFontException>(() => Load("too-many-axes.ttf"));
        Assert.Contains("129 variation axes", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("fdselect-unknown.otf", "FDSelect has an unknown format 5.")]
    [InlineData("cff2-no-fdselect.otf", "The CFF2 font has several font dicts but no FDSelect.")]
    public void Fonts_that_cannot_say_which_font_dict_a_glyph_uses_are_rejected(string font, string message)
    {
        var error = Assert.Throws<InvalidFontException>(() => Load(font));
        Assert.Equal(message, error.Message);
    }

    internal static FontFace Load(string name) => FontFile.Load(System.IO.Path.Combine(Directory, name)).Faces[0];

    private static string Outline(Typeface typeface, ushort glyph) => OutlineRecorder.Of(typeface, glyph);

    /// <summary>
    /// Why decoding the glyph fails. Limits on decoding work are checked before the work they allow, so the error
    /// shows which limit stopped a runaway glyph, and that its cost stayed within it, however loaded the machine.
    /// </summary>
    private static string DecodeError(Typeface typeface, ushort glyph)
    {
        var points = GlyphPoints.Rent();
        try
        {
            return Assert.Throws<InvalidFontException>(() => typeface.Decode(glyph, points)).Message;
        }
        finally
        {
            points.Return();
        }
    }

    /// <summary>A 100-unit square drawn up and right from (x, y), as the CFF test glyphs draw it.</summary>
    private static string Square(float x, float y) => $"M {x} {y} L {x} {y + 100} L {x + 100} {y + 100} L {x + 100} {y} Z";

    private static void AssertMaps(string font, params (int CodePoint, int Glyph)[] expected)
    {
        var face = Load(font);
        foreach (var (codePoint, glyph) in expected)
        {
            face.TryGetGlyph(codePoint, out var actual);
            Assert.True(actual == glyph, $"U+{codePoint:X4} maps to {actual}, expected {glyph}");
        }
    }

    /// <summary>Glyph IDs follow the order the generator lists the glyphs in, after .notdef.</summary>
    private static ushort GlyphNamed(FontFace face, string name, params string[] order)
    {
        var index = Array.IndexOf(order, name);
        Assert.True(index >= 0 && index + 1 < face.GlyphCount);
        return (ushort)(index + 1);
    }

    private static string SourceDirectory([CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;
}
