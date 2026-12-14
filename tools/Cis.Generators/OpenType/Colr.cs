using Cis.Generators.OpenType.Layout;

namespace Cis.Generators.OpenType;

/// <summary>A color glyph of COLR: version 0 layers, or a version 1 <see cref="Paint"/>.</summary>
internal interface IColorGlyph;

/// <summary>A version 0 color glyph: outlines drawn one over another, each in a palette entry (0xFFFF the foreground).</summary>
internal sealed record ColorLayers(IReadOnlyList<(string Glyph, int PaletteIndex)> Layers) : IColorGlyph;

/// <summary>
/// A paint of COLR version 1, as fontTools 4.63's <c>colorLib.builder</c> takes it. A paint with a
/// <c>VarIndexBase</c> is written in its variable format, one without in its static format, as the paint dictionaries
/// fontTools takes name either format. Coordinates fontTools stores as integers are rounded as it rounds them
/// (<c>otRound</c>) when the paint is built; scales, alphas, offsets and angles are kept as given.
/// </summary>
/// <remarks>
/// Paints are compared by value, as fontTools' layer reuse compares them, so they are records; a paint is written by
/// <see cref="Write"/> into a table of its own, in the fields and chunks of <c>otData.py</c>'s <c>PaintFormat</c>
/// tables, so that <see cref="TableWriter"/> shares equal paints as fontTools does.
/// </remarks>
internal abstract record Paint : IColorGlyph
{
    /// <summary>The paint as fontTools' table builder makes it: its fields rounded, its children built.</summary>
    internal abstract Paint Build(ColrBuilder builder);

    internal abstract void Write(TableWriter writer, ColrBuilder builder);

    /// <summary>The variable format when <paramref name="varIndexBase"/> is given, else the static one.</summary>
    protected static int Format(int staticFormat, long? varIndexBase) => varIndexBase is null ? staticFormat : staticFormat + 1;

    protected static void WriteVarIndexBase(TableWriter writer, long? varIndexBase)
    {
        if (varIndexBase is { } index) writer.U32(index);
    }

    protected static void WriteChild(TableWriter writer, string name, Paint paint, ColrBuilder builder) =>
        paint.Write(writer.Offset(name, 3), builder);

    /// <summary>fontTools' <c>otRound</c>, which its table builder applies to integer fields.</summary>
    internal static double Round(double value) => Math.Floor(value + 0.5);
}

/// <summary>Layers drawn one over another (PaintColrLayers), as given; built into a slice of the layer list.</summary>
internal sealed record PaintColrLayers(IReadOnlyList<Paint> Layers) : Paint
{
    internal override Paint Build(ColrBuilder builder) => builder.BuildLayers(Layers);

    internal override void Write(TableWriter writer, ColrBuilder builder) =>
        throw new GeneratorException("layers are written as the slice of the layer list they are built into");
}

/// <summary>A slice of the layer list (format 1), as <see cref="PaintColrLayers"/> is built.</summary>
internal sealed record PaintLayerSlice(int NumLayers, long FirstLayerIndex) : Paint
{
    internal override Paint Build(ColrBuilder builder) => this;

    internal override void Write(TableWriter writer, ColrBuilder builder)
    {
        writer.U8(1);
        writer.U8(NumLayers);
        writer.U32(FirstLayerIndex);
    }
}

/// <summary>A palette entry at an alpha (formats 2 and 3).</summary>
internal sealed record PaintSolid(int PaletteIndex, double Alpha = 1, long? VarIndexBase = null) : Paint
{
    internal override Paint Build(ColrBuilder builder) => this;

    internal override void Write(TableWriter writer, ColrBuilder builder)
    {
        writer.U8(Format(2, VarIndexBase));
        writer.U16(PaletteIndex);
        writer.F2Dot14(Alpha);
        WriteVarIndexBase(writer, VarIndexBase);
    }
}

/// <summary>A linear gradient (formats 4 and 5).</summary>
internal sealed record PaintLinearGradient(ColorLine ColorLine, double X0, double Y0, double X1, double Y1, double X2, double Y2, long? VarIndexBase = null) : Paint
{
    internal override Paint Build(ColrBuilder builder) =>
        this with { X0 = Round(X0), Y0 = Round(Y0), X1 = Round(X1), Y1 = Round(Y1), X2 = Round(X2), Y2 = Round(Y2) };

