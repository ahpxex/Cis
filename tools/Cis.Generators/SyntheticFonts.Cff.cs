using System.Buffers.Binary;
using System.Text;
using Cis.Generators.OpenType;
using Cis.Generators.OpenType.Layout;

namespace Cis.Generators;

internal static partial class SyntheticFonts
{
    /// <summary>The fonts with CFF or CFF2 outlines.</summary>
    private static IEnumerable<(string Name, Func<byte[]> Build)> CffFonts() =>
    [
        ("cff-operators.otf", CffOperators),
        ("cff-arithmetic.otf", CffArithmetic),
        ("cff-fontmatrix.otf", CffFontMatrix),
        ("cff-seac-charset0.otf", CffSeacCharset0),
        ("cff-seac-isoadobe.otf", CffSeacIsoAdobe),
        ("cff2-vsindex.otf", Cff2VsIndex),
        ("cff-recursion.otf", CffRecursion),
        ("fdselect-unknown.otf", FdSelectUnknown),
        ("cff2-no-fdselect.otf", Cff2NoFdSelect),
    ];

    /// <summary>
    /// A CFF font as the script's <c>setupCFF</c> fonts are built: the glyphs in order mapped from
    /// <paramref name="cmap"/>, each advance <paramref name="advance"/> with a left side bearing of 0, ascender 800 and
    /// descender -200, the family's name with the style Regular, post format 3. <paramref name="os2Metrics"/> gives
    /// OS/2 the same ascender and descender (otherwise fontBuilder's zeros). Without <paramref name="measure"/>,
    /// fontTools measures nothing on saving (it can't run what the glyphs use).
    /// </summary>
    private static FontBuilder CffFont(string family, string fontName, IReadOnlyList<(string Name, CffCharString CharString)> glyphs,
        IReadOnlyDictionary<int, string> cmap, int advance, bool os2Metrics, Dictionary<string, object>? top = null,
        CffPrivate? privateDict = null, bool measure = true)
    {
        var cff = new CffTable
        {
            FontName = fontName,
            GlyphOrder = [.. glyphs.Select(g => g.Name)],
            CharStrings = [.. glyphs.Select(g => g.CharString)],
            Top = top ?? new(StringComparer.Ordinal) { ["FullName"] = family },
            Private = privateDict ?? new(),
        };
        return CffBuilder(family, cff, cmap, advance, os2Metrics, measure, PostFormat.NoNames);
    }

    private static FontBuilder CffBuilder(string family, CffTable cff, IReadOnlyDictionary<int, string> cmap, int advance, bool os2Metrics, bool measure,
        PostFormat post)
    {
        var builder = new FontBuilder(cff.GlyphOrder)
        {
            Timestamp = Timestamp,
            CharacterMap = cmap,
            Cff = cff,
            Metrics = cff.GlyphOrder.ToDictionary(name => name, _ => (advance, 0)),
            Post = post,
            RecalculateBounds = measure,
            Ascender = 800,
            Descender = -200,
            TypoAscender = os2Metrics ? 800 : 0,
            TypoDescender = os2Metrics ? -200 : 0,
            WinAscent = os2Metrics ? 800 : 0,
            WinDescent = os2Metrics ? 200 : 0,
        };
        builder.AddName(family, 1);
        builder.AddName("Regular", 2);
        return builder;
    }

    private static List<(string, CffCharString)> Programs(IEnumerable<(string Name, object[] Program)> programs) =>
        [.. programs.Select(p => (p.Name, CffCharString.Of(p.Program)))];

