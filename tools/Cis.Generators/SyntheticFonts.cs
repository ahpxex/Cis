using Cis.Generators.OpenType;

namespace Cis.Generators;

/// <summary>
/// Builds the small synthetic fonts in <c>tests/Cis.Text.Tests/Synthetic</c> that reach what the real test fonts never
/// use: outlines, character maps, variations, color glyphs, bitmaps and names in each form the reader takes, fonts
/// malformed one way each, and families for font matching. Each is built as fontTools 4.63 first built it, so the files
/// come out unchanged (but for sbix.ttf's PNG images, written by <see cref="StablePng"/> to the same pixels; cbdt.ttf,
/// made here first, is laid out as fontTools would write it, which reads it and saves it back byte for byte);
/// Cis.Generators.Tests checks they do, and that every font in the directory is built here or listed in
/// <see cref="Frozen"/>.
/// </summary>
/// <remarks>
/// <code>dotnet run -c Release --project tools/Cis.Generators -- synthetic-fonts</code>
/// Run it when a font's definition changes, then <c>tests/Cis.Text.Tests/Reference/make_reference.py</c> for the data
/// fontTools reads from them. What each font holds and which tests read it is in the summary of the method that builds
/// it.
/// </remarks>
internal static partial class SyntheticFonts
{
    public const string Directory = "tests/Cis.Text.Tests/Synthetic/";

    /// <summary>
    /// head's created and modified time: the script set <c>SOURCE_DATE_EPOCH=0</c>, so fontTools stamped 1970-01-01,
    /// in seconds since 1904.
    /// </summary>
    private const ulong Timestamp = 2082844800;

    /// <summary>
    /// The fonts in the directory that are not built here but kept as fontTools 4.63's subsetter (<c>pyftsubset</c>) made
    /// them, which is not ported: the test fonts' real CID-keyed outlines cut down to a few glyphs.
    /// </summary>
    /// <remarks>
    /// Each was subset with no layout features, the .notdef outline kept, from the test fonts in
    /// <c>tests/Cis.Testing/Fonts</c>:
    /// <list type="bullet">
    /// <item>cid-fdselect0.otf: NotoSansCJKsc-Subset.otf to "永国A", its FDSelect forced to format 0 (ReferenceTests;
    /// fdselect-unknown.otf is made from it).</item>
    /// <item>cff2-fdselect4.otf: NotoSansCJKsc-VF-Subset.otf to "永国A", its FDSelect forced to format 4 (ReferenceTests;
    /// cff2-no-fdselect.otf is made from it).</item>
    /// <item>instances.ttc: SourceSans3-Subset.otf and NotoSans-VF-Subset.ttf to "Aa" and NotoSansCJKsc-VF-Subset.otf to
    /// "永A", every name kept so the named instances keep their PostScript names, saved as one collection: a static face
    /// and two variable ones as system collections hold them (LoadingTests, FuzzTests).</item>
    /// </list>
    /// </remarks>
    public static readonly string[] Frozen = ["cid-fdselect0.otf", "cff2-fdselect4.otf", "instances.ttc"];

    /// <summary>Every font, by file name, and how it is built.</summary>
    public static IEnumerable<(string Name, Func<byte[]> Build)> All() =>
    [
        ("composites.ttf", () => CompositesFont().Build()),
        ("composite-cycle.ttf", CompositeCycle),
        ("names-legacy.ttf", NamesLegacy),
        .. s_matchStatic.Select(f => (f.File, (Func<byte[]>)(() => MatchFace("Cis Match", f.Style, f.Weight, f.Width, f.Selection, f.ItalicAngle).Build()))),
        ("match-variable.ttf", MatchVariable),
        ("match-variable-italic.ttf", MatchVariableItalic),
        ("symbols.ttf", Symbols),
        .. CmapFonts(),
        ("collection.ttc", Collection),
        ("too-many-axes.ttf", TooManyAxes),
        ("gvar-long.ttf", GvarLong),
        ("gvar-work.ttf", GvarWork),
        ("sbix.ttf", Sbix),
        ("cbdt.ttf", Cbdt),
        .. ColrFonts(),
        .. CffFonts(),
    ];

