using System.Numerics;
using Cis.Graphics;

namespace Cis.Text;

/// <summary>A color glyph instance: which palette, and the COLR variation store's region scalars (empty at the default).</summary>
internal readonly record struct ColorInstance(int Palette, float[] Scalars);

/// <summary>
/// The <c>COLR</c> table: version 0 glyphs (layers of outlines, each filled with a palette color) and version 1 glyphs
/// (graphs of paint tables with gradients, transforms and composite modes, variable in a variable font).
/// </summary>
/// <remarks>
/// <para>
/// The table's lists are checked when the face loads, and so is every paint graph. Each distinct paint table is
/// checked once (glyphs share sub-graphs, so checking per glyph could multiply the work), and each base glyph gets
/// a verdict: it draws, or it is malformed (a cycle, data out of range, nesting deeper than <see cref="MaxDepth"/>,
/// or more than <see cref="MaxPaints"/> paints to visit) and draws nothing. Emitting a glyph that passed then needs
/// no checks.
/// </para>
/// <para>Unknown paint formats draw nothing, and unknown composite modes composite as Clear, as COLR requires.</para>
/// </remarks>
internal sealed class ColorGlyphs
{
    /// <summary>How deeply paint tables may nest along any path of a glyph's graph.</summary>
    public const int MaxDepth = 64;

    /// <summary>How many paint tables drawing one glyph may visit, counting shared ones each time they are reached.</summary>
    public const int MaxPaints = 10_000;

    private const byte NotColor = 0;
    private const byte Layers = 1;
    private const byte PaintGraph = 2;
    private const byte Malformed = 3;
    private const uint NoVariation = 0xFFFFFFFF;

    [ThreadStatic]
    private static GradientStop[]? s_stops;

    private readonly FontBytes _colr;
    private readonly ColorPalettes? _palettes;
    private readonly int _glyphCount;
    private readonly byte[] _kinds;

    private readonly int _baseCount;
    private readonly long _baseRecords;
    private readonly int _layerCount;
    private readonly long _layerRecords;

    private readonly uint _paintCount;
    private readonly long _paintRecords;
    private readonly uint _layerPaintCount;
    private readonly long _layerList;
    private readonly uint _clipCount;
    private readonly long _clipList;
    private readonly DeltaSetIndexMap _varIndexMap;

    public ColorGlyphs(FontBytes colr, int glyphCount, ColorPalettes? palettes, int axisCount)
    {
        _colr = colr;
        _palettes = palettes;
        _glyphCount = glyphCount;
        _kinds = new byte[glyphCount];

        var version = colr.U16(0);
        _baseCount = colr.U16(2);
        _baseRecords = colr.U32(4);
        _layerRecords = colr.U32(8);
        _layerCount = colr.U16(12);
        if (_baseCount > 0) colr.CheckArray(_baseRecords, _baseCount, 6, "COLR base glyph records");
        if (_layerCount > 0) colr.CheckArray(_layerRecords, _layerCount, 4, "COLR layer records");

        if (version >= 1)
        {
            var baseList = colr.U32(14);
            if (baseList != 0)
            {
                _paintCount = colr.U32(baseList);
                _paintRecords = baseList + 4;
                colr.CheckArray(_paintRecords, _paintCount, 6, "COLR base glyph list");
            }
            var layerList = colr.U32(18);
            if (layerList != 0)
            {
                _layerList = layerList;
                _layerPaintCount = colr.U32(layerList);
                colr.CheckArray(layerList + 4, _layerPaintCount, 4, "COLR layer list");
            }
            var clipList = colr.U32(22);
            if (clipList != 0)
            {
                if (colr.U8(clipList) != 1) InvalidFontException.Throw("The COLR clip list has an unknown format.");
                _clipList = clipList;
                _clipCount = colr.U32(clipList + 1);
                colr.CheckArray(clipList + 5, _clipCount, 7, "COLR clip list");
            }
            var map = colr.U32(26);
            if (map != 0) _varIndexMap = new DeltaSetIndexMap(colr, map);
            var store = colr.U32(30);
            if (store != 0 && axisCount > 0) Store = new ItemVariationStore(colr.Slice(store), axisCount);
        }

        ClassifyLayerGlyphs();
        ClassifyPaintGlyphs();
    }

    /// <summary>The variation store of a variable COLR table, or null.</summary>
    public ItemVariationStore? Store { get; }

