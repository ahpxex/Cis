using Cis.Generators.OpenType;

namespace Cis.Generators;

internal static partial class SyntheticFonts
{
    /// <summary>
    /// The cmap-*.ttf fonts (SyntheticTests): each maps characters to the glyphs a, b and c (squares 100, 200 and 300
    /// wide) through one form of character map: a subtable format, a platform, a symbol code page, a choice among
    /// subtables, or a table that doesn't hold together.
    /// </summary>
    private static IEnumerable<(string Name, Func<byte[]> Build)> CmapFonts() =>
    [
        ("cmap-format0.ttf", () => CmapFont("cmap-format0.ttf", Mapped(3, 1, FontBuilder.CmapFormat0, CmapIds((0x41, 'a'), (0x42, 'b'), (0xE9, 'c'))))),
        ("cmap-format6.ttf", () => CmapFont("cmap-format6.ttf", Mapped(3, 1, FontBuilder.CmapFormat6, CmapIds((0x30, 'a'), (0x31, 'b'), (0x33, 'c'))))),
        ("cmap-format13.ttf", () => CmapFont("cmap-format13.ttf", Mapped(3, 10, FontBuilder.CmapFormat13,
            Enumerable.Range(0x4E00, 0x10).Select(c => (c, 1)).Concat(Enumerable.Range(0x1F600, 8).Select(c => (c, 2))).ToDictionary()))),
        ("cmap-symbol.ttf", () => CmapFont("cmap-symbol.ttf", Mapped(3, 0, FontBuilder.CmapFormat4, CmapIds((0xF041, 'a'), (0xF042, 'b'))))),
        // U+845B with VS17 has its own glyph and with VS18 the default one; U+8FBA with VS17 has its own too, after U+845B
        // in the same list.
        ("cmap-format14.ttf", () => CmapFont("cmap-format14.ttf",
            Mapped(3, 1, FontBuilder.CmapFormat4, CmapIds((0x845B, 'a'), (0x8FBA, 'b'), (0x41, 'b'))),
            (0, 5, FontBuilder.CmapFormat14(new Dictionary<int, IReadOnlyList<(int, int?)>>
            {
                [0xE0100] = [(0x845B, 3), (0x8FBA, 1)],
                [0xE0101] = [(0x845B, null)],
            }), []))),
        // Only a Mac OS Roman subtable, which maps ASCII as it is.
        ("cmap-mac-only.ttf", () => CmapFont("cmap-mac-only.ttf", Mapped(1, 0, FontBuilder.CmapFormat6, CmapIds((0x41, 'a'), (0x42, 'b'))))),
        // Mac OS Roman: bytes 0xD2 and 0xA5 are U+201C and U+2022.
        ("cmap-macroman.ttf", () => RawCmapFont("cmap-macroman.ttf", [(1, 0, FontBuilder.CmapFormat0(CmapIds((0x41, 'a'), (0xD2, 'b'), (0xA5, 'c'))))])),
        // Another Mac encoding (Turkish), read for ASCII only.
        ("cmap-mac-other.ttf", () => RawCmapFont("cmap-mac-other.ttf", [(1, 35, FontBuilder.CmapFormat0(CmapIds((0x41, 'a'), (0xD2, 'b'))))])),
        // Symbol fonts for legacy Arabic code pages: Arabic letters at the private-use codes HarfBuzz knows them by.
        ("cmap-symbol-simplified-arabic.ttf", () => RawCmapFont("cmap-symbol-simplified-arabic.ttf",
            [(3, 0, FontBuilder.CmapFormat4(CmapIds((0xF141, 'a'), (0xF14A, 'b'), (0x41, 'c'))))], codePage: 0xB200)),
        ("cmap-symbol-traditional-arabic.ttf", () => RawCmapFont("cmap-symbol-traditional-arabic.ttf",
            [(3, 0, FontBuilder.CmapFormat4(CmapIds((0xF241, 'a'), (0xF24C, 'b'))))], codePage: 0xB300)),
        // A symbol font for another code page (Hebrew): read as it is, without moving bytes to U+F000.
        ("cmap-symbol-other-page.ttf", () => RawCmapFont("cmap-symbol-other-page.ttf",
            [(3, 0, FontBuilder.CmapFormat4(CmapIds((0xF041, 'a'), (0x42, 'b'))))], codePage: 0xB100)),
        // A symbol subtable is preferred over Unicode ones; full-repertoire Windows Unicode over the others.
        ("cmap-preference.ttf", () => RawCmapFont("cmap-preference.ttf",
        [
            (0, 3, FontBuilder.CmapFormat4(CmapIds((0x41, 'a')))),
            (3, 0, FontBuilder.CmapFormat4(CmapIds((0x41, 'b')))),
            (3, 1, FontBuilder.CmapFormat4(CmapIds((0x41, 'c')))),
        ])),
        ("cmap-full-repertoire.ttf", () => RawCmapFont("cmap-full-repertoire.ttf",
        [
            (0, 4, CmapGroups(12, [(0x41, 0x41, 1)])),
            (3, 1, FontBuilder.CmapFormat4(CmapIds((0x41, 'b')))),
            (3, 10, CmapGroups(12, [(0x41, 0x41, 3)])),
        ])),
        ("cmap-format10.ttf", () => RawCmapFont("cmap-format10.ttf", [(3, 10, CmapFormat10(0x1F600, [1, 0, 2]))])),
        // The preferred subtables don't hold together (groups past the end, an offset outside the table): the next one
        // maps.
        ("cmap-broken.ttf", () => RawCmapFont("cmap-broken.ttf",
        [
            (0, 3, FontBuilder.CmapFormat4(CmapIds((0x41, 'a')))),
            (3, 1, CmapGroups(12, [(0x41, 0x41, 2)], count: 1000)),
            (3, 10, 1 << 20),
        ])),
        // A version HarfBuzz doesn't read: nothing maps.
        ("cmap-version1.ttf", () => RawCmapFont("cmap-version1.ttf", [(3, 1, FontBuilder.CmapFormat4(CmapIds((0x41, 'a'))))], version: 1)),
    ];