    public static string Run(string[] args)
    {
        if (args.Length != 0) throw GeneratorException.Usage();
        var written = 0;
        var fonts = 0;
        foreach (var (name, build) in All())
        {
            fonts++;
            if (Sources.WriteIfChanged(Sources.InRepository(Directory + name), build())) written++;
        }
        return $"{fonts} fonts, {written} changed";
    }

    /// <summary>A square from (x, y), <paramref name="size"/> wide, drawn as TTGlyphPen draws it.</summary>
    private static TrueTypeGlyph Square(int x, int y, int size) => TrueTypeGlyph.Rectangle(x, y, x + size, y + size);

    /// <summary>A quadratic contour with consecutive off-curve points and one with no on-curve point at all.</summary>
    private static TrueTypeGlyph Blob() => new GlyphPen()
        .MoveTo(100, 0).QCurveTo([(300, 0), (400, 200), (300, 400)], (100, 400)).LineTo(50, 200).ClosePath()
        .QCurveTo([(500, 100), (600, 200), (500, 300), (400, 200)], null).ClosePath()
        .Glyph();

    private static GlyphComponent Component(string glyph, double x = 0, double y = 0, (double, double, double, double)? transform = null, int flags = 0) =>
        new(glyph) { X = x, Y = y, Transform = transform, Flags = flags };

    /// <summary>
    /// A TrueType font as the script's <c>truetype</c> helper builds one: the glyphs in order, each advance 600 and left
    /// side bearing its xMin unless <paramref name="metrics"/> says, ascender 800 and descender -200, the family's name
    /// with the style Regular. Without <paramref name="measure"/>, composites keep bounds of zero (cycles can't be
    /// measured) and fontTools recalculates no bounds on saving.
    /// </summary>
    private static FontBuilder TrueType(string family, IReadOnlyList<(string Name, TrueTypeGlyph Glyph)> glyphs, IReadOnlyDictionary<int, string> cmap,
        IReadOnlyDictionary<string, (int Advance, int LeftSideBearing)>? metrics = null, PostFormat post = PostFormat.Names, bool measure = true)
    {
        var outlines = glyphs.ToDictionary(g => g.Name, g => g.Glyph);
        var set = new GlyphSet(outlines);
        var builder = new FontBuilder([.. glyphs.Select(g => g.Name)])
        {
            Timestamp = Timestamp,
            CharacterMap = cmap,
            Glyphs = outlines,
            Metrics = metrics ?? glyphs.ToDictionary(g => g.Name, g => (600, g.Glyph.IsComposite && !measure ? 0 : set.Bounds(g.Name).XMin)),
            Post = post,
            RecalculateBounds = measure,
            Ascender = 800,
            Descender = -200,
            TypoAscender = 800,
            TypoDescender = -200,
            WinAscent = 800,
            WinDescent = 200,
        };
        builder.AddName(family, 1);
        builder.AddName("Regular", 2);
        return builder;
    }

    /// <summary>
    /// composites.ttf: components scaled, scaled per axis, by a 2×2 matrix, with scaled offsets, placed by point
    /// matching, and nested (SyntheticTests, and the reference data fontTools reads).
    /// </summary>
    private static FontBuilder CompositesFont()
    {
        (string, TrueTypeGlyph)[] glyphs =
        [
            (".notdef", TrueTypeGlyph.Empty),
            ("square", Square(0, 0, 200)),
            ("blob", Blob()),
            ("scaled", TrueTypeGlyph.Composite(Component("square", 50, 60, (0.5, 0, 0, 0.5)))),
            ("scaledxy", TrueTypeGlyph.Composite(Component("blob", 10, 20, (1.5, 0, 0, 0.75)))),
            ("twobytwo", TrueTypeGlyph.Composite(Component("square", 100, 0, (0.8, 0.3, -0.2, 0.9)))),
            // ARGS_ARE_XY_VALUES plus SCALED_COMPONENT_OFFSET: the offset goes through the matrix too.
            ("scaledoffset", TrueTypeGlyph.Composite(Component("square", 100, 100, (0.5, 0, 0, 0.5), GlyphComponent.ScaledComponentOffset))),
            ("nested", TrueTypeGlyph.Composite(Component("scaled"), Component("twobytwo", 300, 50))),
            // The second square placed by point matching: its point 0 lands on the first one's point 2.
            ("matched", TrueTypeGlyph.Composite(Component("square", flags: GlyphComponent.ArgumentsAreXYValues), new GlyphComponent("square") { Points = (2, 0) })),
        ];
        return TrueType("Cis Composites", glyphs, Letters('A', glyphs.Skip(1).Select(g => g.Item1)));
    }

