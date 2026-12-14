using System.Buffers.Binary;
using Cis.Generators.OpenType;
using Cis.Generators.OpenType.Layout;

namespace Cis.Generators;

internal static partial class SyntheticFonts
{
    /// <summary>The color fonts, by file name.</summary>
    private static IEnumerable<(string Name, Func<byte[]> Build)> ColrFonts() =>
    [
        ("colr.ttf", Colr),
        ("colr-variable.ttf", () => ColrVariable(mapped: true)),
        ("colr-variable-nomap.ttf", () => ColrVariable(mapped: false)),
        ("colr-malformed.ttf", ColrMalformed),
    ];

    /// <summary>Palette 0, then palette 1 with the same entries in other colors. Entry 3 is translucent.</summary>
    private static readonly (double, double, double, double)[][] s_colrPalettes =
    [
        [(0.9, 0.1, 0.1, 1.0), (0.1, 0.7, 0.2, 1.0), (0.1, 0.3, 0.9, 1.0), (1.0, 0.8, 0.0, 0.5)],
        [(0.2, 0.2, 0.2, 1.0), (0.5, 0.5, 0.5, 1.0), (0.8, 0.8, 0.8, 1.0), (0.0, 0.0, 0.0, 0.25)],
    ];

    private const int Foreground = 0xFFFF;

    /// <summary>Stops out of order, outside 0..1, one with the foreground, and two at one offset.</summary>
    private static readonly (double Offset, int PaletteIndex, double Alpha)[] s_stops =
        [(0.8, 2, 1.0), (0.0, 0, 1.0), (0.4, Foreground, 0.75), (0.4, 1, 1.0), (1.2, 3, 1.0)];

    private static TrueTypeGlyph Triangle() => new GlyphPen().MoveTo(100, 0).LineTo(500, 0).LineTo(300, 600).ClosePath().Glyph();

    /// <summary>
    /// A font of three outlines (square, blob, triangle) and the given color glyphs, each drawn from them, with the two
    /// palettes; with <paramref name="variable"/>, a weight axis and the paints' deltas.
    /// </summary>
    private static byte[] ColrFont(string family, IReadOnlyList<(string Glyph, IColorGlyph Color)> colorGlyphs,
        IReadOnlyDictionary<string, ClipBox>? clipBoxes = null, (VariationStore Store, DeltaSetIndexMap? Map)? variable = null)
    {
        (string, TrueTypeGlyph)[] glyphs =
        [
            (".notdef", TrueTypeGlyph.Empty),
            ("square", Square(100, 0, 500)),
            ("blob", Blob()),
            ("triangle", Triangle()),
            .. colorGlyphs.Select(g => (g.Glyph, TrueTypeGlyph.Empty)),
        ];
        var builder = TrueType(family, glyphs, Letters('A', glyphs.Skip(1).Select(g => g.Item1)));
        builder.SetTable("CPAL", Cpal.Compile(s_colrPalettes.Select(p => (IReadOnlyList<(double, double, double, double)>)p).ToList()));
        if (variable is not { } deltas)
        {
            builder.SetTable("COLR", ColrBuilder.Build(builder.GlyphOrder, colorGlyphs, clipBoxes));
        }
        else
        {
            WeightAxis(builder);
            builder.SetTable("COLR", ColrBuilder.Build(builder.GlyphOrder, colorGlyphs, clipBoxes, version: 1, varStore: deltas.Store, varIndexMap: deltas.Map));
        }
        return builder.Build();
    }

    private static PaintGlyph Glyph(string glyph, Paint paint) => new(glyph, paint);

    private static PaintColrLayers Layers(params Paint[] paints) => new(paints);

    private static PaintSolid Solid(int index, double alpha = 1.0) => new(index, alpha);

    private static ColorLine Line(int extend, params (double Offset, int PaletteIndex, double Alpha)[] stops) =>
        new(extend, [.. stops.Select(s => new ColorStop(s.Offset, s.PaletteIndex, s.Alpha))]);

