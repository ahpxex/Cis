using Cis.Graphics;

namespace Cis.Text;

/// <summary>
/// The <c>fvar</c> and <c>avar</c> tables: a variable font's axes, and the mapping from user-space values to the
/// normalized coordinates (-1 to 1, default at 0) that every variation table is keyed by.
/// </summary>
internal sealed class VariationAxes
{
    /// <summary>
    /// The most axes a font may have. Real fonts have a handful (parametric ones a dozen or two); every variation
    /// lookup costs time per axis, so the count is bounded rather than taken from the data.
    /// </summary>
    public const int MaxAxes = 128;

    private readonly uint[] _tags;
    private readonly float[] _minimum;
    private readonly float[] _default;
    private readonly float[] _maximum;
    /// <summary>Per axis, the avar segment map as (from, to) pairs; null when the axis is not remapped.</summary>
    private readonly float[]?[] _segments;

    private VariationAxes(uint[] tags, float[] minimum, float[] defaults, float[] maximum, float[]?[] segments)
    {
        _tags = tags;
        _minimum = minimum;
        _default = defaults;
        _maximum = maximum;
        _segments = segments;
    }

    public int AxisCount => _tags.Length;

    /// <summary>Reads the axes; <paramref name="axes"/> is null for a static font.</summary>
    public static IReadOnlyList<VariationAxis> Read(FontBytes fvar, FontBytes avar, NameTable names, out VariationAxes? axes)
    {
        axes = null;
        if (fvar.IsEmpty) return [];
        if (fvar.Length < 16 || fvar.U16(0) != 1) InvalidFontException.Throw("The fvar table is malformed.");
        long arrayOffset = fvar.U16(4);
        var count = fvar.U16(8);
        var size = fvar.U16(10);
        if (count == 0) return [];
        if (count > MaxAxes) InvalidFontException.Throw($"The font has {count} variation axes; at most {MaxAxes} are supported.");
        if (size < 20) InvalidFontException.Throw("The fvar axis records are too short.");
        fvar.CheckArray(arrayOffset, count, size, "fvar axis list");

        var tags = new uint[count];
        var minimum = new float[count];
        var defaults = new float[count];
        var maximum = new float[count];
        var list = new VariationAxis[count];
        for (var i = 0; i < count; i++)
        {
            var record = arrayOffset + ((long)size * i);
            tags[i] = fvar.U32(record);
            defaults[i] = fvar.Fixed(record + 8);
            // Out-of-order limits are malformed; clamp them around the default instead of rejecting the font.
            minimum[i] = MathF.Min(fvar.Fixed(record + 4), defaults[i]);
            maximum[i] = MathF.Max(fvar.Fixed(record + 12), defaults[i]);
            var hidden = (fvar.U16(record + 16) & 1) != 0;
            var tag = Tags.ToString(tags[i]);
            list[i] = new VariationAxis(tag, names.Get(fvar.U16(record + 18)) ?? tag, minimum[i], defaults[i], maximum[i], hidden);
        }

        axes = new VariationAxes(tags, minimum, defaults, maximum, ReadSegmentMaps(avar, count));
        return list;
    }

    /// <summary>
    /// Reads the named instances of a font whose axes <see cref="Read"/> accepted. Instances only describe styles, so
    /// a list that does not fit its table is ignored rather than rejecting the font.
    /// </summary>
    public static NamedInstance[] ReadInstances(FontBytes fvar, NameTable names)
    {
        if (fvar.Length < 16 || fvar.U16(0) != 1) return [];
        long arrayOffset = fvar.U16(4);
        int axisCount = fvar.U16(8), axisSize = fvar.U16(10), count = fvar.U16(12), size = fvar.U16(14);
        if (axisCount is 0 or > MaxAxes || axisSize < 20 || count == 0 || size < 4 + (4 * axisCount)) return [];
        var instances = arrayOffset + ((long)axisCount * axisSize);
        if (!fvar.Contains(arrayOffset, (long)axisCount * axisSize) || !fvar.Contains(instances, (long)count * size)) return [];

        var tags = new string[axisCount];
        for (var axis = 0; axis < axisCount; axis++) tags[axis] = Tags.ToString(fvar.U32(arrayOffset + ((long)axisSize * axis)));
        // The PostScript name ID follows the coordinates only in records long enough for it; 0xFFFF means none.
        var hasPostScriptName = size >= 6 + (4 * axisCount);
        var nameIds = new int[2 * count];
        for (var i = 0; i < count; i++)
        {
            var record = instances + ((long)size * i);
            nameIds[2 * i] = fvar.U16(record);
            nameIds[(2 * i) + 1] = hasPostScriptName ? fvar.U16(record + 4 + (4L * axisCount)) : 0xFFFF;
        }
        var decoded = new string?[nameIds.Length];
        names.Get(nameIds, decoded);

        var list = new NamedInstance[count];
        for (var i = 0; i < count; i++)
        {
            var record = instances + ((long)size * i);
            var variations = new FontVariation[axisCount];
            for (var axis = 0; axis < axisCount; axis++) variations[axis] = new FontVariation(tags[axis], fvar.Fixed(record + 4 + (4L * axis)));
            var postScriptName = nameIds[(2 * i) + 1] == 0xFFFF ? null : decoded[(2 * i) + 1];
            list[i] = new NamedInstance(decoded[2 * i] ?? "", postScriptName, variations);
        }
        return list;
    }

