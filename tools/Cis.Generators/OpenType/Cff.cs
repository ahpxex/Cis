using System.Text;
using Cis.Generators.OpenType.Layout;

namespace Cis.Generators.OpenType;

/// <summary>
/// A Type 2 charstring: a program of numbers (<see cref="int"/>, or <see cref="double"/> written as 16.16 fixed),
/// operator names, and after <c>hintmask</c> and <c>cntrmask</c> the mask's bytes; or bytecode taken as it is.
/// </summary>
internal sealed class CffCharString
{
    private static readonly Dictionary<string, byte[]> s_operators = new (string Name, byte[] Opcode)[]
    {
        ("hstem", new byte[] { 1 }), ("vstem", new byte[] { 3 }), ("vmoveto", new byte[] { 4 }),
        ("rlineto", new byte[] { 5 }), ("hlineto", new byte[] { 6 }), ("vlineto", new byte[] { 7 }),
        ("rrcurveto", new byte[] { 8 }), ("callsubr", new byte[] { 10 }), ("return", new byte[] { 11 }),
        ("endchar", new byte[] { 14 }), ("vsindex", new byte[] { 15 }), ("blend", new byte[] { 16 }),
        ("hstemhm", new byte[] { 18 }), ("hintmask", new byte[] { 19 }), ("cntrmask", new byte[] { 20 }),
        ("rmoveto", new byte[] { 21 }), ("hmoveto", new byte[] { 22 }), ("vstemhm", new byte[] { 23 }),
        ("rcurveline", new byte[] { 24 }), ("rlinecurve", new byte[] { 25 }), ("vvcurveto", new byte[] { 26 }),
        ("hhcurveto", new byte[] { 27 }), ("callgsubr", new byte[] { 29 }), ("vhcurveto", new byte[] { 30 }),
        ("hvcurveto", new byte[] { 31 }), ("ignore", new byte[] { 12, 0 }), ("and", new byte[] { 12, 3 }),
        ("or", new byte[] { 12, 4 }), ("not", new byte[] { 12, 5 }), ("store", new byte[] { 12, 8 }),
        ("abs", new byte[] { 12, 9 }), ("add", new byte[] { 12, 10 }), ("sub", new byte[] { 12, 11 }),
        ("div", new byte[] { 12, 12 }), ("load", new byte[] { 12, 13 }), ("neg", new byte[] { 12, 14 }),
        ("eq", new byte[] { 12, 15 }), ("drop", new byte[] { 12, 18 }), ("put", new byte[] { 12, 20 }),
        ("get", new byte[] { 12, 21 }), ("ifelse", new byte[] { 12, 22 }), ("random", new byte[] { 12, 23 }),
        ("mul", new byte[] { 12, 24 }), ("sqrt", new byte[] { 12, 26 }), ("dup", new byte[] { 12, 27 }),
        ("exch", new byte[] { 12, 28 }), ("index", new byte[] { 12, 29 }), ("roll", new byte[] { 12, 30 }),
        ("hflex", new byte[] { 12, 34 }), ("flex", new byte[] { 12, 35 }), ("hflex1", new byte[] { 12, 36 }),
        ("flex1", new byte[] { 12, 37 }),
    }.ToDictionary(o => o.Name, o => o.Opcode, StringComparer.Ordinal);

    private CffCharString(IReadOnlyList<object>? program, byte[]? bytecode)
    {
        Program = program;
        Bytecode = bytecode;
    }

    /// <summary>A charstring from its program.</summary>
    public static CffCharString Of(params object[] program) => new(program, null);

    /// <summary>A charstring from bytecode, written as it is (and not drawn).</summary>
    public static CffCharString Raw(byte[] bytecode) => new(null, bytecode);

    public IReadOnlyList<object>? Program { get; }

    public byte[]? Bytecode { get; }

    /// <summary>
    /// The bytecode, as <c>T2CharString.compile</c> makes it: in CFF2 a final <c>return</c> or <c>endchar</c> is
    /// dropped; in CFF the program must end with an operator.
    /// </summary>
    public byte[] Compile(bool cff2)
    {
        if (Bytecode is not null) return Bytecode;
        var program = Program!;
        if (cff2)
        {
            if (program.Count > 0 && program[^1] is "return" or "endchar") program = [.. program.Take(program.Count - 1)];
        }
        else if (program.Count > 0 && program[^1] is not string)
        {
            throw new GeneratorException("a charstring or subroutine with numbers on the stack after its last operator");
        }
        var bytes = new List<byte>();
        for (var i = 0; i < program.Count; i++)
        {
            switch (program[i])
            {
                case string op:
                    bytes.AddRange(s_operators.TryGetValue(op, out var opcode) ? opcode : throw new GeneratorException($"illegal operator: {op}"));
                    if (op is "hintmask" or "cntrmask") bytes.AddRange((byte[])program[++i]);
                    break;
                case int value:
                    bytes.AddRange(CffEncoding.IntCharString(value));
                    break;
                case double value:
                    bytes.AddRange(CffEncoding.Fixed(value));
                    break;
                default:
                    throw new GeneratorException($"unsupported charstring token: {program[i]}");
            }
        }
        return [.. bytes];
    }
}