    /// <summary>Whether <paramref name="glyph"/> has a color form (which may be malformed and draw nothing).</summary>
    public bool IsColorGlyph(ushort glyph) => glyph < _glyphCount && _kinds[glyph] != NotColor;

    /// <summary>Writes the glyph's paint operations; a malformed glyph writes none.</summary>
    public void Emit(ushort glyph, IColorGlyphSink sink, ColorInstance instance)
    {
        switch (glyph < _glyphCount ? _kinds[glyph] : NotColor)
        {
            case Layers:
                EmitLayers(glyph, sink, instance);
                break;
            case PaintGraph:
                EmitBaseGlyph(glyph, sink, instance);
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// The clip box of a version 1 glyph that passed its checks, at the instance; false when it has none. Clip boxes
    /// belong to paint graphs only: a version 0 glyph has none, and a malformed glyph's may be what is malformed.
    /// </summary>
    public bool TryGetClipBox(ushort glyph, ColorInstance instance, out Rect box)
    {
        box = Rect.Empty;
        if (glyph >= _glyphCount || _kinds[glyph] != PaintGraph || !FindClip(glyph, out var at)) return false;
        float xMin = _colr.I16(at + 1), yMin = _colr.I16(at + 3), xMax = _colr.I16(at + 5), yMax = _colr.I16(at + 7);
        if (_colr.U8(at) == 2)
        {
            var b = _colr.U32(at + 9);
            xMin += Delta(instance, b, 0);
            yMin += Delta(instance, b, 1);
            xMax += Delta(instance, b, 2);
            yMax += Delta(instance, b, 3);
        }
        box = xMax > xMin && yMax > yMin ? Rect.FromLTRB(xMin, yMin, xMax, yMax) : Rect.Empty;
        return true;
    }

    // ---- loading: version 0 --------------------------------------------------------------------------------

    private void ClassifyLayerGlyphs()
    {
        var previous = -1;
        for (var i = 0; i < _baseCount; i++)
        {
            var record = _baseRecords + (6L * i);
            int glyph = _colr.U16(record);
            if (glyph <= previous) InvalidFontException.Throw("COLR base glyph records are out of order.");
            previous = glyph;
            if (glyph >= _glyphCount) continue;
            var first = _colr.U16(record + 2);
            var count = _colr.U16(record + 4);
            var ok = first + count <= _layerCount;
            for (var l = 0; ok && l < count; l++)
            {
                var layer = _layerRecords + (4L * (first + l));
                ok = _colr.U16(layer) < _glyphCount && PaletteIndexIsValid(_colr.U16(layer + 2));
            }
            _kinds[glyph] = ok ? Layers : Malformed;
        }
    }

    // ---- loading: version 1 --------------------------------------------------------------------------------

    /// <summary>What checking one paint table and the graph below it found.</summary>
    private struct PaintCheck
    {
        public bool Visiting;
        public bool Valid;
        public int Depth;
        public int Paints;
    }

    private void ClassifyPaintGlyphs()
    {
        if (_paintCount == 0) return;
        var previous = -1;
        for (var i = 0L; i < _paintCount; i++)
        {
            int glyph = _colr.U16(_paintRecords + (6 * i));
            if (glyph <= previous) InvalidFontException.Throw("The COLR base glyph list is out of order.");
            previous = glyph;
        }
        var previousEnd = -1;
        for (var i = 0L; i < _clipCount; i++)
        {
            var clip = _clipList + 5 + (7 * i);
            int start = _colr.U16(clip), end = _colr.U16(clip + 2);
            if (start > end || start <= previousEnd) InvalidFontException.Throw("The COLR clip list is out of order.");
            previousEnd = end;
        }

        var checks = new Dictionary<long, PaintCheck>();
        for (var i = 0L; i < _paintCount; i++)
        {
            var record = _paintRecords + (6 * i);
            var glyph = _colr.U16(record);
            if (glyph >= _glyphCount) continue;
            var root = _paintRecords - 4 + _colr.U32(record + 2);
            var check = Check(root, checks);
            var ok = check.Valid && check.Depth <= MaxDepth && check.Paints <= MaxPaints && ClipIsValid(glyph);
            _kinds[glyph] = ok ? PaintGraph : Malformed;
        }
    }

    /// <summary>Checks the paint at <paramref name="root"/> and everything below it, depth first without recursion.</summary>
    private PaintCheck Check(long root, Dictionary<long, PaintCheck> checks)
    {
        if (checks.TryGetValue(root, out var known)) return known;
        var stack = new List<(long Paint, List<long> Children, int Next, PaintCheck Result)>();
        Enter(root);
        while (true)
        {
            var top = stack[^1];
            if (top.Next < top.Children.Count)
            {
                var child = top.Children[top.Next];
                stack[^1] = top with { Next = top.Next + 1 };
                if (!checks.TryGetValue(child, out var found))
                {
                    Enter(child);
                    continue;
                }
                // A paint still being checked is an ancestor: the graph has a cycle.
                stack[^1] = Combine(stack[^1], found.Visiting ? default : found);
                continue;
            }
            var done = top.Result;
            done.Visiting = false;
            done.Depth++;
            done.Paints = Math.Min(done.Paints + 1, MaxPaints + 1);
            checks[top.Paint] = done;
            stack.RemoveAt(stack.Count - 1);
            if (stack.Count == 0) return done;
            stack[^1] = Combine(stack[^1], done);
        }

        void Enter(long paint)
        {
            var children = new List<long>();
            var valid = ReadPaint(paint, children);
            checks[paint] = new PaintCheck { Visiting = true };
            stack.Add((paint, children, 0, new PaintCheck { Valid = valid }));
        }

        static (long, List<long>, int, PaintCheck) Combine((long Paint, List<long> Children, int Next, PaintCheck Result) frame, PaintCheck child)
        {
            var r = frame.Result;
            r.Valid &= child.Valid;
            r.Depth = Math.Max(r.Depth, child.Depth);
            r.Paints = Math.Min(r.Paints + child.Paints, MaxPaints + 1);
            return (frame.Paint, frame.Children, frame.Next, r);
        }
    }

    /// <summary>Checks one paint table's own data and lists the paints it draws; false when it is malformed.</summary>
    private bool ReadPaint(long p, List<long> children)
    {
        if (!_colr.Contains(p, 1)) return false;
        var format = _colr.U8(p);
        switch (format)
        {
            case 1:
                {
                    if (!_colr.Contains(p, 6)) return false;
                    var count = _colr.U8(p + 1);
                    long first = _colr.U32(p + 2);
                    if (_layerList == 0 || first + count > _layerPaintCount) return false;
                    for (var i = 0; i < count; i++)
                    {
                        var offset = _colr.U32(_layerList + 4 + (4 * (first + i)));
                        if (offset == 0) return false;
                        children.Add(_layerList + offset);
                    }
                    return true;
                }
            case 2 or 3:
                return _colr.Contains(p, format == 2 ? 5 : 9) && PaletteIndexIsValid(_colr.U16(p + 1));
            case >= 4 and <= 9:
                {
                    var size = format switch { 4 or 6 => 16, 5 or 7 => 20, 8 => 12, _ => 16 };
                    return _colr.Contains(p, size) && _colr.U24(p + 1) != 0 && ColorLineIsValid(p + _colr.U24(p + 1), variable: format % 2 == 1);
                }
            case 10:
                if (!_colr.Contains(p, 6) || _colr.U16(p + 4) >= _glyphCount) return false;
                return AddChild(p, 1, children);
            case 11:
                {
                    if (!_colr.Contains(p, 3) || !FindRoot(_colr.U16(p + 1), out var root)) return false;
                    children.Add(root);
                    return ClipIsValid(_colr.U16(p + 1));
                }
            case 12 or 13:
                if (!_colr.Contains(p, 7) || _colr.U24(p + 4) == 0 || !_colr.Contains(p + _colr.U24(p + 4), format == 12 ? 24 : 28)) return false;
                return AddChild(p, 1, children);
            case >= 14 and <= 31:
                return _colr.Contains(p, TransformSize(format)) && AddChild(p, 1, children);
            case 32:
                return _colr.Contains(p, 8) && AddChild(p, 1, children) && AddChild(p, 5, children);
            default:
                // Formats this reader does not know draw nothing.
                return true;
        }
    }

    private static int TransformSize(int format) => format switch
    {
        14 or 16 or 28 => 8,
        15 or 17 or 18 or 29 or 30 => 12,
        19 or 31 => 16,
        20 or 24 => 6,
        21 or 22 or 25 or 26 => 10,
        _ => 14, // 23, 27
    };

    /// <summary>Adds the child at the 24-bit offset stored at <paramref name="field"/>; a null offset is malformed.</summary>
    private bool AddChild(long p, long field, List<long> children)
    {
        var offset = _colr.U24(p + field);
        if (offset == 0) return false;
        children.Add(p + offset);
        return true;
    }

    private bool ColorLineIsValid(long at, bool variable)
    {
        if (!_colr.Contains(at, 3)) return false;
        var count = _colr.U16(at + 1);
        var size = variable ? 10 : 6;
        if (!_colr.Contains(at + 3, count * (long)size)) return false;
        for (var i = 0; i < count; i++)
        {
            if (!PaletteIndexIsValid(_colr.U16(at + 3 + (size * i) + 2))) return false;
        }
        return true;
    }

    private bool PaletteIndexIsValid(int index) => index == 0xFFFF || (_palettes is not null && index < _palettes.EntryCount);

    private bool ClipIsValid(ushort glyph)
    {
        if (!FindClip(glyph, out var at)) return true;
        if (!_colr.Contains(at, 1)) return false;
        return _colr.U8(at) switch
        {
            1 => _colr.Contains(at, 9),
            2 => _colr.Contains(at, 13),
            _ => false,
        };
    }

    // ---- lookups -------------------------------------------------------------------------------------------

    /// <summary>The root paint of base glyph <paramref name="glyph"/> in the base glyph list (sorted, checked at load).</summary>
    private bool FindRoot(ushort glyph, out long root)
    {
        var (lo, hi) = (0L, (long)_paintCount - 1);
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            var record = _paintRecords + (6 * mid);
            var found = _colr.U16(record);
            if (found < glyph)
            {
                lo = mid + 1;
            }
            else if (found > glyph)
            {
                hi = mid - 1;
            }
            else
            {
                root = _paintRecords - 4 + _colr.U32(record + 2);
                return true;
            }
        }
        root = 0;
        return false;
    }

    /// <summary>The clip box covering <paramref name="glyph"/> (records sorted and disjoint, checked at load).</summary>
    private bool FindClip(ushort glyph, out long box)
    {
        var (lo, hi) = (0L, (long)_clipCount - 1);
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            var clip = _clipList + 5 + (7 * mid);
            if (glyph < _colr.U16(clip))
            {
                hi = mid - 1;
            }
            else if (glyph > _colr.U16(clip + 2))
            {
                lo = mid + 1;
            }
            else
            {
                box = _clipList + _colr.U24(clip + 4);
                return true;
            }
        }
        box = 0;
        return false;
    }