    internal override void Write(TableWriter writer, ColrBuilder builder)
    {
        writer.U8(Format(4, VarIndexBase));
        ColorLine.Write(writer.Offset("ColorLine", 3), VarIndexBase is not null);
        foreach (var value in (ReadOnlySpan<double>)[X0, Y0, X1, Y1, X2, Y2]) writer.I16((int)value);
        WriteVarIndexBase(writer, VarIndexBase);
    }
}

/// <summary>
/// A radial gradient (formats 6 and 7). Built as fontTools builds it: the start circle rounded so that it stays inside
/// or outside the end circle (<c>round_start_circle_stable_containment</c>).
/// </summary>
internal sealed record PaintRadialGradient(ColorLine ColorLine, double X0, double Y0, double R0, double X1, double Y1, double R1, long? VarIndexBase = null) : Paint
{
    internal override Paint Build(ColrBuilder builder)
    {
        var (x0, y0, r0) = RoundStartCircle(X0, Y0, R0, X1, Y1, R1);
        return this with { X0 = x0, Y0 = y0, R0 = r0, X1 = Round(X1), Y1 = Round(Y1), R1 = Round(R1) };
    }

    internal override void Write(TableWriter writer, ColrBuilder builder)
    {
        writer.U8(Format(6, VarIndexBase));
        ColorLine.Write(writer.Offset("ColorLine", 3), VarIndexBase is not null);
        writer.I16((int)X0);
        writer.I16((int)Y0);
        writer.U16((int)R0);
        writer.I16((int)X1);
        writer.I16((int)Y1);
        writer.U16((int)R1);
        WriteVarIndexBase(writer, VarIndexBase);
    }

    /// <summary>colorLib.geometry's <c>round_start_circle_stable_containment</c>.</summary>
    private static (double X, double Y, double R) RoundStartCircle(double x0, double y0, double r0, double x1, double y1, double r1)
    {
        var insideBefore = Inside(x0, y0, r0, x1, y1, r1);
        var (sx, sy, sr) = (Round(x0), Round(y0), Round(r0));
        var (ex, ey, er) = (Round(x1), Round(y1), Round(r1));
        if (insideBefore == Inside(sx, sy, sr, ex, ey, er)) return (sx, sy, sr);

        // Inside after rounding only: push the start away from the end; else towards it.
        var (directionX, directionY, radiusDelta) = insideBefore ? (ex - sx, ey - sy, -1.0) : (sx - ex, sy - ey, 1.0);
        var (dx, dy) = RoundingOffset(directionX, directionY);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (sx == ex && sy == ey)
            {
                sr += radiusDelta;
                if (sr < 0) throw new GeneratorException("a radial gradient's start circle shrank below zero");
            }
            else
            {
                sx += dx;
                sy += dy;
            }
            if (insideBefore == Inside(sx, sy, sr, ex, ey, er)) return (sx, sy, sr);
        }
        throw new GeneratorException($"rounding the start circle ({x0}, {y0}, {r0}) of a radial gradient changed its containment");
    }

    private static bool Inside(double x, double y, double r, double outerX, double outerY, double outerR)
    {
        var distance = r + Hypot(outerX - x, outerY - y);
        return IsClose(outerR, distance, 1e-4) || outerR > distance;
    }

    /// <summary>Python's <c>math.isclose</c> with a relative tolerance and no absolute one.</summary>
    private static bool IsClose(double a, double b, double relative) =>
        a == b || Math.Abs(a - b) <= Math.Max(relative * Math.Abs(b), relative * Math.Abs(a));

    private static double Hypot(double x, double y) => Math.Sqrt((x * x) + (y * y));

    private static (double X, double Y) RoundingOffset(double x, double y)
    {
        var length = Hypot(x, y);
        if (length == 0) return (0, 0);
        var threshold = Math.Cos(3.0 / 8 * Math.PI);
        static double Nudge(double component, double threshold) =>
            component >= -threshold && component < threshold ? 0 : Math.CopySign(1.0, component);
        return (Nudge(x / length, threshold), Nudge(y / length, threshold));
    }
}