/// <summary>A private DICT's values (see <see cref="CffDict"/>), and its local subroutines.</summary>
internal sealed class CffPrivate
{
    public Dictionary<string, object> Values { get; init; } = new(StringComparer.Ordinal);

    public IReadOnlyList<CffCharString>? Subrs { get; init; }
}

/// <summary>
/// A CFF or CFF2 table, compiled as fontTools 4.63's <c>CFFFontSet.compile</c> lays it out: the header, the name, top
/// DICT, string and global subroutine INDEXes (CFF2 has the top DICT alone and no names or strings), then the charset
/// (unless predefined), the variation store, FDSelect, the charstrings, the font DICTs and each private DICT with its
/// subroutines; the offsets in the DICTs are worked out again until every position stays where it was.
/// </summary>
/// <remarks>
/// <para>
/// Strings get their ids as fontTools gives them: the glyph names as the charset is made, then the top DICT's strings
/// as it is first measured. With <c>recalculateBounds</c> a CFF top DICT gets the union of the glyphs' bounds as
/// FontBBox (<c>recalcFontBBox</c>), the bounds as <see cref="Bounds"/> measures them.
/// </para>
/// <para>
/// Only name-keyed CFF fonts are built (CID-keyed ones would need ROS, FDSelect and the FDArray in CFF); CFF2 fonts
/// have their FDArray and, optionally, FDSelect and a variation store.
/// </para>
/// </remarks>
internal sealed class CffTable
{
    /// <summary>The PostScript name, in the name INDEX (CFF only).</summary>
    public string? FontName { get; init; }

    public bool IsCff2 { get; init; }

    public required IReadOnlyList<string> GlyphOrder { get; init; }

    /// <summary>The charstrings, in glyph order.</summary>
    public required IReadOnlyList<CffCharString> CharStrings { get; init; }

    /// <summary>The top DICT's values (see <see cref="CffDict"/>), other than the offsets the compiler sets.</summary>
    public Dictionary<string, object> Top { get; init; } = new(StringComparer.Ordinal);

    /// <summary>The private DICT of a CFF font.</summary>
    public CffPrivate? Private { get; init; }

    /// <summary>The private DICTs of a CFF2 font's font DICTs.</summary>
    public IReadOnlyList<CffPrivate>? FontDicts { get; init; }

    /// <summary>A CFF2 font's FDSelect: its format (null for the smaller of 0 and 3) and each glyph's font DICT.</summary>
    public (int? Format, IReadOnlyList<int> FontDicts)? FdSelect { get; init; }

    /// <summary>A CFF2 font's variation store.</summary>
    public VariationStore? VarStore { get; init; }

    public IReadOnlyList<CffCharString> GlobalSubrs { get; init; } = [];

    public string Tag => IsCff2 ? "CFF2" : "CFF ";

    /// <summary>The private DICT a glyph's charstring runs with.</summary>
    public CffPrivate PrivateOf(int glyph)
    {
        if (!IsCff2) return Private ?? throw new GeneratorException("a CFF font without a private DICT");
        var dicts = FontDicts ?? throw new GeneratorException("a CFF2 font without font DICTs");
        return dicts[FdSelect is { } select ? select.FontDicts[glyph] : 0];
    }

    /// <summary>A glyph's bounds as fontTools' <c>BoundsPen</c> measures its outline, or null when it draws nothing.</summary>
    public (double XMin, double YMin, double XMax, double YMax)? Bounds(string glyph) => CffBounds.Of(this, glyph);

    public byte[] Compile(bool recalculateBounds)
    {
        var writer = new Writer(this, recalculateBounds);
        return writer.Compile();
    }

    /// <summary>A piece of the table: how long it is now, where it lands (which may set an offset), and its bytes.</summary>
    private abstract class Item
    {
        public abstract int Length { get; }

        public virtual void SetPosition(int position, int end)
        {
        }