    /// <summary>
    /// colr.ttf: COLR version 0 layers next to every static version 1 paint: layer lists (shared between glyphs), solid
    /// fills, linear, radial and sweep gradients in each extend mode, every transform, all 28 composite modes, color
    /// glyphs drawn from others, foreground colors, clip boxes; and gradients with hard stops and Porter-Duff
    /// operators, whose pictures depend on geometry alone (ColorGlyphTests, and Cis.Generators colr-reference).
    /// </summary>
    private static byte[] Colr()
    {
        PaintGlyph Linear(int extend) => Glyph("square", new PaintLinearGradient(Line(extend, s_stops), 100, 100, 500, 300, 200, 500));
        PaintGlyph Radial(int extend) => Glyph("blob", new PaintRadialGradient(Line(extend, s_stops), 250, 200, 20, 350, 250, 200));
        PaintGlyph Sweep(int extend) => Glyph("square", new PaintSweepGradient(Line(extend, s_stops), 350, 250, 30, 270));
        var inner = Glyph("triangle", Solid(1));
        (string, IColorGlyph)[] transforms =
        [
            ("transform", new PaintTransform(inner, new Affine(0.5, 0.25, -0.125, 1.5, 30, -40))),
            ("translate", new PaintTranslate(inner, 120, -80)),
            ("scale", new PaintScale(inner, 0.5, -1.25)),
            ("scale_center", new PaintScale(inner, 1.5, 0.75, (300, 200))),
            ("scale_uniform", new PaintScaleUniform(inner, 0.625)),
            ("scale_uniform_center", new PaintScaleUniform(inner, 1.75, (300, 200))),
            ("rotate", new PaintRotate(inner, 30)),
            ("rotate_center", new PaintRotate(inner, -135, (300, 200))),
            ("skew", new PaintSkew(inner, 20, -10)),
            ("skew_center", new PaintSkew(inner, -30, 15, (300, 200))),
        ];
        Paint[] shared = [Glyph("square", Solid(0)), Glyph("blob", Solid(3, 0.5))];
        var composites = Enumerable.Range(0, 28)
            .Select(mode => (Paint)new PaintComposite(Glyph("blob", Solid(mode % 4, 0.75)), mode, Glyph("square", Solid((mode + 1) % 4))))
            .ToArray();
        var colorGlyphs = new List<(string, IColorGlyph)>
        {
            // Version 0: layers of outlines, one in the foreground color.
            ("v0", new ColorLayers([("square", 0), ("blob", 3), ("triangle", Foreground)])),
            ("v0_single", new ColorLayers([("triangle", 2)])),
            ("v0_last", new ColorLayers([("blob", 1), ("square", 2)])),
            ("solid", Glyph("square", Solid(2, 0.5))),
            ("foreground", Glyph("blob", Solid(Foreground, 0.6))),
            ("linear_pad", Linear(0)), ("linear_repeat", Linear(1)), ("linear_reflect", Linear(2)),
            ("radial_pad", Radial(0)), ("radial_repeat", Radial(1)), ("radial_reflect", Radial(2)),
            ("sweep_pad", Sweep(0)), ("sweep_repeat", Sweep(1)), ("sweep_reflect", Sweep(2)),
            // Two glyphs whose layer lists share their first two layers.
            ("layers", Layers([.. shared, Glyph("triangle", Solid(2))])),
            ("layers_shared", Layers([.. shared, Glyph("triangle", Solid(1))])),
            ("composites", Layers(composites)),
            // A color glyph drawn from another, moved; and one drawing a glyph clipped by another glyph's outline.
            ("colr_glyph", new PaintTranslate(new PaintColrGlyph("solid"), 50, 25)),
            ("nested_clip", Glyph("triangle", Glyph("blob", Solid(0)))),
        };
        colorGlyphs.AddRange(transforms);

        // Gradients with hard stops between opaque colors (two stops at each offset): what they draw depends on geometry
        // alone, not on the space colors interpolate in, so a renderer that interpolates differently still draws the
        // same picture (Cis.Generators colr-reference draws them with a browser).
        ColorLine Hard(int extend) => Line(extend, (0, 0, 1.0), (0.25, 0, 1.0), (0.25, 1, 1.0), (0.6, 1, 1.0), (0.6, 2, 1.0), (1, 2, 1.0));
        foreach (var (extend, extendName) in new[] { (0, "pad"), (1, "repeat"), (2, "reflect") })
        {
            colorGlyphs.Add(($"hard_linear_{extendName}", Glyph("square", new PaintLinearGradient(Hard(extend), 250, 150, 400, 250, 200, 400))));
            // Concentric, a focal point inside the outer circle, and circles apart (a cone, transparent outside it).
            foreach (var (kind, x0, y0, r0, x1, y1, r1) in new[]
            {
                ("concentric", 350, 250, 40, 350, 250, 160),
                ("focal", 280, 200, 0, 350, 250, 180),
                ("cone", 200, 150, 30, 450, 300, 90),
            })
            {
                colorGlyphs.Add(($"hard_radial_{kind}_{extendName}", Glyph("square", new PaintRadialGradient(Hard(extend), x0, y0, r0, x1, y1, r1))));
            }
            colorGlyphs.Add(($"hard_sweep_{extendName}", Glyph("square", new PaintSweepGradient(Hard(extend), 330, 230, 30, 200))));
        }
        // Porter-Duff operators on opaque shapes: what is left of each depends on geometry alone.
        colorGlyphs.Add(("porter_duff", Layers([.. new[] { (5, 0), (8, 250), (11, 500), (10, 750) }.Select(m => (Paint)new PaintComposite(
            new PaintTranslate(Glyph("triangle", Solid(1)), m.Item2, 0), m.Item1, new PaintTranslate(Glyph("blob", Solid(2)), m.Item2, 0)))])));

        var clipBoxes = new Dictionary<string, ClipBox>
        {
            ["solid"] = new(100, 0, 600, 500),
            ["radial_reflect"] = new(0, -100, 700, 600),
            ["colr_glyph"] = new(0, 0, 650, 550),
        };
        return ColrFont("Cis COLR", colorGlyphs, clipBoxes);
    }

