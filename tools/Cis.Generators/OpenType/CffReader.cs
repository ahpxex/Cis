using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Cis.Generators.OpenType.Layout;

namespace Cis.Generators.OpenType;

/// <summary>
/// Reads back what the generators make again from committed CFF fonts: INDEXes, DICTs (their operands typed as
/// fontTools' <c>cffLib</c> types them, so that <see cref="CffDict"/> writes them as fontTools would after reading
/// them), and a whole CFF2 table, its charstrings and subroutines kept as bytecode.
/// </summary>
internal static class CffReader
{
    /// <summary>An INDEX at <paramref name="at"/>: its items, and where it ends.</summary>
    public static (List<byte[]> Items, int End) Index(byte[] data, int at, bool cff2)
    {
        int count;
        if (cff2)
        {
            count = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at)));
            at += 4;
        }
        else
        {
            count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
            at += 2;
        }
        if (count == 0) return ([], at);
        var size = data[at++];
        int Offset(int i)
        {
            var value = 0;
            for (var b = 0; b < size; b++) value = value << 8 | data[at + i * size + b];
            return value;
        }
        var start = at + (count + 1) * size - 1;
        var items = new List<byte[]>();
        for (var i = 0; i < count; i++) items.Add(data[(start + Offset(i))..(start + Offset(i + 1))]);
        return (items, start + Offset(count));
    }

    /// <summary>A DICT's entries in order: each operator's opcode and its operands (<see cref="int"/> or <see cref="double"/>).</summary>
    public static List<(byte[] Opcode, List<object> Operands)> Entries(ReadOnlySpan<byte> data)
    {
        var entries = new List<(byte[], List<object>)>();
        var operands = new List<object>();
        var i = 0;
        while (i < data.Length)
        {
            var b0 = data[i++];
            if (b0 is <= 27 or 31)
            {
                byte[] opcode = b0 == 12 ? [12, data[i++]] : [b0];
                if (b0 == 23) throw new GeneratorException("a blend in a DICT, which isn't read back");
                entries.Add((opcode, operands));
                operands = [];
            }
            else if (b0 == 28)
            {
                operands.Add((int)BinaryPrimitives.ReadInt16BigEndian(data[i..]));
                i += 2;
            }
            else if (b0 == 29)
            {
                operands.Add(BinaryPrimitives.ReadInt32BigEndian(data[i..]));
                i += 4;
            }
            else if (b0 == 30)
            {
                var text = new StringBuilder();
                var done = false;
                while (!done)
                {
                    var b = data[i++];
                    foreach (var nibble in new[] { b >> 4, b & 0xF })
                    {
                        if (nibble == 0xF)
                        {
                            done = true;
                            break;
                        }
                        text.Append(nibble switch
                        {
                            <= 9 => ((char)('0' + nibble)).ToString(),
                            0xA => ".",
                            0xB => "E",
                            0xC => "E-",
                            0xE => "-",
                            _ => throw new GeneratorException("a reserved nibble in a CFF real"),
                        });
                    }
                }
                operands.Add(double.Parse(text.ToString(), CultureInfo.InvariantCulture));
            }
            else if (b0 <= 246)
            {
                operands.Add(b0 - 139);
            }
            else if (b0 <= 250)
            {
                operands.Add((b0 - 247) * 256 + data[i++] + 108);
            }
            else if (b0 <= 254)
            {
                operands.Add(-(b0 - 251) * 256 - data[i++] - 108);
            }
            else
            {
                throw new GeneratorException("a reserved byte in a DICT");
            }
        }
        if (operands.Count > 0) throw new GeneratorException("operands after a DICT's last operator");
        return entries;
    }

    /// <summary>
    /// A DICT's values by the names of <paramref name="operators"/>, typed as fontTools reads them: a number, an array,
    /// a delta list summed back to the values, a pair.
    /// </summary>
    public static Dictionary<string, object> Values(ReadOnlySpan<byte> data, IReadOnlyList<CffOperator> operators)
    {
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (opcode, operands) in Entries(data))
        {
            var op = operators.FirstOrDefault(o => o.Opcode.AsSpan().SequenceEqual(opcode))
                ?? throw new GeneratorException($"DICT operator {Convert.ToHexString(opcode)} isn't read back");
            values[op.Name] = op.Argument switch
            {
                CffArgument.Number => operands.Single(),
                CffArgument.Array => operands.ToArray(),
                CffArgument.Delta => Summed(operands),
                CffArgument.NumberPair => operands.Select(o => (int)o).ToArray(),
                _ => throw new GeneratorException($"DICT operator {op.Name} isn't read back"),
            };
        }
        return values;
    }

    private static object[] Summed(List<object> deltas)
    {
        var values = new object[deltas.Count];
        object last = 0;
        for (var i = 0; i < deltas.Count; i++)
        {
            last = (last, deltas[i]) switch
            {
                (int a, int b) => (object)(a + b),
                _ => Convert.ToDouble(last, CultureInfo.InvariantCulture) + Convert.ToDouble(deltas[i], CultureInfo.InvariantCulture),
            };
            values[i] = last;
        }
        return values;
    }

    /// <summary>
    /// The offset an operator of a CFF table's (first) top DICT holds, read from its header, name and top DICT INDEXes;
    /// null when the DICT doesn't have it.
    /// </summary>
    public static int? TopDictOffset(byte[] cff, string name)
    {
        var (_, nameEnd) = Index(cff, cff[2], cff2: false);
        var (tops, _) = Index(cff, nameEnd, cff2: false);
        var op = CffDict.Top.Single(o => o.Name == name);
        var entry = Entries(tops[0]).Where(e => e.Opcode.AsSpan().SequenceEqual(op.Opcode)).Select(e => e.Operands).SingleOrDefault();
        return entry is null ? null : (int)entry.Single();
    }

    /// <summary>A CFF2 table as a <see cref="CffTable"/> that compiles as fontTools compiles it after reading it.</summary>
    public static CffTable ReadCff2(byte[] cff)
    {
        if (cff[0] != 2) throw new GeneratorException($"CFF major version {cff[0]}, not 2");
        int headerSize = cff[2];
        int topSize = BinaryPrimitives.ReadUInt16BigEndian(cff.AsSpan(3));
        var top = Values(cff.AsSpan(headerSize, topSize), CffDict.Top2);
        var (globalSubrs, _) = Index(cff, headerSize + topSize, cff2: true);
        var (charStrings, _) = Index(cff, (int)top["CharStrings"], cff2: true);
        var (fontDicts, _) = Index(cff, (int)top["FDArray"], cff2: true);
        var privates = new List<CffPrivate>();
        foreach (var fontDict in fontDicts)
        {
            var pair = (int[])Values(fontDict, CffDict.FontDict2)["Private"];
            var values = Values(cff.AsSpan(pair[1], pair[0]), CffDict.Private2);
            List<CffCharString>? subrs = null;
            if (values.Remove("Subrs", out var subrsOffset))
                subrs = [.. Index(cff, pair[1] + (int)subrsOffset, cff2: true).Items.Select(CffCharString.Raw)];
            privates.Add(new CffPrivate { Values = values, Subrs = subrs });
        }
        (int?, IReadOnlyList<int>)? fdSelect = top.TryGetValue("FDSelect", out var fdSelectOffset)
            ? FdSelect(cff, (int)fdSelectOffset, charStrings.Count)
            : null;
        VariationStore? store = null;
        if (top.TryGetValue("VarStore", out var storeOffset))
        {
            var at = (int)storeOffset;
            var length = BinaryPrimitives.ReadUInt16BigEndian(cff.AsSpan(at));
            store = ReadVariationStore(cff[(at + 2)..(at + 2 + length)]);
        }
        foreach (var name in new[] { "FDSelect", "FDArray", "CharStrings", "VarStore" }) top.Remove(name);
        return new CffTable
        {
            IsCff2 = true,
            GlyphOrder = [.. Enumerable.Range(0, charStrings.Count).Select(i => $"glyph{i:00000}")],
            CharStrings = [.. charStrings.Select(CffCharString.Raw)],
            GlobalSubrs = [.. globalSubrs.Select(CffCharString.Raw)],
            Top = top,
            FontDicts = privates,
            FdSelect = fdSelect,
            VarStore = store,
        };
    }

    private static (int?, IReadOnlyList<int>) FdSelect(byte[] cff, int at, int glyphs)
    {
        var format = cff[at];
        var fds = new int[glyphs];
        switch (format)
        {
            case 0:
                for (var i = 0; i < glyphs; i++) fds[i] = cff[at + 1 + i];
                break;
            case 3 or 4:
                {
                    var wide = format == 4;
                    var ranges = wide ? (int)BinaryPrimitives.ReadUInt32BigEndian(cff.AsSpan(at + 1)) : BinaryPrimitives.ReadUInt16BigEndian(cff.AsSpan(at + 1));
                    var record = wide ? 6 : 3;
                    var first = at + 1 + (wide ? 4 : 2);
                    int Gid(int i) => wide ? (int)BinaryPrimitives.ReadUInt32BigEndian(cff.AsSpan(first + i * record)) : BinaryPrimitives.ReadUInt16BigEndian(cff.AsSpan(first + i * record));
                    int Fd(int i) => wide ? BinaryPrimitives.ReadUInt16BigEndian(cff.AsSpan(first + i * record + 4)) : cff[first + i * record + 2];
                    for (var r = 0; r < ranges; r++)
                    {
                        for (var g = Gid(r); g < Gid(r + 1); g++) fds[g] = Fd(r);
                    }
                    break;
                }
            default:
                throw new GeneratorException($"FDSelect format {format}");
        }
        return (format, fds);
    }

    /// <summary>An item variation store, to be written again by <see cref="VariationStore"/>.</summary>
    private static VariationStore ReadVariationStore(byte[] data)
    {
        if (BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan()) != 1) throw new GeneratorException("a variation store not in format 1");
        var regionList = data.AsSpan((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(2)));
        var axisCount = BinaryPrimitives.ReadUInt16BigEndian(regionList);
        var regionCount = BinaryPrimitives.ReadUInt16BigEndian(regionList[2..]);
        var axisTags = Enumerable.Range(0, axisCount).Select(i => $"a{i:000}").ToList();
        static double F2Dot14(ReadOnlySpan<byte> at) => BinaryPrimitives.ReadInt16BigEndian(at) / 16384.0;
        var regions = new List<IReadOnlyDictionary<string, RegionAxis>>();
        for (var r = 0; r < regionCount; r++)
        {
            var region = new Dictionary<string, RegionAxis>(StringComparer.Ordinal);
            for (var a = 0; a < axisCount; a++)
            {
                var at = regionList[(4 + (r * axisCount + a) * 6)..];
                region[axisTags[a]] = new RegionAxis(F2Dot14(at), F2Dot14(at[2..]), F2Dot14(at[4..]));
            }
            regions.Add(region);
        }
        var dataCount = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(6));
        var sets = new List<VariationData>();
        for (var d = 0; d < dataCount; d++)
        {
            var varData = data[(int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8 + d * 4))..];
            var itemCount = BinaryPrimitives.ReadUInt16BigEndian(varData);
            var wordCount = BinaryPrimitives.ReadUInt16BigEndian(varData.AsSpan(2));
            var regionIndexCount = BinaryPrimitives.ReadUInt16BigEndian(varData.AsSpan(4));
            var indices = Enumerable.Range(0, regionIndexCount).Select(i => (int)BinaryPrimitives.ReadUInt16BigEndian(varData.AsSpan(6 + i * 2))).ToList();
            var longWords = (wordCount & 0x8000) != 0;
            var wide = Math.Min(wordCount & 0x7FFF, regionIndexCount);
            var (bigSize, smallSize) = longWords ? (4, 2) : (2, 1);
            var rowSize = wide * bigSize + (regionIndexCount - wide) * smallSize;
            var items = new List<IReadOnlyList<int>>();
            for (var item = 0; item < itemCount; item++)
            {
                var row = varData.AsSpan(6 + regionIndexCount * 2 + item * rowSize);
                var deltas = new List<int>();
                for (var i = 0; i < regionIndexCount; i++)
                {
                    var (size, offset) = i < wide ? (bigSize, i * bigSize) : (smallSize, wide * bigSize + (i - wide) * smallSize);
                    deltas.Add(size switch
                    {
                        4 => BinaryPrimitives.ReadInt32BigEndian(row[offset..]),
                        2 => BinaryPrimitives.ReadInt16BigEndian(row[offset..]),
                        _ => (sbyte)row[offset],
                    });
                }
                items.Add(deltas);
            }
            sets.Add(new VariationData(indices, items));
        }
        return new VariationStore(axisTags, regions, sets);
    }
}