    /// <summary>
    /// Normalizes user-space values: each axis is clamped to its range, scaled to -1..1 around the default, remapped
    /// through avar and rounded to the 2.14 precision the variation tables use. Unknown tags are ignored; for a tag
    /// given twice, the last value wins.
    /// </summary>
    public float[] Normalize(ReadOnlySpan<FontVariation> variations)
    {
        var coordinates = new float[AxisCount];
        foreach (var variation in variations)
        {
            if (variation.Tag is not { Length: 4 } || !float.IsFinite(variation.Value)) continue;
            var tag = Tags.Make(variation.Tag);
            for (var axis = 0; axis < AxisCount; axis++)
            {
                if (_tags[axis] == tag) coordinates[axis] = NormalizeAxis(axis, variation.Value);
            }
        }
        return coordinates;
    }

    private float NormalizeAxis(int axis, float value)
    {
        value = Math.Clamp(value, _minimum[axis], _maximum[axis]);
        var normalized = value < _default[axis]
            ? (_default[axis] == _minimum[axis] ? 0 : (value - _default[axis]) / (_default[axis] - _minimum[axis]))
            : (_maximum[axis] == _default[axis] ? 0 : (value - _default[axis]) / (_maximum[axis] - _default[axis]));
        normalized = ToF2Dot14(normalized);
        if (_segments[axis] is { } map) normalized = ToF2Dot14(MapSegments(map, normalized));
        return normalized;
    }

    private static float ToF2Dot14(float value) => MathF.Round(value * 16384) / 16384;

    private static float MapSegments(float[] map, float value)
    {
        // Pairs are sorted by their from-coordinate; values between two pairs interpolate.
        var pairs = map.Length / 2;
        if (value <= map[0]) return map[1] + (value - map[0]);
        for (var i = 1; i < pairs; i++)
        {
            float fromLow = map[2 * (i - 1)], toLow = map[(2 * (i - 1)) + 1];
            float fromHigh = map[2 * i], toHigh = map[(2 * i) + 1];
            if (value > fromHigh) continue;
            return fromHigh == fromLow ? toHigh : toLow + ((value - fromLow) * (toHigh - toLow) / (fromHigh - fromLow));
        }
        return map[^1] + (value - map[^2]);
    }

    private static float[]?[] ReadSegmentMaps(FontBytes avar, int axisCount)
    {
        var maps = new float[]?[axisCount];
        if (avar.IsEmpty) return maps;
        if (avar.Length < 8 || avar.U16(0) is not (1 or 2)) InvalidFontException.Throw("The avar table is malformed.");
        if (avar.U16(6) != axisCount) InvalidFontException.Throw("The avar table has a different number of axes than fvar.");
        long at = 8;
        for (var axis = 0; axis < axisCount; axis++)
        {
            var count = avar.U16(at);
            avar.CheckArray(at + 2, count, 4, "avar segment map");
            var map = new float[2 * count];
            for (var i = 0; i < count; i++)
            {
                map[2 * i] = avar.F2Dot14(at + 2 + (4L * i));
                map[(2 * i) + 1] = avar.F2Dot14(at + 4 + (4L * i));
            }
            at += 2 + (4L * count);
            // A map must at least pin -1, 0 and 1 and be sorted; anything else is ignored, as the spec directs.
            var valid = count >= 3;
            for (var i = 1; valid && i < count; i++) valid = map[2 * i] >= map[2 * (i - 1)];
            if (valid) maps[axis] = map;
        }
        return maps;
    }