        public abstract void Write(List<byte> output);
    }

    private sealed class Bytes(byte[] data) : Item
    {
        public byte[] Data { get; set; } = data;

        public override int Length => Data.Length;

        public override void Write(List<byte> output) => output.AddRange(Data);
    }

    /// <summary>An INDEX of what <paramref name="items"/> gives now (the strings grow as the DICTs are first measured).</summary>
    private sealed class Index(Func<IReadOnlyList<byte[]>> items, bool cff2, Action<int>? setPosition = null) : Item
    {
        public override int Length
        {
            get
            {
                var all = items();
                var countSize = cff2 ? 4 : 2;
                if (all.Count == 0) return countSize;
                var last = 1 + all.Sum(i => i.Length);
                return countSize + 1 + (all.Count + 1) * OffsetSize(last) + last - 1;
            }
        }

        public override void SetPosition(int position, int end) => setPosition?.Invoke(position);

        public override void Write(List<byte> output)
        {
            var all = items();
            if (cff2) output.AddRange([(byte)(all.Count >> 24), (byte)(all.Count >> 16), (byte)(all.Count >> 8), (byte)all.Count]);
            else output.AddRange([(byte)(all.Count >> 8), (byte)all.Count]);
            if (all.Count == 0) return;
            var offset = 1;
            var offsets = new List<int> { offset };
            foreach (var item in all) offsets.Add(offset += item.Length);
            var size = OffsetSize(offsets[^1]);
            output.Add((byte)size);
            foreach (var o in offsets)
                for (var b = size - 1; b >= 0; b--) output.Add((byte)(o >> (8 * b)));
            foreach (var item in all) output.AddRange(item);
        }
    }

    /// <summary>A DICT, compiled from its raw values each time it is measured.</summary>
    private sealed class Dict(IReadOnlyList<CffOperator> operators, Dictionary<string, object> raw, Func<string, int>? sid, bool blends) : Item
    {
        public Dictionary<string, object> Raw { get; } = raw;

        public Action<int, int>? OnPosition { get; init; }

        public byte[] Compile() => CffDict.Compile(operators, Raw, sid, blends);

        public override int Length => Compile().Length;

        public override void SetPosition(int position, int end) => OnPosition?.Invoke(position, end);

        public override void Write(List<byte> output) => output.AddRange(Compile());
    }

    private static int OffsetSize(int largest) => largest switch
    {
        < 0x100 => 1,
        < 0x10000 => 2,
        < 0x1000000 => 3,
        _ => 4,
    };

    private sealed class Writer
    {
        private readonly CffTable _table;
        private readonly List<string> _strings = [];
        private readonly List<Item> _items = [];

        public Writer(CffTable table, bool recalculateBounds)
        {
            _table = table;
            if (table.CharStrings.Count != table.GlyphOrder.Count) throw new GeneratorException("a charstring for each glyph");
            if (table.IsCff2) BuildCff2();
            else BuildCff(recalculateBounds);
        }

        private int Sid(string text)
        {
            var standard = CffStandard.Id(text);
            if (standard >= 0) return standard;
            var index = _strings.IndexOf(text);
            if (index < 0)
            {
                index = _strings.Count;
                _strings.Add(text);
            }
            return CffStandard.Strings.Length + index;
        }

        private void BuildCff(bool recalculateBounds)
        {
            var table = _table;
            var values = new Dictionary<string, object>(table.Top, StringComparer.Ordinal);
            if (recalculateBounds)
            {
                var bounds = table.GlyphOrder.Select(table.Bounds).Where(b => b is not null).Select(b => b!.Value).ToList();
                values["FontBBox"] = bounds.Count == 0
                    ? new object[] { 0, 0, 0, 0 }
                    : new object[]
                    {
                        (int)Math.Floor(bounds.Min(b => b.XMin)), (int)Math.Floor(bounds.Min(b => b.YMin)),
                        (int)Math.Ceiling(bounds.Max(b => b.XMax)), (int)Math.Ceiling(bounds.Max(b => b.YMax)),
                    };
            }
            var top = new Dict(CffDict.Top, CffDict.Raw(CffDict.Top, values), Sid, blends: false);
            top.Raw["charset"] = 0;
            top.Raw["Private"] = NoPrivate();
            top.Raw["CharStrings"] = 0;
            var privateDict = table.Private ?? throw new GeneratorException("a CFF font without a private DICT");

            var header = new Bytes([1, 0, 4]);
            var offSize = new Bytes([4]);
            _items.Add(header);
            _items.Add(offSize);
            var name = Encoding.Latin1.GetBytes(table.FontName ?? throw new GeneratorException("a CFF font without a name"));
            _items.Add(new Index(() => [name], cff2: false));
            _items.Add(new Index(() => [top.Compile()], cff2: false));
            _items.Add(new Index(() => [.. _strings.Select(s => Encoding.Latin1.GetBytes(s))], cff2: false));
            var globalSubrs = table.GlobalSubrs.Select(s => s.Compile(cff2: false)).ToList();
            _items.Add(new Index(() => globalSubrs, cff2: false));

            var standard = StandardCharset(table.GlyphOrder);
            if (standard is { } code)
            {
                top.Raw["charset"] = code;
            }
            else
            {
                var charset = Charset(table.GlyphOrder);
                _items.Add(new OffsetBytes(charset, position => top.Raw["charset"] = position));
            }
            var charStrings = table.CharStrings.Select(s => s.Compile(cff2: false)).ToList();
            _items.Add(new Index(() => charStrings, cff2: false, position => top.Raw["CharStrings"] = position));
            AddPrivate(privateDict, top, cff2: false);
        }