    /// <summary>Hands out delta-set indices for variable paints, each set holding deltas for the heavy and light regions.</summary>
    private sealed class DeltaSets
    {
        private readonly List<(int Heavy, int Light)> _sets = [];

        /// <summary>One delta set per field, each (heavy, light); the first set's index.</summary>
        public long Base(params (int Heavy, int Light)[] deltas)
        {
            var first = _sets.Count;
            _sets.AddRange(deltas);
            return first;
        }

        /// <summary>The store, and a map when <paramref name="mapped"/>: then the store holds the sets in reverse and the map undoes it.</summary>
        public (VariationStore, DeltaSetIndexMap?) Build(bool mapped)
        {
            var count = _sets.Count;
            var items = (mapped ? Enumerable.Reverse(_sets) : _sets).Select(d => (IReadOnlyList<int>)[d.Heavy, d.Light]).ToList();
            var store = new VariationStore(
                ["wght"],
                [new Dictionary<string, RegionAxis> { ["wght"] = new(0, 1, 1) }, new Dictionary<string, RegionAxis> { ["wght"] = new(-1, -1, 0) }],
                [new VariationData([0, 1], items)]);
            return (store, mapped ? DeltaSetIndexMap.Build([.. Enumerable.Range(0, count).Select(i => (long)(count - 1 - i))]) : null);
        }
    }

