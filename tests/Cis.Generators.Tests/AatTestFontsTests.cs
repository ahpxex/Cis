using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Cis.Generators.OpenType;

namespace Cis.Generators.Tests;

/// <summary>
/// The AatTest-*.ttf fonts' data: every Apple table <see cref="AatTestFonts"/> assembles is the committed font's, byte
/// for byte; the lists name each font once, and say which OpenType tables it has and how long the padded ones are; the
/// glyph set is the fonts' glyph order, character map, metrics and outlines; and the feature files are the text the
/// fonts' tables were compiled from.
/// </summary>
public class AatTestFontsTests
{
    private const string FontDirectory = "tests/Cis.Testing/Fonts/";

    [Fact]
    public void The_kern_fonts_have_these_tables()
    {
        foreach (var font in AatTestFonts.KernFonts())
        {
            var sfnt = Read(font.Name);
            AssertTable(sfnt, font.Name, "kern", font.Kern);
            AssertHas(sfnt, font.Name, "GPOS", font.Gpos);
            AssertHas(sfnt, font.Name, "GSUB", false);
        }
    }

    [Fact]
    public void The_kerx_fonts_have_these_tables()
    {
        foreach (var font in AatTestFonts.KerxFonts())
        {
            var sfnt = Read(font.Name);
            AssertTable(sfnt, font.Name, "kerx", font.Kerx);
            AssertTable(sfnt, font.Name, "ankr", font.Ankr);
            AssertTable(sfnt, font.Name, "kern", font.Kern);
            AssertHas(sfnt, font.Name, "GPOS", font.Gpos);
            AssertHas(sfnt, font.Name, "GSUB", font.Gsub);
        }
    }

    [Fact]
    public void The_metamorphosis_fonts_have_these_tables()
    {
        string[] apple = ["morx", "mort", "feat", "ltag", "kerx"];
        foreach (var font in AatTestFonts.MorxFonts())
        {
            var sfnt = Read(font.Name);
            foreach (var (tag, data) in font.Tables) AssertTable(sfnt, font.Name, tag, data);
            foreach (var tag in apple.Where(t => !font.Tables.Any(table => table.Tag == t))) AssertTable(sfnt, font.Name, tag, null);
            AssertHas(sfnt, font.Name, "GPOS", font.Gpos);
            AssertHas(sfnt, font.Name, "GSUB", font.Gsub);
            AssertPadded(sfnt, font.Name, font.Pad);
        }
    }

    [Fact]
    public void The_GDEF_fonts_have_these_tables()
    {
        foreach (var font in AatTestFonts.GdefFonts())
        {
            var sfnt = Read(font.Name);
            foreach (var tag in new[] { "GDEF", "GSUB", "GPOS" }) AssertHas(sfnt, font.Name, tag, true);
            AssertPadded(sfnt, font.Name, font.Pad);
        }
    }

    [Fact]
    public void The_tracking_fonts_have_these_tables()
    {
        foreach (var font in AatTestFonts.TrakFonts())
        {
            var sfnt = Read(font.Name);
            AssertTable(sfnt, font.Name, "trak", font.Trak);
            AssertTable(sfnt, font.Name, "STAT", font.Stat);
            AssertHas(sfnt, font.Name, "GPOS", font.Gpos);
        }
    }