/// <summary>A sweep gradient (formats 8 and 9), its angles in degrees.</summary>
internal sealed record PaintSweepGradient(ColorLine ColorLine, double CenterX, double CenterY, double StartAngle, double EndAngle, long? VarIndexBase = null) : Paint
{
    internal override Paint Build(ColrBuilder builder) => this with { CenterX = Round(CenterX), CenterY = Round(CenterY) };

    internal override void Write(TableWriter writer, ColrBuilder builder)
    {
        writer.U8(Format(8, VarIndexBase));
        ColorLine.Write(writer.Offset("ColorLine", 3), VarIndexBase is not null);
        writer.I16((int)CenterX);
        writer.I16((int)CenterY);
        writer.Angle(StartAngle, 1);
        writer.Angle(EndAngle, 1);
        WriteVarIndexBase(writer, VarIndexBase);
    }
}

/// <summary>A glyph's outline filled with a paint (format 10).</summary>
internal sealed record PaintGlyph(string Glyph, Paint Paint) : Paint
{
    internal override Paint Build(ColrBuilder builder) => this with { Paint = builder.BuildPaint(Paint) };

    internal override void Write(TableWriter writer, ColrBuilder builder)
    {
        writer.U8(10);
        WriteChild(writer, "Paint", Paint, builder);
        writer.U16(builder.Gid(Glyph));
    }
}

/// <summary>Another color glyph (format 11).</summary>
internal sealed record PaintColrGlyph(string Glyph) : Paint
{
    internal override Paint Build(ColrBuilder builder) => this;

    internal override void Write(TableWriter writer, ColrBuilder builder)
    {
        writer.U8(11);
        writer.U16(builder.Gid(Glyph));
    }
}

/// <summary>An affine matrix in COLR's order and names (Affine2x3, VarAffine2x3).</summary>
internal sealed record Affine(double Xx, double Yx, double Xy, double Yy, double Dx, double Dy, long? VarIndexBase = null);

/// <summary>A paint transformed by a matrix (formats 12 and 13, variable when the matrix is).</summary>
internal sealed record PaintTransform(Paint Paint, Affine Transform) : Paint
{
    internal override Paint Build(ColrBuilder builder) => this with { Paint = builder.BuildPaint(Paint) };

    internal override void Write(TableWriter writer, ColrBuilder builder)
    {
        writer.U8(Format(12, Transform.VarIndexBase));
        WriteChild(writer, "Paint", Paint, builder);
        var matrix = writer.Offset("Transform", 3);
        foreach (var value in (ReadOnlySpan<double>)[Transform.Xx, Transform.Yx, Transform.Xy, Transform.Yy, Transform.Dx, Transform.Dy])
            matrix.Fixed(value);
        WriteVarIndexBase(matrix, Transform.VarIndexBase);
    }
}

/// <summary>A paint moved (formats 14 and 15).</summary>
internal sealed record PaintTranslate(Paint Paint, double Dx, double Dy, long? VarIndexBase = null) : Paint
{
    internal override Paint Build(ColrBuilder builder) => this with { Paint = builder.BuildPaint(Paint), Dx = Round(Dx), Dy = Round(Dy) };

    internal override void Write(TableWriter writer, ColrBuilder builder)
    {
        writer.U8(Format(14, VarIndexBase));
        WriteChild(writer, "Paint", Paint, builder);
        writer.I16((int)Dx);
        writer.I16((int)Dy);
        WriteVarIndexBase(writer, VarIndexBase);
    }
}

/// <summary>A paint scaled per axis, about the origin or a center (formats 16 to 19).</summary>
internal sealed record PaintScale(Paint Paint, double ScaleX, double ScaleY, (double X, double Y)? Center = null, long? VarIndexBase = null) : Paint
{
    internal override Paint Build(ColrBuilder builder) => this with { Paint = builder.BuildPaint(Paint), Center = RoundCenter(Center) };

    internal override void Write(TableWriter writer, ColrBuilder builder)
    {
        writer.U8(Format(Center is null ? 16 : 18, VarIndexBase));
        WriteChild(writer, "Paint", Paint, builder);
        writer.F2Dot14(ScaleX);
        writer.F2Dot14(ScaleY);
        WriteCenter(writer, Center);
        WriteVarIndexBase(writer, VarIndexBase);
    }

    internal static (double X, double Y)? RoundCenter((double X, double Y)? center) =>
        center is { } c ? (Round(c.X), Round(c.Y)) : null;

