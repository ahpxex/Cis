using System.Buffers;

namespace Cis.Text;

/// <summary>
/// The <c>gvar</c> table: per-glyph point deltas of a variable TrueType font, applied to a glyph's points (or a
/// composite's component offsets) and its four phantom points.
/// </summary>
internal sealed class GlyphVariations
{
    private const int SharedPointNumbers = 0x8000;
    private const int EmbeddedPeak = 0x8000;
    private const int IntermediateRegion = 0x4000;
    private const int PrivatePointNumbers = 0x2000;

    private readonly FontBytes _gvar;
    private readonly int _axisCount;
    private readonly int _sharedTupleCount;
    private readonly long _sharedTuples;
    private readonly int _glyphCount;
    private readonly bool _longOffsets;
    private readonly long _dataStart;

    public GlyphVariations(FontBytes gvar, int glyphCount, int axisCount)
    {
        if (gvar.Length < 20 || gvar.U16(0) != 1) InvalidFontException.Throw("The gvar table is malformed.");
        if (gvar.U16(4) != axisCount) InvalidFontException.Throw("The gvar table has a different number of axes than fvar.");
        _gvar = gvar;
        _axisCount = axisCount;
        _sharedTupleCount = gvar.U16(6);
        _sharedTuples = gvar.U32(8);
        gvar.CheckArray(_sharedTuples, _sharedTupleCount, 2L * axisCount, "gvar shared tuples");
        // Glyphs past the table's own count (if it disagrees with maxp) have no variations.
        _glyphCount = Math.Min(gvar.U16(12), glyphCount);
        _longOffsets = (gvar.U16(14) & 1) != 0;
        _dataStart = gvar.U32(16);
        gvar.CheckArray(20, _glyphCount + 1, _longOffsets ? 4 : 2, "gvar offsets");
    }

