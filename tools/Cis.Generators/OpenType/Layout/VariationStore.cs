namespace Cis.Generators.OpenType.Layout;

/// <summary>One axis of a region: where its influence starts, peaks and ends, in normalized coordinates.</summary>
internal readonly record struct RegionAxis(double Start, double Peak, double End);

/// <summary>
/// An item variation store (<c>VarStore</c>), as fontTools 4.63's <c>varLib.builder.buildVarStore</c> builds it from
/// regions and delta sets and <c>otData.py</c> writes it: the region list, then each <see cref="VariationData"/>.
/// </summary>
/// <param name="axisTags">The font's axes, in order: each region gives every one of them (0, 0, 0 for an axis it leaves
/// out, as <c>buildVarRegion</c>).</param>
/// <param name="regions">The regions, each the axes it spans by tag.</param>
/// <param name="data">The delta sets, each over some of the regions.</param>
internal sealed class VariationStore(
    IReadOnlyList<string> axisTags,
    IReadOnlyList<IReadOnlyDictionary<string, RegionAxis>> regions,
    IReadOnlyList<VariationData> data) : LayoutTable
{
    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        writer.U16(1);
        new RegionList(axisTags, regions).Write(writer.Offset("VarRegionList", 4), glyphs);
        writer.U16(data.Count);
        writer.Tables("VarData", data, glyphs, 4);
    }

    /// <summary>The store compiled as a table of its own, as CFF2 holds it.</summary>
    public byte[] Compile() => Compile(new GlyphMap([]));

    private sealed class RegionList(IReadOnlyList<string> axisTags, IReadOnlyList<IReadOnlyDictionary<string, RegionAxis>> regions) : LayoutTable
    {
        public override void Write(TableWriter writer, GlyphMap glyphs)
        {
            writer.U16(axisTags.Count);
            writer.U16(regions.Count);
            foreach (var region in regions)
            {
                foreach (var key in region.Keys)
                    if (!axisTags.Contains(key)) throw new GeneratorException($"a region spans axis '{key}', which the font does not have");
                foreach (var tag in axisTags)
                {
                    var axis = region.TryGetValue(tag, out var spanned) ? spanned : default;
                    writer.U16(F2Dot14(axis.Start));
                    writer.U16(F2Dot14(axis.Peak));
                    writer.U16(F2Dot14(axis.End));
                }
            }
        }

        private static int F2Dot14(double value)
        {
            if (value is < -2 or >= 2) throw new GeneratorException($"{value} does not fit F2Dot14");
            return (int)Math.Floor(value * 16384 + 0.5) & 0xFFFF;
        }
    }
}

/// <summary>
/// The delta sets over some of a store's regions (<c>VarData</c>), as <c>buildVarData(..., optimize=False)</c>: the
/// regions in the order given, and the columns as narrow as their widest delta allows (<c>calculateNumShorts</c>), the
/// wide ones first in the row only as far as the last wide column reaches.
/// </summary>
internal sealed class VariationData(IReadOnlyList<int> regionIndices, IReadOnlyList<IReadOnlyList<int>> items) : LayoutTable
{
    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        var regionCount = regionIndices.Count;
        foreach (var item in items)
            if (item.Count != regionCount) throw new GeneratorException($"a delta set has {item.Count} deltas for {regionCount} regions");

        var byteLengths = new int[regionCount];
        foreach (var item in items)
            for (var i = 0; i < regionCount; i++) byteLengths[i] = Math.Max(byteLengths[i], ByteLength(item[i]));
        var longWords = byteLengths.Any(b => b > 2);
        var wordCount = LastIndex(byteLengths, longWords ? 2 : 1) + 1;