    internal static void WriteCenter(TableWriter writer, (double X, double Y)? center)
    {
        if (center is not { } c) return;
        writer.I16((int)c.X);
        writer.I16((int)c.Y);
    }
}

/// <summary>A paint scaled uniformly, about the origin or a center (formats 20 to 23).</summary>
internal sealed record PaintScaleUniform(Paint Paint, double Scale, (double X, double Y)? Center = null, long? VarIndexBase = null) : Paint
{
    internal override Paint Build(ColrBuilder builder) => this with { Paint = builder.BuildPaint(Paint), Center = PaintScale.RoundCenter(Center) };

    internal override void Write(TableWriter writer, ColrBuilder builder)
    {
        writer.U8(Format(Center is null ? 20 : 22, VarIndexBase));
        WriteChild(writer, "Paint", Paint, builder);
        writer.F2Dot14(Scale);
        PaintScale.WriteCenter(writer, Center);
        WriteVarIndexBase(writer, VarIndexBase);
    }
}

/// <summary>A paint rotated by degrees, about the origin or a center (formats 24 to 27).</summary>
internal sealed record PaintRotate(Paint Paint, double Angle, (double X, double Y)? Center = null, long? VarIndexBase = null) : Paint
{
    internal override Paint Build(ColrBuilder builder) => this with { Paint = builder.BuildPaint(Paint), Center = PaintScale.RoundCenter(Center) };

    internal override void Write(TableWriter writer, ColrBuilder builder)
    {
        writer.U8(Format(Center is null ? 24 : 26, VarIndexBase));
        WriteChild(writer, "Paint", Paint, builder);
        writer.Angle(Angle, 0);
        PaintScale.WriteCenter(writer, Center);
        WriteVarIndexBase(writer, VarIndexBase);
    }
}

/// <summary>A paint skewed by degrees, about the origin or a center (formats 28 to 31).</summary>
internal sealed record PaintSkew(Paint Paint, double XSkewAngle, double YSkewAngle, (double X, double Y)? Center = null, long? VarIndexBase = null) : Paint
{
    internal override Paint Build(ColrBuilder builder) => this with { Paint = builder.BuildPaint(Paint), Center = PaintScale.RoundCenter(Center) };

    internal override void Write(TableWriter writer, ColrBuilder builder)
    {
        writer.U8(Format(Center is null ? 28 : 30, VarIndexBase));
        WriteChild(writer, "Paint", Paint, builder);
        writer.Angle(XSkewAngle, 0);
        writer.Angle(YSkewAngle, 0);
        PaintScale.WriteCenter(writer, Center);
        WriteVarIndexBase(writer, VarIndexBase);
    }
}

/// <summary>A source paint composited onto a backdrop in one of the composite modes (format 32).</summary>
internal sealed record PaintComposite(Paint SourcePaint, int CompositeMode, Paint BackdropPaint) : Paint
{
    internal override Paint Build(ColrBuilder builder) =>
        this with { SourcePaint = builder.BuildPaint(SourcePaint), BackdropPaint = builder.BuildPaint(BackdropPaint) };

    internal override void Write(TableWriter writer, ColrBuilder builder)
    {
        writer.U8(32);
        WriteChild(writer, "SourcePaint", SourcePaint, builder);
        writer.U8(CompositeMode);
        WriteChild(writer, "BackdropPaint", BackdropPaint, builder);
    }
}

/// <summary>A color stop: where on the line, the palette entry and its alpha, and in a variable line its deltas.</summary>
internal readonly record struct ColorStop(double StopOffset, int PaletteIndex, double Alpha = 1, long? VarIndexBase = null);

/// <summary>A gradient's color line (ColorLine, VarColorLine): its extend mode (pad 0, repeat 1, reflect 2) and stops.</summary>
internal sealed record ColorLine(int Extend, IReadOnlyList<ColorStop> Stops)
{
    public bool Equals(ColorLine? other) => other is not null && Extend == other.Extend && Stops.SequenceEqual(other.Stops);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Extend);
        foreach (var stop in Stops) hash.Add(stop);
        return hash.ToHashCode();
    }

    /// <summary>
    /// The line in the table of its gradient: a VarColorLine in a variable gradient, its stops without a
    /// <c>VarIndexBase</c> given none (0xFFFFFFFF, as fontTools defaults it); a ColorLine in a static one.
    /// </summary>
    internal void Write(TableWriter writer, bool variable)
    {
        writer.U8(Extend);
        writer.U16(Stops.Count);
        foreach (var stop in Stops)
        {
            writer.F2Dot14(stop.StopOffset);
            writer.U16(stop.PaletteIndex);
            writer.F2Dot14(stop.Alpha);
            if (variable) writer.U32(stop.VarIndexBase ?? 0xFFFFFFFF);
            else if (stop.VarIndexBase is not null) throw new GeneratorException("a color stop with deltas in a static gradient");
        }
    }
}