    [Fact]
    public void Every_AatTest_font_is_in_exactly_one_list()
    {
        string[] listed =
        [
            .. AatTestFonts.KernFonts().Select(f => f.Name),
            .. AatTestFonts.KerxFonts().Select(f => f.Name),
            .. AatTestFonts.MorxFonts().Select(f => f.Name),
            .. AatTestFonts.GdefFonts().Select(f => f.Name),
            .. AatTestFonts.TrakFonts().Select(f => f.Name),
        ];
        var files = Directory.GetFiles(Sources.InRepository(FontDirectory), "AatTest-*.ttf").Select(Path.GetFileName).Order(StringComparer.Ordinal);
        Assert.Equal(files, listed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_glyph_set_is_the_fonts_glyphs()
    {
        foreach (var name in new[] { "AatTest-Kern.ttf", "AatTest-KernApple.ttf", "AatTest-Gdef.ttf" })
        {
            var sfnt = Read(name);
            var glyphs = AatTestFonts.Glyphs;
            Assert.Equal(glyphs.Count, BinaryPrimitives.ReadUInt16BigEndian(Table(sfnt, name, "maxp").AsSpan(4)));
            Assert.Equal(glyphs, sfnt.GlyphNames());
            for (var gid = 0; gid < glyphs.Count; gid++) Assert.Equal(gid, AatTestFonts.Gid(glyphs[gid]));
            Assert.Equal(
                AatTestFonts.CharacterMap().Select(c => (c.Key, AatTestFonts.Gid(c.Value))),
                sfnt.BestCmapGlyphs().Select(c => (c.Key, c.Value)));

            var hhea = Table(sfnt, name, "hhea");
            var hmtx = Table(sfnt, name, "hmtx");
            int metrics = BinaryPrimitives.ReadUInt16BigEndian(hhea.AsSpan(34));
            var head = Table(sfnt, name, "head");
            var longOffsets = BinaryPrimitives.ReadInt16BigEndian(head.AsSpan(50)) == 1;
            var loca = Table(sfnt, name, "loca");
            var glyf = Table(sfnt, name, "glyf");
            for (var gid = 0; gid < glyphs.Count; gid++)
            {
                var glyph = glyphs[gid];
                var metric = Math.Min(gid, metrics - 1);
                int advance = BinaryPrimitives.ReadUInt16BigEndian(hmtx.AsSpan(4 * metric));
                int bearing = gid < metrics
                    ? BinaryPrimitives.ReadInt16BigEndian(hmtx.AsSpan((4 * gid) + 2))
                    : BinaryPrimitives.ReadInt16BigEndian(hmtx.AsSpan((4 * metrics) + (2 * (gid - metrics))));
                Assert.True(advance == AatTestFonts.Advance(glyph), $"{name}: {glyph}'s advance is {advance}, not {AatTestFonts.Advance(glyph)}");
                Assert.True(bearing == AatTestFonts.LeftSideBearing(glyph), $"{name}: {glyph}'s left side bearing is {bearing}, not {AatTestFonts.LeftSideBearing(glyph)}");

                int Offset(int g) => longOffsets
                    ? (int)BinaryPrimitives.ReadUInt32BigEndian(loca.AsSpan(4 * g))
                    : 2 * BinaryPrimitives.ReadUInt16BigEndian(loca.AsSpan(2 * g));
                var outline = glyf.AsSpan(Offset(gid), Offset(gid + 1) - Offset(gid));
                (int, int, int, int)? box = outline.IsEmpty
                    ? null
                    : (BinaryPrimitives.ReadInt16BigEndian(outline[2..]), BinaryPrimitives.ReadInt16BigEndian(outline[4..]),
                        BinaryPrimitives.ReadInt16BigEndian(outline[6..]), BinaryPrimitives.ReadInt16BigEndian(outline[8..]));
                Assert.True(box == AatTestFonts.Box(glyph), $"{name}: {glyph}'s box is {box}, not {AatTestFonts.Box(glyph)}");
                if (!outline.IsEmpty) Assert.Equal(1, BinaryPrimitives.ReadInt16BigEndian(outline));
            }
        }
    }

    /// <summary>
    /// The feature files are the text the fonts were compiled from: as the Python builder that first made them wrote
    /// them, by their length in UTF-8 and its SHA-256.
    /// </summary>
    [Theory]
    [InlineData(nameof(AatTestFonts.GposFea), 584, "1019c02dd7a1e0ef34dcb0e093485e6dcfd30ac7b8efe67ea14cc84d5034e46a")]
    [InlineData(nameof(AatTestFonts.GdefFea), 217, "23a13d800f70d0f26ec2503bba46efdb604a44c5c533f69c3e3fab37ec2f2e3e")]
    [InlineData(nameof(AatTestFonts.GsubFea), 36, "f9dc34c1410d9211912416b95215bd32a0fec91bae7606f2ffbbe3218b58056f")]
    [InlineData(nameof(AatTestFonts.MorxGsubFea), 100, "24fb30d39cbfea735cf5b2a766399667861579816625adf00d269aee4094bd07")]
    [InlineData(nameof(AatTestFonts.GdefXMarkFea), 304, "9c26eabe5792a4d3805e8edd0b2113a3b0c01f7451a3be2325d6b3460f7179eb")]
    public void The_feature_files_are_the_fonts_text(string name, int length, string sha256)
    {
        var text = name switch
        {
            nameof(AatTestFonts.GposFea) => AatTestFonts.GposFea,
            nameof(AatTestFonts.GdefFea) => AatTestFonts.GdefFea,
            nameof(AatTestFonts.GsubFea) => AatTestFonts.GsubFea,
            nameof(AatTestFonts.MorxGsubFea) => AatTestFonts.MorxGsubFea,
            _ => AatTestFonts.GdefXMarkFea,
        };
        var bytes = Encoding.UTF8.GetBytes(text);
        Assert.Equal(length, bytes.Length);
        Assert.Equal(sha256, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    private static Sfnt Read(string name) => Sfnt.Read(Sources.InRepository(FontDirectory + name));

    private static byte[] Table(Sfnt sfnt, string name, string tag) => sfnt.Table(tag) ?? throw new Xunit.Sdk.XunitException($"{name} has no {tag} table");

    /// <summary>The font's table <paramref name="tag"/> is <paramref name="expected"/>, or the font has none if it is null.</summary>
    private static void AssertTable(Sfnt sfnt, string name, string tag, byte[]? expected)
    {
        var actual = sfnt.Table(tag);
        if (expected is null)
        {
            Assert.True(actual is null, $"{name} has a {tag} table it shouldn't");
            return;
        }
        Assert.True(actual is not null, $"{name} has no {tag} table");
        var first = 0;
        while (first < actual.Length && first < expected.Length && actual[first] == expected[first]) first++;
        Assert.True(
            actual.Length == expected.Length && first == actual.Length,
            $"{name}'s {tag} table ({actual.Length} bytes) and the one made ({expected.Length} bytes) differ from byte {first}");
    }

    private static void AssertHas(Sfnt sfnt, string name, string tag, bool has) =>
        Assert.True(sfnt.Table(tag) is not null == has, $"{name} {(has ? "has no" : "has a")} {tag} table");

    /// <summary>Each table that <paramref name="pad"/> names is as long as it says.</summary>
    private static void AssertPadded(Sfnt sfnt, string name, IReadOnlyList<(string Tag, int Length)>? pad)
    {
        foreach (var (tag, length) in pad ?? [])
            Assert.True(Table(sfnt, name, tag).Length == length, $"{name}'s {tag} table is {Table(sfnt, name, tag).Length} bytes, not the {length} it is padded to");
    }
}