        writer.U16(items.Count);
        writer.U16(wordCount | (longWords ? 0x8000 : 0));
        writer.U16(regionCount);
        writer.U16Array(regionIndices);
        var wide = Math.Min(regionCount, wordCount);
        foreach (var item in items)
        {
            writer.Bytes(Pack(item.Take(wide), longWords ? 4 : 2));
            writer.Bytes(Pack(item.Skip(wide), longWords ? 2 : 1));
        }
    }

    /// <summary>The bytes a delta takes: 0 for 0, 1 for -128 to 127, 2 for -32768 to 32767, then 3 and 4.</summary>
    private static int ByteLength(int delta)
    {
        if (delta == 0) return 0;
        var bits = 32 - int.LeadingZeroCount(delta < 0 ? ~delta : delta);
        return (bits + 8) >> 3;
    }

    private static int LastIndex(int[] byteLengths, int widerThan)
    {
        for (var i = byteLengths.Length - 1; i >= 0; i--)
            if (byteLengths[i] > widerThan) return i;
        return -1;
    }

    private static byte[] Pack(IEnumerable<int> values, int size)
    {
        var list = values.ToList();
        var bytes = new byte[list.Count * size];
        for (var i = 0; i < list.Count; i++)
        {
            var value = list[i];
            var min = -(1L << ((size * 8) - 1));
            if (value < min || value > -min - 1) throw new GeneratorException($"delta {value} does not fit {size} bytes");
            for (var b = 0; b < size; b++) bytes[(i * size) + b] = (byte)(value >> (8 * (size - 1 - b)));
        }
        return bytes;
    }
}

/// <summary>
/// A map from items to (outer, inner) variation indices (<c>DeltaSetIndexMap</c>), as fontTools' <c>preWrite</c> and
/// <c>getEntryFormat</c>: format 1 only when there are more than 65535 entries; each entry as narrow as the widest
/// inner index and the outer indices allow.
/// </summary>
/// <param name="mapping">Each item's index, outer in the high 16 bits and inner in the low.</param>
internal sealed class DeltaSetIndexMap(IReadOnlyList<long> mapping) : LayoutTable
{
    /// <summary>
    /// The map <c>buildDeltaSetIndexMap</c> builds for <paramref name="indices"/>, or null when it is the identity (every
    /// item its own index), which it leaves out.
    /// </summary>
    public static DeltaSetIndexMap? Build(IReadOnlyList<long> indices) =>
        indices.Select((index, i) => index == i).All(same => same) ? null : new DeltaSetIndexMap(indices);

    public override void Write(TableWriter writer, GlyphMap glyphs)
    {
        var format = mapping.Count > 0xFFFF ? 1 : 0;
        var entryFormat = EntryFormat();
        writer.U8(format);
        writer.U8(entryFormat);
        if (format == 1) writer.U32(mapping.Count);
        else writer.U16(mapping.Count);

        var innerBits = 1 + (entryFormat & 0xF);
        var innerMask = (1L << innerBits) - 1;
        var outerShift = 16 - innerBits;
        var entrySize = 1 + ((entryFormat & 0x30) >> 4);
        var bytes = new byte[mapping.Count * entrySize];
        for (var i = 0; i < mapping.Count; i++)
        {
            var value = ((mapping[i] & 0xFFFF0000) >> outerShift) | (mapping[i] & innerMask);
            for (var b = 0; b < entrySize; b++) bytes[(i * entrySize) + b] = (byte)(value >> (8 * (entrySize - 1 - b)));
        }
        writer.Bytes(bytes);
    }

    private int EntryFormat()
    {
        var ored = 0L;
        foreach (var index in mapping)
        {
            if (index is < 0 or > uint.MaxValue) throw new GeneratorException($"variation index {index} out of range");
            ored |= index;
        }
        var innerBits = Math.Max(64 - (int)long.LeadingZeroCount(ored & 0xFFFF), 1);
        ored = (ored >> (16 - innerBits)) | (ored & ((1L << innerBits) - 1));
        var entrySize = ored switch
        {
            <= 0xFF => 1,
            <= 0xFFFF => 2,
            <= 0xFFFFFF => 3,
            _ => 4,
        };
        return ((entrySize - 1) << 4) | (innerBits - 1);
    }
}