    /// <summary>
    /// cff-operators.otf: every path operator: flex and its variants, curve and line combinations with odd argument
    /// counts, hint masks after implicit stems, a seac accent, div (SyntheticTests, and the reference data).
    /// </summary>
    private static byte[] CffOperators()
    {
        var glyphs = Programs([
            (".notdef", ["endchar"]),
            ("flex", [100, 100, "rmoveto", 50, 20, 50, 20, 50, 0, 50, -20, 50, -20, 50, 0, 50, "flex", 0, 100, "rlineto", "endchar"]),
            ("hflex", [100, 100, "rmoveto", 50, 60, 30, 60, 50, 60, 70, "hflex", 0, 100, "rlineto", "endchar"]),
            ("hflex1", [100, 100, "rmoveto", 50, 20, 60, 30, 70, 60, 50, -25, 40, "hflex1", 0, 100, "rlineto", "endchar"]),
            ("flex1", [100, 100, "rmoveto", 20, 50, 30, 60, 10, 70, 10, -70, 30, -60, 20, "flex1", -100, 0, "rlineto", "endchar"]),
            ("curvelines", [100, 100, "rmoveto", 10, 50, 40, 60, 50, 10, 10, -50, 40, -60, 50, -10, 30, 40, "rcurveline", "endchar"]),
            ("linecurves", [100, 100, "rmoveto", 50, 0, 0, 50, 30, 20, 40, 40, 10, 50, "rlinecurve", "endchar"]),
            // Odd counts: vvcurveto and hhcurveto take a leading delta.
            ("vvhh", [100, 100, "rmoveto", 15, 50, 30, 40, 60, 50, 20, 30, 40, "vvcurveto", 25, 40, 30, -20, 50, 40, 10, 20, 30, "hhcurveto", "endchar"]),
            // Alternating curves with a final extra delta.
            ("alternating", [100, 100, "rmoveto", 50, 30, 40, 60, 40, 50, -30, -40, 10, "hvcurveto", 60, 30, 40, 50, 20, "vhcurveto", "endchar"]),
            // Stems, a hint mask that also declares implicit vertical stems, then a counter mask.
            ("hinted", [10, 20, 100, 30, "hstemhm", 40, 50, "hintmask", new byte[] { 0b11100000 }, 100, 100, "rmoveto",
                200, 0, "rlineto", 0, 200, "rlineto", "cntrmask", new byte[] { 0b11000000 }, -200, 0, "rlineto", "endchar"]),
            ("divided", [700, 7, "div", 100, "rmoveto", 300, 3, "div", 0, "rlineto", 0, 150, "rlineto", "endchar"]),
            .. s_seacPrograms]);
        return CffFont("Cis CFF Operators", "CisCffOperators", glyphs, Letters('a', glyphs.Skip(1).Select(g => g.Item1)), 700, os2Metrics: true).Build();
    }

    private static readonly (string Name, object[] Program)[] s_seacPrograms =
    [
        ("A", [100, 0, "rmoveto", 200, 600, "rlineto", 200, -600, "rlineto", "endchar"]),
        ("acute", [250, 650, "rmoveto", 80, 120, "rlineto", -40, 10, "rlineto", "endchar"]),
        // seac: base character A (standard code 65) with acute (code 194) offset by (50, 30).
        ("Aacute", [50, 30, 65, 194, "endchar"]),
    ];