/// <summary>A clip box in font units, and its deltas' index when it varies (ClipBox formats 1 and 2).</summary>
internal readonly record struct ClipBox(int XMin, int YMin, int XMax, int YMax, long? VarIndexBase = null);

/// <summary>
/// Builds COLR as fontTools 4.63's <c>colorLib.builder.buildCOLR</c> does, given the font's glyph order (as
/// <c>FontBuilder.setupCOLR</c> gives it), and compiles it as its <c>otData.py</c> and <c>otTables.py</c> write it.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The version is 1 when any glyph is a paint or the font varies, else 0; then version 0 layer lists go in the
/// base glyph and layer records and the paints in the base glyph list, each by glyph id.</item>
/// <item>Paints are built glyph by glyph in glyph id order. Layers of more than one paint go into the layer list,
/// reusing what is already there (<c>LayerReuseCache</c>): the longest run of layers, up to 32, equal to a run already
/// in the list becomes a slice of it, as many times as one is found; a single layer is that paint.</item>
/// <item>Clip boxes are grouped by box and written as runs of consecutive glyph ids, by first glyph.</item>
/// </list>
/// </remarks>
internal sealed class ColrBuilder
{
    private const int MaxReuseLength = 32;
    private const int MaxLayers = 255;

    private readonly GlyphMap _glyphs;
    private readonly List<Paint> _layers = [];
    private readonly Dictionary<Paint[], long> _reusePool = new(PaintSequenceComparer.Instance);

    private ColrBuilder(IReadOnlyList<string> glyphOrder) => _glyphs = new GlyphMap(glyphOrder);

    internal int Gid(string glyph) => _glyphs[glyph];

    /// <summary>COLR for <paramref name="colorGlyphs"/>.</summary>
    /// <param name="version">1 to write every glyph as a paint; null to choose as fontTools does.</param>
    public static byte[] Build(IReadOnlyList<string> glyphOrder, IReadOnlyList<(string Glyph, IColorGlyph Color)> colorGlyphs,
        IReadOnlyDictionary<string, ClipBox>? clipBoxes = null, int? version = null, VariationStore? varStore = null,
        DeltaSetIndexMap? varIndexMap = null)
    {
        var builder = new ColrBuilder(glyphOrder);
        var byGid = colorGlyphs.OrderBy(g => builder.Gid(g.Glyph)).ToList();
        if (byGid.Select(g => g.Glyph).Distinct().Count() != byGid.Count) throw new GeneratorException("a color glyph given twice");

        var v0 = new List<(string Glyph, ColorLayers Layers)>();
        var v1 = new List<(string Glyph, Paint Paint)>();
        var allV1 = version == 1 || varStore is not null;
        foreach (var (glyph, color) in byGid)
        {
            switch (color)
            {
                case ColorLayers layers when !allV1:
                    v0.Add((glyph, layers));
                    break;
                case Paint paint:
                    v1.Add((glyph, paint));
                    break;
                default:
                    throw new GeneratorException($"{glyph}: version 0 layers in a table written as version 1");
            }
        }
        version ??= v1.Count > 0 || varStore is not null ? 1 : 0;
        if (version is not (0 or 1)) throw new GeneratorException($"COLR version {version}");
        if (version == 0 && (v1.Count > 0 || varStore is not null)) throw new GeneratorException("paints or variations in COLR version 0");

        var baseGlyphs = v1.Select(g => (g.Glyph, Paint: builder.BuildPaint(g.Paint))).ToList();

        var writer = new TableWriter();
        writer.U16(version.Value);
        writer.U16(v0.Count);
        if (v0.Count == 0)
        {
            writer.NullOffset(4);
        }
        else
        {
            var records = writer.Offset("BaseGlyphRecordArray", 4);
            var first = 0;
            foreach (var (glyph, layers) in v0)
            {
                records.U16(builder.Gid(glyph));
                records.U16(first);
                records.U16(layers.Layers.Count);
                first += layers.Layers.Count;
            }
        }
        var layerRecords = v0.SelectMany(g => g.Layers.Layers).ToList();
        if (layerRecords.Count == 0)
        {
            writer.NullOffset(4);
        }
        else
        {
            var records = writer.Offset("LayerRecordArray", 4);
            foreach (var (glyph, paletteIndex) in layerRecords)
            {
                records.U16(builder.Gid(glyph));
                records.U16(paletteIndex);
            }
        }
        writer.U16(layerRecords.Count);
        if (version == 1)
        {
            var list = writer.Offset("BaseGlyphList", 4);
            list.U32(baseGlyphs.Count);
            foreach (var (glyph, paint) in baseGlyphs)
            {
                list.U16(builder.Gid(glyph));
                paint.Write(list.Offset("Paint", 4), builder);
            }
            if (builder._layers.Count == 0)
            {
                writer.NullOffset(4);
            }
            else
            {
                var layers = writer.Offset("LayerList", 4);
                layers.U32(builder._layers.Count);
                foreach (var paint in builder._layers) paint.Write(layers.Offset("Paint", 4), builder);
            }
            if (clipBoxes is null || clipBoxes.Count == 0) writer.NullOffset(4);
            else builder.WriteClipList(writer.Offset("ClipList", 4), clipBoxes);
            writer.Table("VarIndexMap", varIndexMap, builder._glyphs, 4);
            writer.Table("VarStore", varStore, builder._glyphs, 4);
        }
        return writer.GetAllData();
    }