    // ---- emitting ------------------------------------------------------------------------------------------

    private void EmitLayers(ushort glyph, IColorGlyphSink sink, ColorInstance instance)
    {
        var (lo, hi) = (0, _baseCount - 1);
        while (lo <= hi)
        {
            var mid = (lo + hi) >> 1;
            var record = _baseRecords + (6L * mid);
            var found = _colr.U16(record);
            if (found != glyph)
            {
                if (found < glyph) lo = mid + 1;
                else hi = mid - 1;
                continue;
            }
            var first = _colr.U16(record + 2);
            var count = _colr.U16(record + 4);
            for (var l = 0; l < count; l++)
            {
                var layer = _layerRecords + (4L * (first + l));
                sink.PushClipGlyph(_colr.U16(layer));
                sink.FillSolid(ColorOf(instance, _colr.U16(layer + 2), 1));
                sink.PopClip();
            }
            return;
        }
    }

    private void EmitBaseGlyph(ushort glyph, IColorGlyphSink sink, ColorInstance instance)
    {
        if (!FindRoot(glyph, out var root)) return;
        var clipped = TryGetClipBox(glyph, instance, out var box);
        if (clipped) sink.PushClipRect(box);
        EmitPaint(root, sink, instance);
        if (clipped) sink.PopClip();
    }