    /// <summary>
    /// colr-variable.ttf and colr-variable-nomap.ttf: every variable version 1 paint and a variable clip box; mapped,
    /// through a DeltaSetIndexMap that stores the deltas out of order, else the same deltas in order with no map, the
    /// paints' indices naming the deltas directly (ColorGlyphTests). F2Dot14 fields (alpha, offsets, scales, angles)
    /// take deltas in 1/16384, coordinates in font units, the affine matrix in 16.16 fixed point.
    /// </summary>
    /// <remarks>The delta sets are handed out in the order the script's dictionaries were evaluated.</remarks>
    private static byte[] ColrVariable(bool mapped)
    {
        var d = new DeltaSets();
        PaintSolid VarSolid(int index, double alpha) => new(index, alpha, d.Base((-4096, 2048)));
        ColorLine VarLine(int extend) => new(extend, [.. s_stops.Select(s => new ColorStop(s.Offset, s.PaletteIndex, s.Alpha, d.Base((1638, -819), (-2048, 0))))]);
        PaintGlyph Inner() => Glyph("triangle", VarSolid(1, 0.75));

        var colorGlyphs = new List<(string, IColorGlyph)>
        {
            ("var_solid", Glyph("square", VarSolid(2, 0.5))),
            ("var_linear", Glyph("square", new PaintLinearGradient(VarLine(1), 100, 100, 500, 300, 200, 500,
                d.Base((40, -20), (0, 10), (-30, 0), (25, 25), (0, -15), (60, 5))))),
            ("var_radial", Glyph("blob", new PaintRadialGradient(VarLine(2), 250, 200, 20, 350, 250, 200,
                d.Base((10, -5), (20, 0), (15, -10), (-40, 30), (0, 8), (100, -50))))),
            ("var_sweep", Glyph("square", new PaintSweepGradient(VarLine(0), 350, 250, 30, 270,
                d.Base((12, -6), (-8, 4), (1820, -910), (-3641, 0))))),
            ("var_transform", new PaintTransform(Inner(), new Affine(0.5, 0.25, -0.125, 1.5, 30, -40,
                d.Base((6554, -3277), (0, 1311), (-655, 0), (13107, 6554), (65536 * 20, -65536 * 10), (0, 65536 * 5))))),
            ("var_translate", new PaintTranslate(Inner(), 120, -80, d.Base((40, -40), (-25, 30)))),
            ("var_scale", new PaintScale(Inner(), 0.5, -1.25, VarIndexBase: d.Base((4096, -2048), (1024, 512)))),
            ("var_scale_center", new PaintScale(Inner(), 1.5, 0.75, (300, 200), d.Base((-4096, 0), (2048, -1024), (50, -50), (0, 30)))),
            ("var_scale_uniform", new PaintScaleUniform(Inner(), 0.625, VarIndexBase: d.Base((3072, -1536)))),
            ("var_scale_uniform_center", new PaintScaleUniform(Inner(), 1.75, (300, 200), d.Base((-2048, 1024), (20, 0), (0, -20)))),
            ("var_rotate", new PaintRotate(Inner(), 30, VarIndexBase: d.Base((2731, -1365)))),
            ("var_rotate_center", new PaintRotate(Inner(), -135, (300, 200), d.Base((-1365, 910), (35, 0), (0, -35)))),
            ("var_skew", new PaintSkew(Inner(), 20, -10, VarIndexBase: d.Base((910, -455), (-455, 910)))),
            ("var_skew_center", new PaintSkew(Inner(), -30, 15, (300, 200), d.Base((455, 0), (0, -910), (-10, 10), (25, -5)))),
            // A delta-free paint in a variable font, with no variation index.
            ("plain", Glyph("square", Solid(0))),
        };
        var clipBoxes = new Dictionary<string, ClipBox>
        {
            ["var_solid"] = new(100, 0, 600, 500, d.Base((-20, 10), (0, -30), (50, 0), (40, 20))),
            ["plain"] = new(100, 0, 600, 500),
        };
        return ColrFont("Cis COLR Variable" + (mapped ? "" : " No Map"), colorGlyphs, clipBoxes, d.Build(mapped));
    }

    /// <summary>
    /// colr-malformed.ttf: color glyphs that are malformed one way each (cycles, nesting too deep, paint graphs that fan
    /// out past the visit budget, palette indices, offsets and glyph IDs out of range, an unusable clip box) next to
    /// ones at the limits that draw, and paints with formats, composite modes and extend modes that do not exist yet
    /// (ColorGlyphTests). Built whole, then its COLR patched in the file as the script patched the saved font, so the
    /// table's checksum and head's checkSumAdjustment are those of the table before the patches.
    /// </summary>
    private static byte[] ColrMalformed()
    {
        static PaintTranslate Translate(Paint paint, int dx = 10) => new(paint, dx, 0);
        static Paint Chain(int count)
        {
            Paint paint = Glyph("square", Solid(1, 0.9));
            for (var i = 0; i < count; i++) paint = Translate(paint, i + 1);
            return paint;
        }
        // Composites whose source and backdrop are one shared paint: tables grow linearly, visits exponentially.
        static Paint Fan(int levels)
        {
            Paint paint = Glyph("blob", Solid(2, 0.95));
            for (var i = 0; i < levels; i++) paint = new PaintComposite(paint, 3, paint);
            return paint;
        }

        var colorGlyphs = new List<(string Glyph, IColorGlyph Color)>
        {
            ("ok", Glyph("square", Solid(0))),
            ("cycle_a", Translate(new PaintColrGlyph("cycle_b"))),
            ("cycle_b", Translate(new PaintColrGlyph("cycle_a"), 20)),
            ("self_cycle", Translate(new PaintColrGlyph("self_cycle"), 30)),
            ("calls_cycle", Translate(new PaintColrGlyph("cycle_a"), 40)),
            // A translate chain, then the glyph and its fill: 64 tables deep, and one more.
            ("deep_ok", Chain(62)),
            ("deep", Chain(63)),
            // 2^11 * 3 - 1 = 6143 visits, and 2^13 * 3 - 1 = 24575.
            ("fan_ok", Fan(11)),
            ("fan", Fan(13)),
            ("colr_glyph_not_color", new PaintColrGlyph("square")),
            ("bad_palette", Glyph("square", Solid(2, 0.2))),
            ("clip_bad", Glyph("square", Solid(0, 0.35))),
            ("null_child", Glyph("blob", Solid(3, 0.45))),
            ("child_outside", Glyph("blob", Solid(3, 0.5))),
            ("bad_gid", Glyph("triangle", Solid(3, 0.55))),
            ("layers_out_of_range", Layers(Glyph("square", Solid(0, 0.65)), Glyph("blob", Solid(0, 0.7)))),
            ("unknown_format", Glyph("blob", Solid(1, 0.1))),
            ("unknown_mode", new PaintComposite(Glyph("blob", Solid(1, 0.8)), 27, Glyph("square", Solid(0, 0.85)))),
            ("unknown_extend", Glyph("square", new PaintLinearGradient(Line(2, (0, 0, 0.3), (1, 1, 1.0)), 100, 100, 500, 100, 100, 500))),
            // Version 0 layers with a palette index past the palette.
            ("v0_bad_palette", new ColorLayers([("square", 0), ("blob", 9)])),
        };
        var font = ColrFont("Cis COLR Malformed", colorGlyphs, new Dictionary<string, ClipBox> { ["clip_bad"] = new(111, 222, 333, 444) });

        var order = new List<string> { ".notdef", "square", "blob", "triangle" };
        order.AddRange(colorGlyphs.Select(g => g.Glyph));
        var patch = new ColrPatcher(font, order);
        patch.Put(patch.Child(patch.Root("bad_palette")) + 1, 2, 4); // the palette has 4 entries
        patch.Put(patch.Clip("clip_bad"), 1, 3); // a clip box format that does not exist
        patch.Put(patch.Root("null_child") + 1, 3, 0);
        patch.Put(patch.Root("child_outside") + 1, 3, 0xFFFFFF);
        patch.Put(patch.Root("bad_gid") + 4, 2, 0xFFFF);
        patch.Put(patch.Root("layers_out_of_range") + 2, 4, 0xFFFFFFF0);
        patch.Put(patch.Child(patch.Root("unknown_format")), 1, 33);
        patch.Put(patch.Root("unknown_mode") + 4, 1, 0x80);
        patch.Put(patch.Child(patch.Child(patch.Root("unknown_extend"), 1), 1), 1, 7);
        return font;
    }