    /// <summary>
    /// The scalar of a variation region along one axis at <paramref name="coordinate"/>: how much of its deltas apply, from 0 to 1.
    /// </summary>
    /// <param name="peak">The region's peak coordinate on the axis.</param>
    /// <param name="start">The region's start on the axis.</param>
    /// <param name="end">The region's end on the axis.</param>
    public static float AxisScalar(float coordinate, float start, float peak, float end)
    {
        // Malformed or axis-ignoring ranges contribute nothing (a factor of 1), as the spec directs.
        if (peak == 0 || start > peak || peak > end || (start < 0 && end > 0)) return 1;
        if (coordinate == peak) return 1;
        if (coordinate <= start || coordinate >= end) return 0;
        return coordinate < peak ? (coordinate - start) / (peak - start) : (end - coordinate) / (end - peak);
    }
}

/// <summary>
/// An item variation store (in HVAR, MVAR, COLR and CFF2): sets of deltas addressed by an outer and inner index, each
/// delta weighted by the scalar of its region.
/// </summary>
internal sealed class ItemVariationStore
{
    private readonly FontBytes _store;
    private readonly int _regionCount;
    private readonly int _axisCount;
    private readonly long _regionList;
    private readonly int _dataCount;
    private readonly int[][] _regionIndices;

    public ItemVariationStore(FontBytes store, int axisCount)
    {
        _store = store;
        if (store.U16(0) != 1) InvalidFontException.Throw("An item variation store has an unknown format.");
        _regionList = store.U32(2);
        _dataCount = store.U16(6);
        store.CheckArray(8, _dataCount, 4, "item variation data list");
        _axisCount = store.U16(_regionList);
        if (_axisCount != axisCount) InvalidFontException.Throw("An item variation store has a different number of axes than fvar.");
        _regionCount = store.U16(_regionList + 2);
        store.CheckArray(_regionList + 4, _regionCount, 6L * _axisCount, "variation region list");
        _regionIndices = new int[_dataCount][];
        // Entries may share one data set; check each set once, so the work stays proportional to the table's size.
        var checkedSets = new Dictionary<uint, int[]>();
        for (var i = 0; i < _dataCount; i++)
        {
            _regionIndices[i] = [];
            var data = store.U32(8 + (4L * i));
            if (data == 0) continue;
            if (checkedSets.TryGetValue(data, out var known))
            {
                _regionIndices[i] = known;
                continue;
            }
            var items = store.U16(data);
            var wordCount = store.U16(data + 2);
            var regions = store.U16(data + 4);
            store.CheckArray(data + 6, regions, 2, "item variation data region indices");
            var indices = _regionIndices[i] = checkedSets[data] = new int[regions];
            for (var r = 0; r < regions; r++)
            {
                indices[r] = store.U16(data + 6 + (2L * r));
                if (indices[r] >= _regionCount) InvalidFontException.Throw("Item variation data uses a region that does not exist.");
            }
            var longWords = (wordCount & 0x8000) != 0;
            var words = wordCount & 0x7FFF;
            if (words > regions) InvalidFontException.Throw("Item variation data has more word deltas than regions.");
            store.CheckArray(data + 6 + (2L * regions), items, RowSize(longWords, words, regions), "item variation delta sets");
        }
    }

    /// <summary>The number of item variation data sets (the outer index range).</summary>
    public int DataCount => _dataCount;

    /// <summary>The regions item variation data set <paramref name="outer"/> has deltas for, in order.</summary>
    public ReadOnlySpan<int> RegionIndices(int outer) => _regionIndices[outer];

    /// <summary>Computes every region's scalar at <paramref name="coordinates"/>, for <see cref="GetDelta"/>.</summary>
    public float[] RegionScalars(ReadOnlySpan<float> coordinates)
    {
        var scalars = new float[_regionCount];
        for (var r = 0; r < _regionCount; r++)
        {
            var scalar = 1f;
            for (var axis = 0; axis < _axisCount && scalar != 0; axis++)
            {
                var record = _regionList + 4 + (6L * ((r * (long)_axisCount) + axis));
                scalar *= VariationAxes.AxisScalar(coordinates[axis], _store.F2Dot14(record), _store.F2Dot14(record + 2), _store.F2Dot14(record + 4));
            }
            scalars[r] = scalar;
        }
        return scalars;
    }

    /// <summary>
    /// The interpolated delta of item (<paramref name="outer"/>, <paramref name="inner"/>); 0 for an index that does
    /// not exist, or the 0xFFFF/0xFFFF "no variation" index.
    /// </summary>
    public float GetDelta(int outer, int inner, ReadOnlySpan<float> scalars)
    {
        if (outer >= _dataCount) return 0;
        var data = _store.U32(8 + (4L * outer));
        if (data == 0 || inner >= _store.U16(data)) return 0;
        var wordCount = _store.U16(data + 2);
        var regions = _store.U16(data + 4);
        var longWords = (wordCount & 0x8000) != 0;
        var words = wordCount & 0x7FFF;
        var at = data + 6 + (2L * regions) + (RowSize(longWords, words, regions) * inner);
        var delta = 0f;
        for (var r = 0; r < regions; r++)
        {
            var scalar = scalars[_store.U16(data + 6 + (2L * r))];
            int value;
            if (r < words)
            {
                value = longWords ? _store.I32(at) : _store.I16(at);
                at += longWords ? 4 : 2;
            }
            else
            {
                value = longWords ? _store.I16(at) : _store.I8(at);
                at += longWords ? 2 : 1;
            }
            if (scalar != 0) delta += scalar * value;
        }
        return delta;
    }