    /// <summary>The glyphs mapped from consecutive characters, from <paramref name="first"/> on.</summary>
    private static Dictionary<int, string> Letters(char first, IEnumerable<string> glyphs) =>
        glyphs.Select((name, i) => (first + i, name)).ToDictionary(p => p.Item1, p => p.name);

    /// <summary>
    /// composite-cycle.ttf, malformed: composites that reference themselves and each other, and a chain nested too deep
    /// (SyntheticTests). Built without measuring composites, which can't be measured, and without post.
    /// </summary>
    private static byte[] CompositeCycle()
    {
        var glyphs = new List<(string, TrueTypeGlyph)>
        {
            (".notdef", TrueTypeGlyph.Empty),
            ("square", Square(0, 0, 100)),
            ("self", TrueTypeGlyph.Composite(Component("self", 10))),
            ("ping", TrueTypeGlyph.Composite(Component("pong", 10))),
            ("pong", TrueTypeGlyph.Composite(Component("ping", 10))),
        };
        // A chain of composites, each wrapping the previous: level 1 wraps the square.
        var previous = "square";
        for (var level = 1; level <= 18; level++)
        {
            glyphs.Add(($"level{level}", TrueTypeGlyph.Composite(Component(previous, 1))));
            previous = $"level{level}";
        }
        return TrueType("Cis Composite Cycle", glyphs, new Dictionary<int, string> { [0x41] = "square" }, post: PostFormat.None, measure: false).Build();
    }

    /// <summary>
    /// names-legacy.ttf: names only in Macintosh Roman (with accented letters) and Unicode-platform records, none on
    /// Windows (FontLibraryTests, LoadingTests).
    /// </summary>
    private static byte[] NamesLegacy()
    {
        var builder = TrueType("Cis Legacy", [(".notdef", TrueTypeGlyph.Empty), ("square", Square(0, 0, 100))], new Dictionary<int, string> { [0x41] = "square" });
        builder.ClearNames();
        builder.AddRecord(1, 0, 0, 1, "Cis Légère");
        builder.AddRecord(1, 0, 0, 4, "Cis Légère Régulier");
        builder.AddRecord(1, 0, 0, 6, "CisLegere-Regular");
        builder.AddRecord(0, 3, 0, 2, "Régulier");
        return builder.Build();
    }

    // The static faces of "Cis Match": file, style name, weight class, width class, fsSelection's style bits, italic
    // angle.
    private static readonly (string File, string Style, int Weight, int Width, int Selection, double ItalicAngle)[] s_matchStatic =
    [
        ("match-regular.ttf", "Regular", 400, 5, 0, 0),
        ("match-light.ttf", "Light", 300, 5, 0, 0),
        ("match-bold.ttf", "Bold", 700, 5, 0, 0),
        ("match-black.ttf", "Black", 900, 5, 0, 0),
        ("match-italic.ttf", "Italic", 400, 5, 1, -12),
        ("match-bold-italic.ttf", "Bold Italic", 700, 5, 1, -12),
        ("match-condensed.ttf", "Condensed", 400, 3, 0, 0),
        ("match-expanded.ttf", "Expanded", 400, 7, 0, 0),
        ("match-medium-oblique.ttf", "Medium Oblique", 500, 5, 0x200, -12),
        ("match-light-oblique.ttf", "Light Oblique", 300, 5, 0x200, -6),
    ];