    /// <summary>
    /// Adds the glyph's deltas at <paramref name="coordinates"/> to its points.
    /// </summary>
    /// <param name="x">The x of every point, then the four phantom points.</param>
    /// <param name="y">The y of every point, then the four phantom points.</param>
    /// <param name="contourEnds">
    /// For a simple glyph, the index of each contour's last point: points a tuple leaves out are inferred from their
    /// neighbors (IUP). Empty for a composite, whose untouched "points" (component offsets) stay put.
    /// </param>
    /// <param name="budget">
    /// Work left for the glyph being decoded, in axis and point visits: each tuple costs its axes, and each applied one
    /// its points. A glyph declares up to 4095 tuples, so without a budget a few kilobytes could demand billions of
    /// steps (more so through composites that apply each component's deltas again).
    /// </param>
    public void Apply(int glyph, ReadOnlySpan<float> coordinates, Span<float> x, Span<float> y, ReadOnlySpan<int> contourEnds, ref int budget)
    {
        if (glyph >= _glyphCount) return;
        var (start, end) = _longOffsets
            ? ((long)_gvar.U32(20 + (4L * glyph)), (long)_gvar.U32(24 + (4L * glyph)))
            : (2L * _gvar.U16(20 + (2L * glyph)), 2L * _gvar.U16(22 + (2L * glyph)));
        if (end <= start) return;
        var data = _gvar.Slice(_dataStart + start, end - start);

        var pointCount = x.Length;
        var header = data.U16(0);
        var tupleCount = header & 0x0FFF;
        long serialized = data.U16(2);
        long headerAt = 4;

        var dx = ArrayPool<float>.Shared.Rent(pointCount);
        var dy = ArrayPool<float>.Shared.Rent(pointCount);
        var touched = ArrayPool<bool>.Shared.Rent(pointCount);
        var points = ArrayPool<int>.Shared.Rent(pointCount);
        var sharedPoints = ArrayPool<int>.Shared.Rent(pointCount);
        // Inferred deltas interpolate between the original points, not ones earlier tuples already moved.
        var originalX = contourEnds.IsEmpty ? [] : ArrayPool<float>.Shared.Rent(pointCount);
        var originalY = contourEnds.IsEmpty ? [] : ArrayPool<float>.Shared.Rent(pointCount);
        var tuples = ArrayPool<float>.Shared.Rent(3 * _axisCount);
        try
        {
            if (!contourEnds.IsEmpty)
            {
                x.CopyTo(originalX);
                y.CopyTo(originalY);
            }
            var sharedCount = -1;
            if ((header & SharedPointNumbers) != 0) sharedCount = ReadPoints(data, ref serialized, pointCount, sharedPoints);
            var peak = tuples.AsSpan(0, _axisCount);
            var startTuple = tuples.AsSpan(_axisCount, _axisCount);
            var endTuple = tuples.AsSpan(2 * _axisCount, _axisCount);

            for (var t = 0; t < tupleCount; t++)
            {
                budget -= _axisCount;
                if (budget < 0) InvalidFontException.Throw($"Glyph {glyph} has too much variation data.");
                var size = data.U16(headerAt);
                var index = data.U16(headerAt + 2);
                headerAt += 4;
                if ((index & EmbeddedPeak) != 0)
                {
                    for (var a = 0; a < _axisCount; a++) peak[a] = data.F2Dot14(headerAt + (2L * a));
                    headerAt += 2L * _axisCount;
                }
                else
                {
                    var shared = index & 0x0FFF;
                    if (shared >= _sharedTupleCount) InvalidFontException.Throw("A gvar tuple refers to a shared tuple that does not exist.");
                    for (var a = 0; a < _axisCount; a++) peak[a] = _gvar.F2Dot14(_sharedTuples + (2L * ((shared * (long)_axisCount) + a)));
                }
                var intermediate = (index & IntermediateRegion) != 0;
                if (intermediate)
                {
                    for (var a = 0; a < _axisCount; a++)
                    {
                        startTuple[a] = data.F2Dot14(headerAt + (2L * a));
                        endTuple[a] = data.F2Dot14(headerAt + (2L * (_axisCount + a)));
                    }
                    headerAt += 4L * _axisCount;
                }

                var tupleData = serialized;
                serialized += size;
                var scalar = 1f;
                for (var a = 0; a < _axisCount && scalar != 0; a++)
                {
                    var p = peak[a];
                    float s = intermediate ? startTuple[a] : MathF.Min(p, 0), e = intermediate ? endTuple[a] : MathF.Max(p, 0);
                    scalar *= VariationAxes.AxisScalar(coordinates[a], s, p, e);
                }
                if (scalar == 0) continue;
                budget -= pointCount;
                if (budget < 0) InvalidFontException.Throw($"Glyph {glyph} has too much variation data.");

                var tuple = data.Slice(tupleData, size);
                long at = 0;
                int count;
                ReadOnlySpan<int> numbers;
                if ((index & PrivatePointNumbers) != 0)
                {
                    count = ReadPoints(tuple, ref at, pointCount, points);
                    numbers = points;
                }
                else
                {
                    if (sharedCount < 0) InvalidFontException.Throw("A gvar tuple uses shared point numbers the glyph does not have.");
                    count = sharedCount;
                    numbers = sharedPoints;
                }

                // Count 0 means every point (and the deltas then cover each point, phantoms included).
                var all = count == 0;
                var deltaCount = all ? pointCount : count;
                touched.AsSpan(0, pointCount).Clear();
                dx.AsSpan(0, pointCount).Clear();
                dy.AsSpan(0, pointCount).Clear();
                ReadDeltas(tuple, ref at, deltaCount, dx, numbers, all, touched);
                ReadDeltas(tuple, ref at, deltaCount, dy, numbers, all, touched);
                if (!all && !contourEnds.IsEmpty) InferUntouched(originalX, originalY, contourEnds, dx, dy, touched);
                for (var i = 0; i < pointCount; i++)
                {
                    x[i] += dx[i] * scalar;
                    y[i] += dy[i] * scalar;
                }
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(dx);
            ArrayPool<float>.Shared.Return(dy);
            ArrayPool<bool>.Shared.Return(touched);
            ArrayPool<int>.Shared.Return(points);
            ArrayPool<int>.Shared.Return(sharedPoints);
            if (originalX.Length > 0) ArrayPool<float>.Shared.Return(originalX);
            if (originalY.Length > 0) ArrayPool<float>.Shared.Return(originalY);
            ArrayPool<float>.Shared.Return(tuples);
        }
    }

    /// <summary>Reads packed point numbers; returns how many (0 meaning all points).</summary>
    private static int ReadPoints(FontBytes data, ref long at, int pointCount, int[] points)
    {
        int count = data.U8(at++);
        if ((count & 0x80) != 0) count = ((count & 0x7F) << 8) | data.U8(at++);
        if (count == 0) return 0;
        if (count > pointCount) InvalidFontException.Throw("A gvar tuple lists more points than the glyph has.");
        var read = 0;
        var point = 0;
        while (read < count)
        {
            var control = data.U8(at++);
            var run = (control & 0x7F) + 1;
            var words = (control & 0x80) != 0;
            for (var i = 0; i < run && read < count; i++)
            {
                point += words ? data.U16(at) : data.U8(at);
                at += words ? 2 : 1;
                if (point >= pointCount) InvalidFontException.Throw("A gvar tuple refers to a point the glyph does not have.");
                points[read++] = point;
            }
        }
        return count;
    }

    private static void ReadDeltas(FontBytes data, ref long at, int count, float[] deltas, ReadOnlySpan<int> numbers, bool all, bool[] touched)
    {
        var read = 0;
        while (read < count)
        {
            var control = data.U8(at++);
            var run = (control & 0x3F) + 1;
            var kind = control & 0xC0;
            for (var i = 0; i < run && read < count; i++, read++)
            {
                int value;
                switch (kind)
                {
                    case 0x80:
                        value = 0;
                        break;
                    case 0x40:
                        value = data.I16(at);
                        at += 2;
                        break;
                    case 0xC0:
                        value = data.I32(at);
                        at += 4;
                        break;
                    default:
                        value = data.I8(at);
                        at += 1;
                        break;
                }
                var point = all ? read : numbers[read];
                deltas[point] = value;
                touched[point] = true;
            }
        }
    }

    /// <summary>
    /// Interpolates the deltas of points a tuple leaves out (IUP): per contour and per axis, a point between two
    /// touched neighbors (in original coordinates) interpolates their deltas; outside them, it takes the nearer one's.
    /// </summary>
    private static void InferUntouched(float[] x, float[] y, ReadOnlySpan<int> contourEnds, float[] dx, float[] dy, bool[] touched)
    {
        var first = 0;
        foreach (var last in contourEnds)
        {
            var firstTouched = -1;
            for (var i = first; i <= last; i++)
            {
                if (touched[i])
                {
                    firstTouched = i;
                    break;
                }
            }
            if (firstTouched >= 0)
            {
                // Walk the touched points cyclically, filling the untouched run after each one.
                var current = firstTouched;
                do
                {
                    var next = current == last ? first : current + 1;
                    while (!touched[next]) next = next == last ? first : next + 1;
                    FillRun(x, dx, first, last, current, next);
                    FillRun(y, dy, first, last, current, next);
                    current = next;
                }
                while (current != firstTouched);
            }
            first = last + 1;
        }
    }

    private static void FillRun(float[] coordinates, float[] deltas, int first, int last, int from, int to)
    {
        float c1 = coordinates[from], c2 = coordinates[to], d1 = deltas[from], d2 = deltas[to];
        if (c1 > c2)
        {
            (c1, c2) = (c2, c1);
            (d1, d2) = (d2, d1);
        }
        for (var i = from == last ? first : from + 1; i != to; i = i == last ? first : i + 1)
        {
            // Neighbors at the same coordinate agree on a delta or cancel out; otherwise clamp or interpolate.
            var c = coordinates[i];
            deltas[i] = c1 == c2 ? (d1 == d2 ? d1 : 0) : c <= c1 ? d1 : c >= c2 ? d2 : d1 + ((c - c1) * (d2 - d1) / (c2 - c1));
        }
    }
}