    private void EmitPaint(long p, IColorGlyphSink sink, ColorInstance instance)
    {
        var format = _colr.U8(p);
        switch (format)
        {
            case 1:
                {
                    var count = _colr.U8(p + 1);
                    long first = _colr.U32(p + 2);
                    for (var i = 0; i < count; i++) EmitPaint(_layerList + _colr.U32(_layerList + 4 + (4 * (first + i))), sink, instance);
                    break;
                }
            case 2:
                sink.FillSolid(ColorOf(instance, _colr.U16(p + 1), _colr.F2Dot14(p + 3)));
                break;
            case 3:
                sink.FillSolid(ColorOf(instance, _colr.U16(p + 1), _colr.F2Dot14(p + 3) + (Delta(instance, _colr.U32(p + 5), 0) / 16384)));
                break;
            case 4 or 5:
                {
                    var b = format == 5 ? _colr.U32(p + 16) : NoVariation;
                    var stops = Stops(p + _colr.U24(p + 1), format == 5, instance, out var extend);
                    sink.FillLinearGradient(
                        new Point(Word(p + 4, instance, b, 0), Word(p + 6, instance, b, 1)),
                        new Point(Word(p + 8, instance, b, 2), Word(p + 10, instance, b, 3)),
                        new Point(Word(p + 12, instance, b, 4), Word(p + 14, instance, b, 5)),
                        stops,
                        extend);
                    break;
                }
            case 6 or 7:
                {
                    var b = format == 7 ? _colr.U32(p + 16) : NoVariation;
                    var stops = Stops(p + _colr.U24(p + 1), format == 7, instance, out var extend);
                    // Radii are unsigned in the font; variation deltas may still make them negative.
                    sink.FillRadialGradient(
                        new Point(Word(p + 4, instance, b, 0), Word(p + 6, instance, b, 1)),
                        _colr.U16(p + 8) + Delta(instance, b, 2),
                        new Point(Word(p + 10, instance, b, 3), Word(p + 12, instance, b, 4)),
                        _colr.U16(p + 14) + Delta(instance, b, 5),
                        stops,
                        extend);
                    break;
                }
            case 8 or 9:
                {
                    var b = format == 9 ? _colr.U32(p + 12) : NoVariation;
                    var stops = Stops(p + _colr.U24(p + 1), format == 9, instance, out var extend);
                    // Sweep angles carry a bias of 1: (value + 1) * 180 degrees.
                    sink.FillSweepGradient(
                        new Point(Word(p + 4, instance, b, 0), Word(p + 6, instance, b, 1)),
                        (F2Dot14(p + 8, instance, b, 2) + 1) * 180,
                        (F2Dot14(p + 10, instance, b, 3) + 1) * 180,
                        stops,
                        extend);
                    break;
                }
            case 10:
                sink.PushClipGlyph(_colr.U16(p + 4));
                EmitPaint(p + _colr.U24(p + 1), sink, instance);
                sink.PopClip();
                break;
            case 11:
                EmitBaseGlyph(_colr.U16(p + 1), sink, instance);
                break;
            case >= 12 and <= 31:
                sink.PushTransform(TransformOf(p, format, instance));
                EmitPaint(p + _colr.U24(p + 1), sink, instance);
                sink.PopTransform();
                break;
            case 32:
                sink.PushLayer();
                EmitPaint(p + _colr.U24(p + 5), sink, instance);
                sink.PushLayer();
                EmitPaint(p + _colr.U24(p + 1), sink, instance);
                // An unknown mode is past the last one the enumeration names, which composites as Clear.
                sink.PopLayer((CompositeMode)_colr.U8(p + 4));
                sink.PopLayer(CompositeMode.SourceOver);
                break;
            default:
                break;
        }
    }