    private static readonly (string, TrueTypeGlyph)[] s_cmapGlyphs =
    [
        (".notdef", TrueTypeGlyph.Empty),
        ("a", Square(0, 0, 100)),
        ("b", Square(0, 0, 200)),
        ("c", Square(0, 0, 300)),
    ];

    /// <summary>Characters to the glyph ids of a, b and c, named by their letters.</summary>
    private static Dictionary<int, int> CmapIds(params (int Character, char Glyph)[] pairs) =>
        pairs.ToDictionary(p => p.Character, p => p.Glyph - 'a' + 1);

    /// <summary>A subtable compiled from <paramref name="map"/> in a format, with the characters it maps.</summary>
    private static (int, int, byte[], IReadOnlyCollection<int>) Mapped(int platform, int encoding,
        Func<IReadOnlyDictionary<int, int>, byte[]> format, Dictionary<int, int> map) => (platform, encoding, format(map), map.Keys);

    /// <summary>
    /// The font of the cmap fonts' glyphs, named after its file, set up with A mapped to a (from which OS/2's Unicode
    /// ranges are worked out).
    /// </summary>
    private static FontBuilder CmapBase(string name) => TrueType("Cis " + name, s_cmapGlyphs, new Dictionary<int, string> { [0x41] = "a" });

    /// <summary>
    /// A font whose cmap fontTools compiled from <paramref name="subtables"/>: OS/2's first and last characters then
    /// come from those of the Unicode subtables (platform 0, or 3 with encoding 0, 1 or 10).
    /// </summary>
    private static byte[] CmapFont(string name, params (int Platform, int Encoding, byte[] Data, IReadOnlyCollection<int> Characters)[] subtables)
    {
        var builder = CmapBase(name);
        builder.SetTable("cmap", FontBuilder.CmapTable([.. subtables.Select(s => (s.Platform, s.Encoding, s.Data))]));
        builder.CmapCharacters = [.. subtables.Where(s => s.Platform == 0 || (s.Platform == 3 && s.Encoding is 0 or 1 or 10)).SelectMany(s => s.Characters)];
        return builder.Build();
    }

    /// <summary>
    /// A font whose cmap is assembled from subtable bytes as the script did it: the records sorted by platform and
    /// encoding, each subtable written after them in turn (none shared), or an offset given as a number pointing where
    /// it will. With <paramref name="codePage"/>, OS/2 is version 0 and names the Windows 3.1 code page in the high byte
    /// of fsSelection, as symbol fonts for legacy code pages do.
    /// </summary>
    private static byte[] RawCmapFont(string name, IReadOnlyList<(int Platform, int Encoding, OneOf Subtable)> records, int version = 0, int? codePage = null)
    {
        var sorted = records.OrderBy(r => r.Platform).ThenBy(r => r.Encoding).ToList();
        var head = new ByteWriter().U16(version).U16(sorted.Count);
        var tail = new ByteWriter();
        var start = 4 + 8 * sorted.Count;
        foreach (var (platform, encoding, subtable) in sorted)
        {
            head.U16(platform).U16(encoding).U32(subtable.Data is null ? subtable.Offset : start + tail.Length);
            if (subtable.Data is { } data) tail.Bytes(data);
        }
        var builder = CmapBase(name);
        builder.SetTable("cmap", [.. head.ToArray(), .. tail.ToArray()]);
        if (codePage is { } page)
        {
            builder.Os2Version = 0;
            builder.Selection = page | 0x40;
        }
        return builder.Build();
    }

    /// <summary>A subtable's bytes, or an offset to put in its record instead.</summary>
    private readonly record struct OneOf(byte[]? Data, long Offset)
    {
        public static implicit operator OneOf(byte[] data) => new(data, 0);

        public static implicit operator OneOf(long offset) => new(null, offset);

        public static implicit operator OneOf(int offset) => new(null, offset);
    }

    /// <summary>A format 12 or 13 subtable of the groups given, with the group count written as <paramref name="count"/>.</summary>
    private static byte[] CmapGroups(int format, (int Start, int End, int Glyph)[] groups, int? count = null)
    {
        var data = new ByteWriter().U16(format).U16(0).U32(16 + 12 * groups.Length).U32(0).U32(count ?? groups.Length);
        foreach (var (start, end, glyph) in groups) data.U32(start).U32(end).U32(glyph);
        return data.ToArray();
    }

    /// <summary>A format 10 subtable (which fontTools doesn't write): glyph ids for the characters from <paramref name="start"/>.</summary>
    private static byte[] CmapFormat10(int start, int[] glyphs)
    {
        var body = new ByteWriter().U32(start).U32(glyphs.Length);
        foreach (var glyph in glyphs) body.U16(glyph);
        return [.. new ByteWriter().U16(10).U16(0).U32(12 + body.Length).U32(0).ToArray(), .. body.ToArray()];
    }
}