    /// <summary>
    /// cff-arithmetic.otf: each glyph draws a 100-unit square placed by an arithmetic or storage operator, or random,
    /// and three glyphs use reserved operators (SyntheticTests states what each draws). fontTools can't run these, so
    /// nothing is measured.
    /// </summary>
    private static byte[] CffArithmetic()
    {
        object[] tail = [0, 100, "rlineto", 100, 0, "rlineto", 0, -100, "rlineto", "endchar"];
        object[] Square(params object[] head) => [.. head, .. tail];
        var glyphs = Programs([
            (".notdef", ["endchar"]),
            ("add", Square(30, 70, "add", 0, "rmoveto")),
            ("sub", Square(300, 100, "sub", 0, "rmoveto")),
            ("mul", Square(7, 30, "mul", 0, "rmoveto")),
            ("neg", Square(-150, "neg", 0, "rmoveto")),
            ("abs", Square(-120, "abs", 0, "rmoveto")),
            ("sqrt", Square(10000, "sqrt", 0, "rmoveto")),
            ("dup", Square(60, "dup", "rmoveto")),
            ("exch", Square(10, 90, "exch", "rmoveto")),
            ("index", Square(30, 70, 1, "index", "add", "exch", "drop", 0, "rmoveto")),
            ("roll", Square(100, 200, 300, 3, 1, "roll", "drop", "drop", 0, "rmoveto")),
            ("ifelse", Square(111, 222, 5, 9, "ifelse", 0, "rmoveto")),
            ("eq", Square(7, 7, "eq", 100, "mul", 0, "rmoveto")),
            ("and", Square(1, 0, "and", 1, "or", 50, "mul", 0, "rmoveto")),
            ("not", Square(0, "not", 80, "mul", 0, "rmoveto")),
            ("putget", Square(70, 3, "put", 3, "get", 0, "rmoveto")),
            ("drop", Square(10, 20, 30, "drop", "rmoveto")),
            ("random", Square("random", 100, "mul", 0, "rmoveto"))]);
        // Reserved operators: plain 0, escaped 12 1 (vstem3 in Type 1), and CFF2's vsindex in CFF.
        glyphs.Add(("reserved", CffCharString.Raw([239, 0])));
        glyphs.Add(("reservedescape", CffCharString.Raw([239, 12, 1])));
        glyphs.Add(("vsindex", CffCharString.Raw([139, 15])));
        return CffFont("Cis CFF Arithmetic", "CisCffArithmetic", glyphs, Letters('a', glyphs.Skip(1).Select(g => g.Item1)), 500, os2Metrics: false,
            measure: false).Build();
    }