        private void BuildCff2()
        {
            var table = _table;
            var top = new Dict(CffDict.Top2, CffDict.Raw(CffDict.Top2, table.Top), null, blends: false);
            if (table.FdSelect is not null) top.Raw["FDSelect"] = 0;
            top.Raw["FDArray"] = 0;
            top.Raw["CharStrings"] = 0;
            if (table.VarStore is not null) top.Raw["VarStore"] = 0;

            var topSize = new Bytes([0, 0]);
            _items.Add(new Bytes([2, 0, 5]));
            _items.Add(topSize);
            _items.Add(top);
            var globalSubrs = table.GlobalSubrs.Select(s => s.Compile(cff2: true)).ToList();
            _items.Add(new Index(() => globalSubrs, cff2: true));
            if (table.VarStore is { } store)
            {
                var data = store.Compile();
                _items.Add(new OffsetBytes([(byte)(Math.Min(0xFFFF, data.Length) >> 8), (byte)Math.Min(0xFFFF, data.Length), .. data],
                    position => top.Raw["VarStore"] = position));
            }
            if (table.FdSelect is { } select)
                _items.Add(new OffsetBytes(FdSelect(select.Format, select.FontDicts), position => top.Raw["FDSelect"] = position));
            var charStrings = table.CharStrings.Select(s => s.Compile(cff2: true)).ToList();
            _items.Add(new Index(() => charStrings, cff2: true, position => top.Raw["CharStrings"] = position));

            var fontDicts = (table.FontDicts ?? throw new GeneratorException("a CFF2 font without font DICTs"))
                .Select(p => (Private: p, Dict: new Dict(CffDict.FontDict2, new(StringComparer.Ordinal) { ["Private"] = NoPrivate() }, null, blends: false)))
                .ToList();
            _items.Add(new Index(() => [.. fontDicts.Select(f => f.Dict.Compile())], cff2: true, position => top.Raw["FDArray"] = position));
            foreach (var (privateDict, dict) in fontDicts) AddPrivate(privateDict, dict, cff2: true);
        }

        /// <summary>The private DICT's size and offset before it is laid out.</summary>
        private static int[] NoPrivate() => [0, 0];

        private void AddPrivate(CffPrivate privateDict, Dict owner, bool cff2)
        {
            var operators = cff2 ? CffDict.Private2 : CffDict.Private;
            var position = 0;
            var dict = new Dict(operators, CffDict.Raw(operators, privateDict.Values), null, blends: true)
            {
                OnPosition = (start, end) =>
                {
                    owner.Raw["Private"] = new[] { end - start, start };
                    position = start;
                },
            };
            _items.Add(dict);
            if (privateDict.Subrs is { } subrs)
            {
                dict.Raw["Subrs"] = 0;
                var compiled = subrs.Select(s => s.Compile(cff2)).ToList();
                _items.Add(new Index(() => compiled, cff2, start => dict.Raw["Subrs"] = start - position));
            }
        }