    private Matrix3x2 TransformOf(long p, int format, ColorInstance instance)
    {
        if (format is 12 or 13)
        {
            var t = p + _colr.U24(p + 4);
            var b = format == 13 ? _colr.U32(t + 24) : NoVariation;
            return new Matrix3x2(
                Fixed(t, instance, b, 0),
                Fixed(t + 4, instance, b, 1),
                Fixed(t + 8, instance, b, 2),
                Fixed(t + 12, instance, b, 3),
                Fixed(t + 16, instance, b, 4),
                Fixed(t + 20, instance, b, 5));
        }
        // Odd formats are the variable ones: their varIndexBase is the last field.
        var vb = format % 2 == 1 ? _colr.U32(p + TransformSize(format) - 4) : NoVariation;
        switch (format)
        {
            case 14 or 15:
                return Matrix3x2.CreateTranslation(Word(p + 4, instance, vb, 0), Word(p + 6, instance, vb, 1));
            case >= 16 and <= 19:
                var scale = Matrix3x2.CreateScale(F2Dot14(p + 4, instance, vb, 0), F2Dot14(p + 6, instance, vb, 1));
                return Around(scale, p, format >= 18 ? 8 : 0, instance, vb, 2);
            case >= 20 and <= 23:
                return Around(Matrix3x2.CreateScale(F2Dot14(p + 4, instance, vb, 0)), p, format >= 22 ? 6 : 0, instance, vb, 1);
            case >= 24 and <= 27:
                // Angles are in half turns, counter-clockwise with y up: x' = x cos - y sin, y' = x sin + y cos.
                var rotation = Matrix3x2.CreateRotation(F2Dot14(p + 4, instance, vb, 0) * MathF.PI);
                return Around(rotation, p, format >= 26 ? 6 : 0, instance, vb, 1);
            default:
                {
                    // Skew angles, in half turns: x skews by -tan(x angle) per unit of y, y by tan(y angle) per unit of x.
                    var x = F2Dot14(p + 4, instance, vb, 0) * MathF.PI;
                    var y = F2Dot14(p + 6, instance, vb, 1) * MathF.PI;
                    return Around(new Matrix3x2(1, MathF.Tan(y), -MathF.Tan(x), 1, 0, 0), p, format >= 30 ? 8 : 0, instance, vb, 2);
                }
        }
    }