    /// <summary>Finds paint tables in a font's compiled COLR table by following its offsets, and patches their bytes in place.</summary>
    private sealed class ColrPatcher(byte[] font, List<string> order)
    {
        private readonly long _colr = TableOffset(font, "COLR");

        /// <summary>Where a table starts in the file, from its record in the table directory.</summary>
        private static long TableOffset(byte[] file, string tag)
        {
            var count = (file[4] << 8) | file[5];
            for (var i = 0; i < count; i++)
            {
                var record = 12 + (16 * i);
                if (System.Text.Encoding.Latin1.GetString(file, record, 4) == tag) return BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(record + 8));
            }
            throw new GeneratorException($"no {tag} table");
        }

        private long U(long at, int size)
        {
            var value = 0L;
            for (var i = 0; i < size; i++) value = (value << 8) | font[_colr + at + i];
            return value;
        }

        public void Put(long at, int size, long value)
        {
            for (var i = size - 1; i >= 0; i--, value >>= 8) font[_colr + at + i] = (byte)value;
        }

        /// <summary>The offset of a base glyph's root paint, from the start of the table.</summary>
        public long Root(string name)
        {
            var glyphList = U(14, 4);
            var gid = Gid(name);
            for (var i = 0; i < U(glyphList, 4); i++)
            {
                var record = glyphList + 4 + (6 * i);
                if (U(record, 2) == gid) return glyphList + U(record + 2, 4);
            }
            throw new GeneratorException($"no paint for {name}");
        }

        /// <summary>The paint a 24-bit offset at <paramref name="field"/> of a paint table points to.</summary>
        public long Child(long paint, int field = 1) => paint + U(paint + field, 3);

        /// <summary>The offset of the clip box covering a glyph.</summary>
        public long Clip(string name)
        {
            var clips = U(22, 4);
            var gid = Gid(name);
            for (var i = 0; i < U(clips + 1, 4); i++)
            {
                var record = clips + 5 + (7 * i);
                if (U(record, 2) <= gid && gid <= U(record + 2, 2)) return clips + U(record + 4, 3);
            }
            throw new GeneratorException($"no clip box for {name}");
        }

        private int Gid(string name) => order.IndexOf(name) is >= 0 and var gid ? gid : throw new GeneratorException($"no glyph {name}");
    }
}