    /// <summary>
    /// A face of the match-*.ttf families for font matching (FontMatchingTests): a square for A, named and classed as
    /// the style asks, in OS/2 (version 4) and head's macStyle.
    /// </summary>
    private static FontBuilder MatchFace(string family, string style, int weight, int width, int selection, double italicAngle = 0)
    {
        var regular = weight == 400 && selection == 0 ? 0x40 : 0;
        var bold = weight == 700 ? 0x20 : 0;
        var builder = new FontBuilder([".notdef", "A"])
        {
            // head made again by setupHead: no timestamps.
            Timestamp = 0,
            MacStyle = (bold != 0 ? 1 : 0) | ((selection & 1) != 0 ? 2 : 0),
            CharacterMap = new Dictionary<int, string> { [0x41] = "A" },
            Glyphs = new Dictionary<string, TrueTypeGlyph> { [".notdef"] = Square(50, 0, 500), ["A"] = Square(100, 0, 600) },
            Metrics = new Dictionary<string, (int, int)> { [".notdef"] = (600, 50), ["A"] = (800, 100) },
            Ascender = 800,
            Descender = -200,
            TypoAscender = 800,
            TypoDescender = -200,
            WinAscent = 800,
            WinDescent = 200,
            Os2Version = 4,
            WeightClass = weight,
            WidthClass = width,
            Selection = selection | regular | bold,
            ItalicAngle = italicAngle,
        };
        builder.AddName(family, 1);
        builder.AddName(style, 2);
        builder.AddName(family, 16);
        builder.AddName(style, 17);
        builder.AddName(family.Replace(" ", "", StringComparison.Ordinal) + "-" + style.Replace(" ", "", StringComparison.Ordinal), 6);
        return builder;
    }

    /// <summary>
    /// fvar for a match face: the axes (tag, minimum, default, maximum), each named by its tag, and the named instances
    /// (style, coordinates), each with a PostScript name, all names on Windows alone.
    /// </summary>
    private static void AddAxes(FontBuilder builder, (string Tag, double Minimum, double Default, double Maximum)[] axes,
        (string Style, Dictionary<string, double> Coordinates)[]? instances = null)
    {
        var fvarAxes = axes.Select(a => new VariationAxis(a.Tag, a.Minimum, a.Default, a.Maximum, builder.AddName(a.Tag, mac: false))).ToList();
        var family = builder.DebugName(16)!.Replace(" ", "", StringComparison.Ordinal);
        var named = (instances ?? []).Select(i => new NamedInstance(builder.AddName(i.Style, mac: false), builder.AddName(family + "-" + i.Style, mac: false), i.Coordinates)).ToList();
        builder.SetTable("fvar", FontVariations.Fvar(fvarAxes, named));
    }

    /// <summary>match-variable.ttf: "Cis Match Variable", a roman with weight, width, optical size and slant axes and a named instance.</summary>
    private static byte[] MatchVariable()
    {
        var builder = MatchFace("Cis Match Variable", "Regular", 400, 5, 0);
        AddAxes(builder, [("wght", 200, 400, 800), ("wdth", 75, 100, 125), ("opsz", 8, 12, 48), ("slnt", -12, 0, 0)],
            [("Bold", new() { ["wght"] = 700, ["wdth"] = 100, ["opsz"] = 12, ["slnt"] = 0 })]);
        return builder.Build();
    }

    /// <summary>match-variable-italic.ttf: the italic of "Cis Match Variable", with a weight axis.</summary>
    private static byte[] MatchVariableItalic()
    {
        var builder = MatchFace("Cis Match Variable", "Italic", 400, 5, 1, italicAngle: -10);
        AddAxes(builder, [("wght", 200, 400, 800)]);
        return builder.Build();
    }

    /// <summary>
    /// symbols.ttf: plain (not color) glyphs for emoji (and a text-default heart and smile), to tell emoji presentation
    /// from text presentation in fallback (FontFallbackTests).
    /// </summary>
    private static byte[] Symbols()
    {
        var cmap = new Dictionary<int, string> { [0x2764] = "heart", [0x263A] = "smile", [0x1F600] = "grin", [0x41] = "A" };
        return TrueType("Cis Symbols", [(".notdef", Square(50, 0, 500)), .. cmap.Values.Select(n => (n, Square(100, 0, 600)))], cmap).Build();
    }