    /// <summary>
    /// cff-fontmatrix.otf: charstrings in units of 1/20000 em in a 1000-unit font, so outlines come out at 1/20 of their
    /// charstring size; the matrix is written as reals with negative exponents (5E-05) and the private DICT holds one
    /// with a positive exponent (2E3).
    /// </summary>
    private static byte[] CffFontMatrix()
    {
        var glyphs = Programs([
            (".notdef", ["endchar"]),
            ("square", [1000, 1000, "rmoveto", 0, 4000, "rlineto", 4000, 0, "rlineto", 0, -4000, "rlineto", "endchar"])]);
        var top = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["FullName"] = "Cis CFF Matrix",
            ["FontMatrix"] = new object[] { 0.00005, 0, 0, 0.00005, 0, 0 },
        };
        var privateDict = new CffPrivate { Values = new(StringComparer.Ordinal) { ["BlueShift"] = 2000.0 } };
        return CffFont("Cis CFF Matrix", "CisCffMatrix", glyphs, new Dictionary<int, string> { ['a'] = "square" }, 500, os2Metrics: false, top, privateDict).Build();
    }

    private static readonly Dictionary<int, string> s_seacCmap = new() { [0xC1] = "Aacute", [0xB4] = "acute", [0x41] = "A" };

    /// <summary>
    /// cff-seac-charset0.otf: a seac accent resolved through a charset in format 0, its glyphs out of string id order so
    /// that no range is shorter than listing them.
    /// </summary>
    private static byte[] CffSeacCharset0()
    {
        var programs = s_seacPrograms.ToDictionary(p => p.Name, p => p.Program);
        var glyphs = Programs([(".notdef", ["endchar"]), ("Aacute", programs["Aacute"]), ("acute", programs["acute"]), ("A", programs["A"])]);
        return CffFont("Cis Seac Charset0", "CisSeacCharset0", glyphs, s_seacCmap, 700, os2Metrics: true).Build();
    }

    /// <summary>
    /// cff-seac-isoadobe.otf: a seac accent resolved through the predefined ISOAdobe charset, its glyphs the charset's
    /// first ones in its order, up to Aacute.
    /// </summary>
    private static byte[] CffSeacIsoAdobe()
    {
        var programs = s_seacPrograms.ToDictionary(p => p.Name, p => p.Program);
        var glyphs = CffStandard.Strings.Take(CffStandard.Id("Aacute") + 1)
            .Select(name => (name, CffCharString.Of(programs.GetValueOrDefault(name) ?? ["endchar"])))
            .ToList();
        return CffFont("Cis Seac ISOAdobe", "CisSeacISOAdobe", glyphs, s_seacCmap, 700, os2Metrics: true).Build();
    }

    /// <summary>
    /// cff2-vsindex.otf: two sets of variation data, a private DICT that selects one with vsindex and blends its hint
    /// values, and charstrings that blend through it or switch with vsindex (SyntheticTests). Built without measuring,
    /// as the script did.
    /// </summary>
    private static byte[] Cff2VsIndex()
    {
        object[] tail = [0, 100, "rlineto", 100, 0, "rlineto", 0, -100, "rlineto"];
        var glyphs = Programs([
            (".notdef", []),
            // The private DICT selects data 1 (regions heavy and light): x = 100 + 50 heavy - 30 light.
            ("inherited", [100, 50, -30, 1, "blend", 100, "rmoveto", .. tail]),
            // Switches to data 0 (heavy only): y = 100 + 80 heavy.
            ("switched", [0, "vsindex", 100, 100, 80, 1, "blend", "rmoveto", .. tail]),
            ("plain", [200, 200, "rmoveto", .. tail])]);
        var privateDict = new CffPrivate
        {
            Values = new(StringComparer.Ordinal)
            {
                ["vsindex"] = 1,
                ["BlueValues"] = new object[][] { [-10, 2, 1], [0, 0, 0], [500, 10, -5], [510, 10, -5] },
            },
        };
        var cff = new CffTable
        {
            IsCff2 = true,
            GlyphOrder = [.. glyphs.Select(g => g.Item1)],
            CharStrings = [.. glyphs.Select(g => g.Item2)],
            FontDicts = [privateDict],
            VarStore = new VariationStore(
                ["wght"],
                [new Dictionary<string, RegionAxis> { ["wght"] = new(0, 1, 1) }, new Dictionary<string, RegionAxis> { ["wght"] = new(-1, -1, 0) }],
                [new VariationData([0], []), new VariationData([0, 1], [])]),
        };
        var builder = CffBuilder("Cis CFF2 VsIndex", cff, Letters('a', glyphs.Skip(1).Select(g => g.Item1)), 500, os2Metrics: true, measure: false,
            PostFormat.Names);
        WeightAxis(builder);
        return builder.Build();
    }

    /// <summary>
    /// cff-recursion.otf, malformed: a local subroutine that calls itself, and subroutines that fan out ten levels deep,
    /// four calls each, within the nesting limit but past the operation budget (SyntheticTests). Built without
    /// measuring, which would run the recursion.
    /// </summary>
    private static byte[] CffRecursion()
    {
        // Local subroutines are called with a bias of 107: index i is called as i - 107.
        var subrs = new List<CffCharString>
        {
            CffCharString.Of(-107, "callsubr", "return"),
            CffCharString.Of(-105, "callsubr", -105, "callsubr", -105, "callsubr", -105, "callsubr", "return"),
        };
        for (var level = 2; level < 10; level++)
        {
            var next = level + 1 - 107;
            subrs.Add(CffCharString.Of([.. Enumerable.Repeat<object[]>([next, "callsubr"], 4).SelectMany(p => p), "return"]));
        }
        subrs.Add(CffCharString.Of("return"));
        var glyphs = Programs([
            (".notdef", ["endchar"]),
            ("square", [100, 100, "rmoveto", 0, 100, "rlineto", 100, 0, "rlineto", "endchar"]),
            ("recursive", [100, 100, "rmoveto", -107, "callsubr", "endchar"]),
            ("fanout", [100, 100, "rmoveto", -106, "callsubr", "endchar"])]);
        return CffFont("Cis CFF Recursion", "CisCffRecursion", glyphs, Letters('a', glyphs.Skip(1).Select(g => g.Item1)), 500, os2Metrics: false,
            privateDict: new CffPrivate { Subrs = subrs }, measure: false).Build();
    }

    /// <summary>
    /// fdselect-unknown.otf, malformed: cid-fdselect0.otf with the format byte of its FDSelect changed to 5, a format
    /// that does not exist (SyntheticTests). Only that byte changes, so the font's checksums are those of the original.
    /// </summary>
    /// <remarks>
    /// cid-fdselect0.otf is not built here but committed as fontTools 4.63's subsetter made it: NotoSansCJKsc-Subset.otf
    /// from the test fonts subset to "永国A" (no layout features, the .notdef outline kept), its FDSelect forced to
    /// format 0. cff2-fdselect4.otf was made the same way from NotoSansCJKsc-VF-Subset.otf with FDSelect format 4.
    /// </remarks>
    private static byte[] FdSelectUnknown()
    {
        var file = File.ReadAllBytes(Sources.InRepository(Directory + "cid-fdselect0.otf"));
        var (tableOffset, length) = TableLocation(file, "CFF ");
        var cff = file[tableOffset..(tableOffset + length)];
        var fdSelect = CffReader.TopDictOffset(cff, "FDSelect") ?? throw new GeneratorException("cid-fdselect0.otf has no FDSelect");
        if (file[tableOffset + fdSelect] != 0) throw new GeneratorException("cid-fdselect0.otf's FDSelect is not in format 0");
        file[tableOffset + fdSelect] = 5;
        return file;
    }

    /// <summary>
    /// cff2-no-fdselect.otf, malformed: cff2-fdselect4.otf (committed as fontTools' subsetter made it, see
    /// <see cref="FdSelectUnknown"/>), which has several font DICTs, with its CFF2 written again without the FDSelect, as
    /// fontTools writes a CFF2 it has read (SyntheticTests). The other tables are kept, but for head's modified time,
    /// which fontTools stamped as it saved.
    /// </summary>
    private static byte[] Cff2NoFdSelect()
    {
        var source = Sfnt.Read(Sources.InRepository(Directory + "cff2-fdselect4.otf"));
        var cff2 = CffReader.ReadCff2(source.Table("CFF2")!);
        if (cff2.FontDicts!.Count < 2) throw new GeneratorException("cff2-fdselect4.otf has a single font DICT");
        var withoutFdSelect = new CffTable
        {
            IsCff2 = true,
            GlyphOrder = cff2.GlyphOrder,
            CharStrings = cff2.CharStrings,
            GlobalSubrs = cff2.GlobalSubrs,
            Top = cff2.Top,
            FontDicts = cff2.FontDicts,
            VarStore = cff2.VarStore,
        };
        var head = (byte[])source.Table("head")!.Clone();
        BinaryPrimitives.WriteUInt64BigEndian(head.AsSpan(28), Timestamp);
        var tables = source.Tables.Select(t => (t.Tag, t.Tag switch
        {
            "CFF2" => withoutFdSelect.Compile(recalculateBounds: false),
            "head" => head,
            _ => t.Data,
        }));
        return SfntWriter.Write(tables, SfntWriter.Cff);
    }

    /// <summary>Where a table is in a font file, from its directory.</summary>
    private static (int Offset, int Length) TableLocation(byte[] file, string tag)
    {
        var count = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(4));
        for (var i = 0; i < count; i++)
        {
            var record = file.AsSpan(12 + 16 * i);
            if (Encoding.Latin1.GetString(record[..4]) != tag) continue;
            return ((int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]), (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]));
        }
        throw new GeneratorException($"no '{tag}' table");
    }
}
