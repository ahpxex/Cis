namespace Cis.Generators.OpenType;

/// <summary>A variation axis of fvar: its tag, range and default, and the id of its name.</summary>
internal readonly record struct VariationAxis(string Tag, double Minimum, double Default, double Maximum, int NameId);

/// <summary>A named instance of fvar: the ids of its style and PostScript names (0xFFFF for none), and where it is on each axis.</summary>
internal sealed record NamedInstance(int SubfamilyNameId, int PostScriptNameId, IReadOnlyDictionary<string, double> Coordinates);

/// <summary>
/// One tuple variation of a glyph: the region where it applies (start, peak and end on each axis it spans) and a delta
/// for each point, the four phantom points included, or null for a point it leaves to be inferred.
/// </summary>
internal sealed record TupleVariation(IReadOnlyDictionary<string, (double Start, double Peak, double End)> Axes, IReadOnlyList<(int X, int Y)?> Deltas);

/// <summary>The variation tables as fontTools 4.63 compiles them.</summary>
internal static class FontVariations
{
    /// <summary>
    /// fvar: the axes, then the instances, each with its coordinates in the order of the axes and its PostScript name
    /// id when any instance has one (fontTools' <c>table__f_v_a_r.compile</c>).
    /// </summary>
    public static byte[] Fvar(IReadOnlyList<VariationAxis> axes, IReadOnlyList<NamedInstance>? instances = null)
    {
        instances ??= [];
        var postScriptNames = instances.Any(i => i.PostScriptNameId != 0xFFFF);
        var data = new ByteWriter()
            .U32(0x00010000).U16(16).U16(2).U16(axes.Count).U16(20)
            .U16(instances.Count).U16(4 + 4 * axes.Count + (postScriptNames ? 2 : 0));
        foreach (var axis in axes)
            data.Tag(axis.Tag).Fixed(axis.Minimum).Fixed(axis.Default).Fixed(axis.Maximum).U16(0).U16(axis.NameId);
        foreach (var instance in instances)
        {
            data.U16(instance.SubfamilyNameId).U16(0);
            foreach (var axis in axes) data.Fixed(instance.Coordinates[axis.Tag]);
            if (postScriptNames) data.U16(instance.PostScriptNameId);
        }
        return data.ToArray();
    }

    private const int EmbeddedPeakTuple = 0x8000;
    private const int IntermediateRegion = 0x4000;
    private const int PrivatePointNumbers = 0x2000;
    private const int TuplesSharePointNumbers = 0x8000;

    /// <summary>
    /// gvar as fontTools 4.63 compiles it (<c>table__g_v_a_r.compile</c> and <c>TupleVariation.py</c>, sized for space):
    /// the peaks used more than once shared, most used first; each glyph's tuples sharing the set of points that saves the
    /// most; the deltas in runs of zeros, bytes, words or longs; offsets halved into 16 bits while they fit.
    /// </summary>
    public static byte[] Gvar(IReadOnlyList<string> axisTags, IReadOnlyList<string> glyphOrder, IReadOnlyDictionary<string, IReadOnlyList<TupleVariation>> variations)
    {
        foreach (var name in variations.Keys)
            if (!glyphOrder.Contains(name)) throw new GeneratorException($"variations for '{name}', which the font does not have");
        var shared = SharedTuples(axisTags, variations.Values.SelectMany(v => v));
        var sharedIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < shared.Count; i++) sharedIndices[Convert.ToHexString(shared[i])] = i;

        var glyphs = glyphOrder.Select(name => CompileGlyph(axisTags, variations.GetValueOrDefault(name, []), sharedIndices)).ToList();
        var offsets = new List<long> { 0 };
        foreach (var glyph in glyphs) offsets.Add(offsets[^1] + glyph.Length);
        var longOffsets = offsets[^1] > 0xFFFF * 2;
        var offsetData = new ByteWriter();
        foreach (var offset in offsets)
        {
            if (longOffsets) offsetData.U32(offset);
            else offsetData.U16((int)(offset >> 1));
        }