    /// <summary>
    /// collection.ttc: composites.ttf and cmap-format6.ttf in one collection, as fontTools saves a collection (each
    /// font's tables in the order it writes them; tables equal between the fonts once) (SyntheticTests).
    /// </summary>
    private static byte[] Collection() => SfntWriter.WriteCollection(
    [
        (CompositesFont().Tables().Select(t => (t.Key, t.Value)), SfntWriter.TrueType),
        (Sfnt.Read(CmapFonts().Single(f => f.Name == "cmap-format6.ttf").Build()).Tables.Select(t => (t.Tag, t.Data)), SfntWriter.TrueType),
    ]);

    /// <summary>too-many-axes.ttf: composites.ttf with 129 axes, one more than the reader accepts (SyntheticTests).</summary>
    private static byte[] TooManyAxes()
    {
        var builder = CompositesFont();
        builder.AddRecord(3, 1, 0x409, 256, "Axis");
        builder.SetTable("fvar", FontVariations.Fvar([.. Enumerable.Range(0, 129).Select(i => new VariationAxis($"X{i:000}", 0, 0, 1, 256))]));
        return builder.Build();
    }

    /// <summary>A weight axis from 100 to 900, default 400, named Weight on Windows alone, as the script's <c>weight_axis</c>.</summary>
    private static void WeightAxis(FontBuilder builder)
    {
        builder.SetTable("fvar", FontVariations.Fvar([new VariationAxis("wght", 100, 400, 900, 256)]));
        builder.AddRecord(3, 1, 0x409, 256, "Weight");
    }

    /// <summary>
    /// gvar-long.ttf: a square whose far corner and advance move by 40000 units at the heaviest weight, which only
    /// 32-bit deltas hold (SyntheticTests).
    /// </summary>
    private static byte[] GvarLong()
    {
        var builder = TrueType("Cis Gvar Long", [(".notdef", TrueTypeGlyph.Empty), ("square", Square(0, 0, 100))], new Dictionary<int, string> { [0x41] = "square" });
        WeightAxis(builder);
        (int, int)?[] deltas = [(0, 0), (0, 0), (40000, 40000), (0, 0), (0, 0), (40000, 0), (0, 0), (0, 0)];
        builder.SetTable("gvar", FontVariations.Gvar(["wght"], builder.GlyphOrder, new Dictionary<string, IReadOnlyList<TupleVariation>>
        {
            [".notdef"] = [],
            ["square"] = [new(new Dictionary<string, (double, double, double)> { ["wght"] = (0, 1, 1) }, deltas)],
        }));
        return builder.Build();
    }

    /// <summary>
    /// gvar-work.ttf: a composite of 1024 copies of a small glyph that has 2000 tuples on one axis, each peaking at its
    /// own weight so none are shared, with deltas of zero to keep the file small. The small glyph alone is well within the
    /// reader's budget; the composite would apply its tuples 1024 times over (SyntheticTests).
    /// </summary>
    private static byte[] GvarWork()
    {
        var pen = new GlyphPen().MoveTo(0, 0);
        for (var i = 1; i < 12; i++) pen.LineTo(i * 10, i % 2 * 10);
        var small = pen.ClosePath().Glyph();
        var copies = TrueTypeGlyph.Composite([.. Enumerable.Range(0, 1024).Select(_ => Component("small"))]);
        var builder = TrueType("Cis Gvar Work", [(".notdef", TrueTypeGlyph.Empty), ("small", small), ("copies", copies)],
            new Dictionary<int, string> { [0x41] = "small", [0x42] = "copies" });
        WeightAxis(builder);
        var points = small.PointCount + 4;
        var tuples = Enumerable.Range(0, 2000)
            .Select(i => new TupleVariation(new Dictionary<string, (double, double, double)> { ["wght"] = (0, (i + 1) / 2001.0, 1) }, [.. Enumerable.Repeat<(int, int)?>((0, 0), points)]))
            .ToList();
        builder.SetTable("gvar", FontVariations.Gvar(["wght"], builder.GlyphOrder, new Dictionary<string, IReadOnlyList<TupleVariation>>
        {
            [".notdef"] = [],
            ["small"] = tuples,
            ["copies"] = [],
        }));
        return builder.Build();
    }
}