    /// <summary>A paint as fontTools' table builder builds it.</summary>
    internal Paint BuildPaint(Paint paint) => paint.Build(this);

    /// <summary>
    /// Layers as fontTools' <c>_beforeBuildPaintColrLayers</c> builds them: each layer built; one layer is that paint;
    /// else runs already in the layer list reused, and the rest added to it as a new slice.
    /// </summary>
    internal Paint BuildLayers(IReadOnlyList<Paint> given)
    {
        var layers = given.Select(BuildPaint).ToList();
        if (layers.Count == 1) return layers[0];
        layers = TryReuse(layers);
        if (layers.Count > MaxLayers) throw new GeneratorException($"{layers.Count} layers: more than {MaxLayers} would be built into a tree of layers, which is not done here");
        if (layers.Count == 1) return layers[0];
        var slice = new PaintLayerSlice(layers.Count, _layers.Count);
        _layers.AddRange(layers);
        foreach (var (lower, upper) in ReuseRanges(layers.Count)) _reusePool[[.. layers.Take(upper).Skip(lower)]] = lower + slice.FirstLayerIndex;
        return slice;
    }

    private List<Paint> TryReuse(List<Paint> layers)
    {
        var found = true;
        while (found)
        {
            found = false;
            var ranges = ReuseRanges(layers.Count).OrderByDescending(r => (r.Upper - r.Lower, r.Upper, r.Lower)).ToList();
            foreach (var (lower, upper) in ranges)
            {
                if (!_reusePool.TryGetValue([.. layers.Take(upper).Skip(lower)], out var first)) continue;
                layers = [.. layers.Take(lower), new PaintLayerSlice(upper - lower, first), .. layers.Skip(upper)];
                found = true;
                break;
            }
        }
        return layers;
    }

    /// <summary>The runs of at least two layers that may be reused, as fontTools' <c>_reuse_ranges</c>.</summary>
    private static IEnumerable<(int Lower, int Upper)> ReuseRanges(int count)
    {
        for (var lower = 0; lower < count; lower++)
        {
            for (var upper = lower + 2; upper < Math.Min(count + 1, lower + 2 + MaxReuseLength); upper++)
                yield return (lower, upper);
        }
    }