        var offsetToShared = 20 + offsetData.Length;
        var data = new ByteWriter()
            .U16(1).U16(0).U16(axisTags.Count).U16(shared.Count).U32(offsetToShared)
            .U16(glyphs.Count).U16(longOffsets ? 1 : 0).U32(offsetToShared + shared.Sum(t => t.Length))
            .Bytes(offsetData.ToArray());
        foreach (var tuple in shared) data.Bytes(tuple);
        foreach (var glyph in glyphs) data.Bytes(glyph);
        return data.ToArray();
    }

    /// <summary>The peaks used by more than one tuple, most used first, then by their bytes (<c>compileSharedTuples</c>).</summary>
    private static List<byte[]> SharedTuples(IReadOnlyList<string> axisTags, IEnumerable<TupleVariation> variations)
    {
        var counts = new List<(byte[] Coord, int Count)>();
        foreach (var variation in variations)
        {
            var coord = Peak(axisTags, variation);
            var index = counts.FindIndex(c => c.Coord.AsSpan().SequenceEqual(coord));
            if (index >= 0) counts[index] = (counts[index].Coord, counts[index].Count + 1);
            else counts.Add((coord, 1));
        }
        return [.. counts.OrderByDescending(c => c.Count).Take(0x1000)
            .OrderByDescending(c => c.Count).ThenBy(c => c.Coord, ByteOrder.Instance)
            .Where(c => c.Count > 1).Select(c => c.Coord)];
    }

    private static byte[] CompileGlyph(IReadOnlyList<string> axisTags, IReadOnlyList<TupleVariation> variations, Dictionary<string, int> sharedIndices)
    {
        // Each tuple's points: empty for all of them, as fontTools' getUsedPoints; tuples that move none are left out.
        var used = new List<(TupleVariation Variation, int[] Points)>();
        foreach (var variation in variations)
        {
            if (variation.Axes.Keys.Any(a => !axisTags.Contains(a))) throw new GeneratorException("a tuple on an axis the font does not have");
            if (variation.Deltas.All(d => d is not null)) used.Add((variation, []));
            else if (variation.Deltas.Any(d => d is not null)) used.Add((variation, [.. variation.Deltas.Select((d, i) => (d, i)).Where(p => p.d is not null).Select(p => p.i)]));
        }
        if (used.Count == 0) return [];
        if (used.Any(u => u.Variation.Deltas.Count != used[0].Variation.Deltas.Count)) throw new GeneratorException("tuples of different sizes");

        var pointSets = new List<(int[] Points, int Count)>();
        foreach (var (_, points) in used)
        {
            var index = pointSets.FindIndex(p => p.Points.AsSpan().SequenceEqual(points));
            if (index >= 0) pointSets[index] = (pointSets[index].Points, pointSets[index].Count + 1);
            else pointSets.Add((points, 1));
        }
        // The set that saves the most bytes, the first of equals.
        var sharedPoints = pointSets[0];
        foreach (var set in pointSets.Skip(1))
            if (CompilePoints(set.Points).Length * (set.Count - 1) > CompilePoints(sharedPoints.Points).Length * (sharedPoints.Count - 1)) sharedPoints = set;

        var tuples = new ByteWriter();
        var data = new ByteWriter().Bytes(CompilePoints(sharedPoints.Points));
        foreach (var (variation, points) in used)
        {
            var flags = 0;
            var coord = Peak(axisTags, variation);
            var tuple = new ByteWriter();
            if (sharedIndices.TryGetValue(Convert.ToHexString(coord), out var index))
            {
                flags = index;
            }
            else
            {
                flags = EmbeddedPeakTuple;
                tuple.Bytes(coord);
            }
            if (Intermediate(axisTags, variation) is { } intermediate)
            {
                flags |= IntermediateRegion;
                tuple.Bytes(intermediate);
            }
            var aux = new ByteWriter();
            if (!points.AsSpan().SequenceEqual(sharedPoints.Points))
            {
                flags |= PrivatePointNumbers;
                aux.Bytes(CompilePoints(points));
            }
            var moved = variation.Deltas.Where(d => d is not null).Select(d => d!.Value).ToList();
            CompileDeltas([.. moved.Select(d => d.X)], aux);
            CompileDeltas([.. moved.Select(d => d.Y)], aux);
            tuples.U16(aux.Length).U16(flags).Bytes(tuple.ToArray());
            data.Bytes(aux.ToArray());
        }

        var offsetToData = 4 + tuples.Length;
        var glyph = new ByteWriter().U16(used.Count | TuplesSharePointNumbers).U16(offsetToData).Bytes(tuples.ToArray()).Bytes(data.ToArray());
        if ((offsetToData + data.Length) % 2 != 0) glyph.U8(0);
        return glyph.ToArray();
    }

    private static byte[] Peak(IReadOnlyList<string> axisTags, TupleVariation variation)
    {
        var coord = new ByteWriter();
        foreach (var axis in axisTags) coord.I16(variation.Axes.TryGetValue(axis, out var region) ? F2Dot14(region.Peak) : 0);
        return coord.ToArray();
    }

    /// <summary>The start and end of each axis, when any differs from what the peak implies (<c>compileIntermediateCoord</c>).</summary>
    private static byte[]? Intermediate(IReadOnlyList<string> axisTags, TupleVariation variation)
    {
        var regions = axisTags.Select(a => variation.Axes.TryGetValue(a, out var r) ? r : (0.0, 0.0, 0.0)).ToList();
        if (regions.All(r => r.Item1 == Math.Min(r.Item2, 0) && r.Item3 == Math.Max(r.Item2, 0))) return null;
        var coords = new ByteWriter();
        foreach (var region in regions) coords.I16(F2Dot14(region.Item1));
        foreach (var region in regions) coords.I16(F2Dot14(region.Item3));
        return coords.ToArray();
    }

    private static int F2Dot14(double value) => (int)Math.Floor(value * 16384 + 0.5);

    /// <summary>Point numbers in runs of byte or word differences, or a single zero for all points (<c>compilePoints</c>).</summary>
    private static byte[] CompilePoints(int[] points)
    {
        if (points.Length == 0) return [0];
        var result = new List<byte>();
        if (points.Length < 0x80) result.Add((byte)points.Length);
        else result.AddRange([(byte)((points.Length >> 8) | 0x80), (byte)points.Length]);
        var pos = 0;
        var last = 0;
        while (pos < points.Length)
        {
            var run = 0;
            var header = result.Count;
            result.Add(0);
            bool? bytes = null;
            while (pos < points.Length && run <= 127)
            {
                var delta = points[pos] - last;
                bytes ??= delta is >= 0 and <= 0xFF;
                if (bytes == true && delta is > 0xFF or < 0) break;
                if (bytes == true) result.Add((byte)delta);
                else result.AddRange([(byte)(delta >> 8), (byte)delta]);
                last = points[pos];
                pos++;
                run++;
            }
            result[header] = (byte)((run - 1) | (bytes == true ? 0 : 0x80));
        }
        return [.. result];
    }

    /// <summary>Deltas in runs, as <c>compileDeltaValues_</c> with <c>optimizeSize</c>.</summary>
    private static void CompileDeltas(int[] deltas, ByteWriter output)
    {
        var pos = 0;
        while (pos < deltas.Length)
        {
            var value = deltas[pos];
            if (value == 0)
            {
                var end = pos;
                while (end < deltas.Length && deltas[end] == 0) end++;
                for (var run = end - pos; run > 0; run -= 64) output.U8(0x80 | (Math.Min(run, 64) - 1));
                pos = end;
            }
            else if (value is >= -128 and <= 127)
            {
                var end = pos;
                while (end < deltas.Length && deltas[end] is >= -128 and <= 127 && !(deltas[end] == 0 && end + 1 < deltas.Length && deltas[end + 1] == 0)) end++;
                Run(deltas, pos, end, 0x00, 1, output);
                pos = end;
            }
            else if (value is >= -32768 and <= 32767)
            {
                var end = pos;
                while (end < deltas.Length)
                {
                    var v = deltas[end];
                    if (v == 0) break;
                    if (v is >= -128 and <= 127 && end + 1 < deltas.Length && deltas[end + 1] is >= -128 and <= 127) break;
                    if (v is < -32768 or > 32767) break;
                    end++;
                }
                Run(deltas, pos, end, 0x40, 2, output);
                pos = end;
            }
            else
            {
                var end = pos;
                while (end < deltas.Length && deltas[end] is < -32768 or > 32767) end++;
                Run(deltas, pos, end, 0xC0, 4, output);
                pos = end;
            }
        }
    }

    private static void Run(int[] deltas, int start, int end, int flag, int size, ByteWriter output)
    {
        for (var at = start; at < end; at += 64)
        {
            var count = Math.Min(64, end - at);
            output.U8(flag | (count - 1));
            for (var i = at; i < at + count; i++)
            {
                if (size == 1) output.U8(deltas[i] & 0xFF);
                else if (size == 2) output.I16(deltas[i]);
                else output.I32(deltas[i]);
            }
        }
    }

    private sealed class ByteOrder : IComparer<byte[]>
    {
        public static readonly ByteOrder Instance = new();

        public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y);
    }
}