    private static long RowSize(bool longWords, int words, int regions) =>
        longWords ? (4L * words) + (2L * (regions - words)) : (2L * words) + (regions - words);
}

/// <summary>A delta-set index map (HVAR, COLR): maps an item such as a glyph to an outer and inner index.</summary>
internal readonly struct DeltaSetIndexMap
{
    private readonly FontBytes _map;
    private readonly long _count;
    private readonly int _entrySize;
    private readonly int _innerBits;
    private readonly long _data;

    public DeltaSetIndexMap(FontBytes table, long offset)
    {
        var format = table.U8(offset);
        var entryFormat = table.U8(offset + 1);
        if (format > 1) InvalidFontException.Throw("A delta-set index map has an unknown format.");
        _count = format == 0 ? table.U16(offset + 2) : table.U32(offset + 2);
        _data = offset + (format == 0 ? 4 : 6);
        _entrySize = ((entryFormat >> 4) & 3) + 1;
        _innerBits = (entryFormat & 0xF) + 1;
        table.CheckArray(_data, _count, _entrySize, "delta-set index map");
        _map = table;
    }

    public bool IsEmpty => _map.IsEmpty;

    /// <summary>Maps <paramref name="index"/>; indices past the end use the last entry.</summary>
    public (int Outer, int Inner) Map(long index)
    {
        if (_count == 0) return (0, (int)index);
        var at = _data + (_entrySize * Math.Min(index, _count - 1));
        uint entry = 0;
        for (var i = 0; i < _entrySize; i++) entry = (entry << 8) | _map.U8(at + i);
        return ((int)(entry >> _innerBits), (int)(entry & ((1u << _innerBits) - 1)));
    }
}

/// <summary>The <c>HVAR</c> table: deltas for advance widths of a variable font.</summary>
internal sealed class HorizontalVariations
{
    private readonly DeltaSetIndexMap _advances;

    public HorizontalVariations(FontBytes hvar, int axisCount)
    {
        if (hvar.Length < 20 || hvar.U16(0) != 1) InvalidFontException.Throw("The HVAR table is malformed.");
        Store = new ItemVariationStore(hvar.Slice(hvar.U32(4)), axisCount);
        var map = hvar.U32(8);
        if (map != 0) _advances = new DeltaSetIndexMap(hvar, map);
    }

    public ItemVariationStore Store { get; }

    public float AdvanceDelta(int glyph, ReadOnlySpan<float> scalars)
    {
        var (outer, inner) = _advances.IsEmpty ? (0, glyph) : _advances.Map(glyph);
        return Store.GetDelta(outer, inner, scalars);
    }
}

/// <summary>The <c>MVAR</c> table: deltas for the face's metrics (ascent, x-height, underline, …).</summary>
internal sealed class MetricVariations
{
    private readonly FontBytes _mvar;
    private readonly int _count;
    private readonly int _recordSize;

    public MetricVariations(FontBytes mvar, int axisCount)
    {
        if (mvar.Length < 12 || mvar.U16(0) != 1) InvalidFontException.Throw("The MVAR table is malformed.");
        _recordSize = mvar.U16(6);
        _count = mvar.U16(8);
        if (_count > 0 && _recordSize < 8) InvalidFontException.Throw("The MVAR value records are too short.");
        mvar.CheckArray(12, _count, _recordSize, "MVAR value records");
        var store = mvar.U16(10);
        Store = store == 0 ? null : new ItemVariationStore(mvar.Slice(store), axisCount);
        _mvar = mvar;
    }

    public ItemVariationStore? Store { get; }

    public float Delta(string tag, ReadOnlySpan<float> scalars)
    {
        if (Store is null) return 0;
        var wanted = Tags.Make(tag);
        for (var i = 0; i < _count; i++)
        {
            var record = 12 + ((long)_recordSize * i);
            if (_mvar.U32(record) == wanted) return Store.GetDelta(_mvar.U16(record + 4), _mvar.U16(record + 6), scalars);
        }
        return 0;
    }
}