    /// <summary>ClipList format 1: each box once, over runs of consecutive glyph ids (<c>ClipList.preWrite</c>).</summary>
    private void WriteClipList(TableWriter writer, IReadOnlyDictionary<string, ClipBox> clipBoxes)
    {
        var records = new List<(int Start, int End, ClipBox Box)>();
        foreach (var group in clipBoxes.GroupBy(c => c.Value))
        {
            var ids = group.Select(c => Gid(c.Key)).Order().ToList();
            var start = ids[0];
            for (var i = 1; i <= ids.Count; i++)
            {
                if (i < ids.Count && ids[i] == ids[i - 1] + 1) continue;
                records.Add((start, ids[i - 1], group.Key));
                if (i < ids.Count) start = ids[i];
            }
        }
        writer.U8(1);
        writer.U32(records.Count);
        foreach (var (start, end, box) in records.OrderBy(r => (r.Start, r.End)))
        {
            writer.U16(start);
            writer.U16(end);
            var table = writer.Offset("ClipBox", 3);
            table.U8(box.VarIndexBase is null ? 1 : 2);
            table.I16(box.XMin);
            table.I16(box.YMin);
            table.I16(box.XMax);
            table.I16(box.YMax);
            if (box.VarIndexBase is { } index) table.U32(index);
        }
    }

    private sealed class PaintSequenceComparer : IEqualityComparer<Paint[]>
    {
        public static readonly PaintSequenceComparer Instance = new();

        public bool Equals(Paint[]? x, Paint[]? y) => x is not null && y is not null && x.SequenceEqual(y);

        public int GetHashCode(Paint[] paints)
        {
            var hash = new HashCode();
            foreach (var paint in paints) hash.Add(paint);
            return hash.ToHashCode();
        }
    }
}

/// <summary>CPAL as fontTools 4.63's <c>colorLib.builder.buildCPAL</c> builds and <c>C_P_A_L_.py</c> compiles it.</summary>
internal static class Cpal
{
    /// <summary>
    /// CPAL version 0: palettes of (red, green, blue, alpha) from 0 to 1, each stored as bytes rounded half to even (as
    /// Python's <c>round</c>), in blue, green, red, alpha order; equal palettes share their color records.
    /// </summary>
    public static byte[] Compile(IReadOnlyList<IReadOnlyList<(double Red, double Green, double Blue, double Alpha)>> palettes)
    {
        if (palettes.Count == 0 || palettes.Select(p => p.Count).Distinct().Count() != 1) throw new GeneratorException("color palettes have different lengths");
        var entries = palettes[0].Count;
        var records = new List<byte[]>();
        var indices = new List<int>();
        foreach (var palette in palettes)
        {
            var packed = new byte[entries * 4];
            for (var i = 0; i < entries; i++)
            {
                var (red, green, blue, alpha) = palette[i];
                ReadOnlySpan<double> bgra = [blue, green, red, alpha];
                for (var c = 0; c < 4; c++)
                {
                    if (bgra[c] is < 0 or > 1) throw new GeneratorException($"a palette color out of range: {palette[i]}");
                    packed[(i * 4) + c] = (byte)Math.Round(bgra[c] * 255, MidpointRounding.ToEven);
                }
            }
            var index = records.FindIndex(r => r.AsSpan().SequenceEqual(packed));
            if (index < 0)
            {
                index = records.Count;
                records.Add(packed);
            }
            indices.Add(index * entries);
        }
        var data = new ByteWriter().U16(0).U16(entries).U16(palettes.Count).U16(records.Count * entries).U32(12 + (2 * indices.Count));
        foreach (var index in indices) data.U16(index);
        foreach (var record in records) data.Bytes(record);
        return data.ToArray();
    }
}

/// <summary>The fixed-point fields of COLR, rounded as fontTools rounds them (<c>otRound</c>).</summary>
internal static class ColrWriting
{
    public static void F2Dot14(this TableWriter writer, double value) => writer.I16(Checked(Paint.Round(value * 16384), short.MinValue, short.MaxValue));

    /// <summary>An angle in degrees as a fraction of half a turn, less the bias (1 for a sweep's start and end).</summary>
    public static void Angle(this TableWriter writer, double degrees, double bias) => writer.F2Dot14((degrees / 180) - bias);

    public static void Fixed(this TableWriter writer, double value) =>
        writer.Bytes(new ByteWriter().I32(Checked(Paint.Round(value * 65536), int.MinValue, int.MaxValue)).ToArray());

    private static int Checked(double value, int min, int max) =>
        value >= min && value <= max ? (int)value : throw new GeneratorException($"{value} is out of range {min} to {max}");
}