        public byte[] Compile()
        {
            List<int>? last = null;
            while (true)
            {
                var position = 0;
                var positions = new List<int> { 0 };
                foreach (var item in _items)
                {
                    var end = position + item.Length;
                    item.SetPosition(position, end);
                    position = end;
                    positions.Add(position);
                }
                if (last is not null && positions.SequenceEqual(last)) break;
                last = positions;
            }
            if (_table.IsCff2)
            {
                var size = _items[2].Length;
                ((Bytes)_items[1]).Data = [(byte)(size >> 8), (byte)size];
            }
            else
            {
                ((Bytes)_items[1]).Data = [(byte)OffsetSize(last[^1])];
            }
            var output = new List<byte>();
            foreach (var item in _items) item.Write(output);
            if (output.Count != last[^1]) throw new GeneratorException("the CFF table came out another length than laid out");
            return [.. output];
        }

        /// <summary>The predefined charset the glyphs are the start of (ISOAdobe 0, Expert 1, ExpertSubset 2), if any.</summary>
        private static int? StandardCharset(IReadOnlyList<string> glyphs)
        {
            (int Count, Func<int, int> Sid, int Code)[] predefined =
            [
                (CffStandard.IsoAdobeCount, i => i, 0),
                (CffStandard.Expert.Length, i => CffStandard.Expert[i], 1),
                (CffStandard.ExpertSubset.Length, i => CffStandard.ExpertSubset[i], 2),
            ];
            foreach (var (count, sid, code) in predefined)
            {
                if (glyphs.Count > count) continue;
                if (Enumerable.Range(0, glyphs.Count).All(i => CffStandard.Id(glyphs[i]) == sid(i))) return code;
            }
            return null;
        }

        /// <summary>The charset in format 0, or in ranges (format 1, or 2 when a range is longer) when that is shorter.</summary>
        private byte[] Charset(IReadOnlyList<string> glyphs)
        {
            if (glyphs.Count == 0 || glyphs[0] != ".notdef") throw new GeneratorException("a charset that doesn't start with .notdef");
            var sids = glyphs.Skip(1).Select(Sid).ToList();
            var format0 = new List<byte> { 0 };
            foreach (var sid in sids) format0.AddRange([(byte)(sid >> 8), (byte)sid]);

            var format = 1;
            var ranges = new List<(int First, int Left)>();
            int? first = null;
            var end = 0;
            foreach (var sid in sids)
            {
                if (first is null)
                {
                    first = sid;
                }
                else if (end + 1 != sid)
                {
                    if (end - first.Value > 255) format = 2;
                    ranges.Add((first.Value, end - first.Value));
                    first = sid;
                }
                end = sid;
            }
            if (end != 0)
            {
                if (end - first!.Value > 255) format = 2;
                ranges.Add((first.Value, end - first.Value));
            }
            var ranged = new List<byte> { (byte)format };
            foreach (var (f, left) in ranges)
            {
                ranged.AddRange([(byte)(f >> 8), (byte)f]);
                if (format == 1) ranged.Add((byte)left);
                else ranged.AddRange([(byte)(left >> 8), (byte)left]);
            }
            return ranged.Count < format0.Count ? [.. ranged] : [.. format0];
        }

        /// <summary>FDSelect in its format: 0 (a byte a glyph), 3 or 4 (ranges), or with none the smaller of 0 and 3.</summary>
        private static byte[] FdSelect(int? format, IReadOnlyList<int> fds)
        {
            byte[] Format0() => [0, .. fds.Select(fd => (byte)fd)];
            byte[] Ranged(int f)
            {
                var ranges = new List<(int First, int Fd)>();
                var lastFd = -1;
                for (var i = 0; i < fds.Count; i++)
                {
                    if (fds[i] == lastFd) continue;
                    ranges.Add((i, fds[i]));
                    lastFd = fds[i];
                }
                var data = new ByteWriter().U8(f);
                if (f == 3)
                {
                    data.U16(ranges.Count);
                    foreach (var (first, fd) in ranges) data.U16(first).U8(fd);
                    data.U16(fds.Count);
                }
                else
                {
                    data.U32(ranges.Count);
                    foreach (var (first, fd) in ranges) data.U32(first).U16(fd);
                    data.U32(fds.Count);
                }
                return data.ToArray();
            }
            switch (format)
            {
                case 0:
                    return Format0();
                case 3 or 4:
                    return Ranged(format.Value);
                case null:
                    var zero = Format0();
                    var three = Ranged(3);
                    return zero.Length < three.Length ? zero : three;
                default:
                    throw new GeneratorException($"FDSelect format {format}");
            }
        }
    }

    /// <summary>Bytes whose position goes into a DICT.</summary>
    private sealed class OffsetBytes(byte[] data, Action<int> setPosition) : Item
    {
        public override int Length => data.Length;

        public override void SetPosition(int position, int end) => setPosition(position);

        public override void Write(List<byte> output) => output.AddRange(data);
    }
}