    /// <summary>
    /// Applies <paramref name="m"/> around the center stored at <paramref name="centerAt"/> bytes into the paint (0
    /// when the format has none), whose variation indices start at <paramref name="index"/>.
    /// </summary>
    private Matrix3x2 Around(Matrix3x2 m, long p, int centerAt, ColorInstance instance, uint varIndexBase, int index)
    {
        if (centerAt == 0) return m;
        var cx = Word(p + centerAt, instance, varIndexBase, index);
        var cy = Word(p + centerAt + 2, instance, varIndexBase, index + 1);
        return Matrix3x2.CreateTranslation(-cx, -cy) * m * Matrix3x2.CreateTranslation(cx, cy);
    }

    /// <summary>Reads a color line's stops into the thread's buffer.</summary>
    private ReadOnlySpan<GradientStop> Stops(long line, bool variable, ColorInstance instance, out GradientExtend extend)
    {
        var mode = _colr.U8(line);
        // An unknown extend mode pads.
        extend = mode <= 2 ? (GradientExtend)mode : GradientExtend.Pad;
        int count = _colr.U16(line + 1);
        var size = variable ? 10 : 6;
        var stops = s_stops;
        if (stops is null || stops.Length < count) s_stops = stops = new GradientStop[Math.Max(count, 16)];
        for (var i = 0; i < count; i++)
        {
            var at = line + 3 + (size * i);
            var b = variable ? _colr.U32(at + 6) : NoVariation;
            var offset = F2Dot14(at, instance, b, 0);
            var alpha = F2Dot14(at + 4, instance, b, 1);
            stops[i] = new GradientStop(offset, ColorOf(instance, _colr.U16(at + 2), alpha));
        }
        return stops.AsSpan(0, count);
    }

    private GlyphColor ColorOf(ColorInstance instance, int paletteIndex, float alpha)
    {
        alpha = Math.Clamp(alpha, 0, 1);
        if (paletteIndex == 0xFFFF) return GlyphColor.Foreground(alpha);
        return GlyphColor.Palette(_palettes!.Get(instance.Palette, paletteIndex).MultiplyAlpha(alpha));
    }

    // ---- variable values -----------------------------------------------------------------------------------

    private float Word(long at, ColorInstance instance, uint varIndexBase, int index) => _colr.I16(at) + Delta(instance, varIndexBase, index);

    private float F2Dot14(long at, ColorInstance instance, uint varIndexBase, int index) => _colr.F2Dot14(at) + (Delta(instance, varIndexBase, index) / 16384);

    private float Fixed(long at, ColorInstance instance, uint varIndexBase, int index) => _colr.Fixed(at) + (Delta(instance, varIndexBase, index) / 65536);

    /// <summary>The raw delta for item <paramref name="varIndexBase"/> + <paramref name="index"/> at the instance.</summary>
    private float Delta(ColorInstance instance, uint varIndexBase, int index)
    {
        if (Store is null || instance.Scalars.Length == 0 || varIndexBase == NoVariation) return 0;
        var item = (long)varIndexBase + index;
        if (item > uint.MaxValue) return 0;
        // Without an index map, the item is itself the delta-set index: outer in the high word, inner in the low.
        var (outer, inner) = _varIndexMap.IsEmpty ? ((int)(item >> 16), (int)(item & 0xFFFF)) : _varIndexMap.Map(item);
        return Store.GetDelta(outer, inner, instance.Scalars);
    }
}
