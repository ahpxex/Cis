using System.Buffers.Binary;

namespace Cis.Generators.OpenType.Layout;

/// <summary>
/// Lays out an OpenType table and the subtables it points to, as fontTools 4.63's <c>OTTableWriter</c> does with its
/// pure-Python packer: each table is a list of items (chunks of bytes, and offsets to other tables); tables equal item
/// for item are written once; then the tables are ordered by a depth-first walk and the offsets filled in.
/// </summary>
/// <remarks>
/// <para>
/// The layout tables of the test fonts were compiled by fontTools, so laying them out the same way keeps their bytes.
/// What decides the bytes, each as <c>otBase.py</c> has it:
/// </para>
/// <list type="bullet">
/// <item>Equality is item for item, so where the chunks split counts: every value, count and format is a chunk of its
/// own, a whole array of 16-bit values one chunk (an empty array an empty one), and offsets are equal when the tables
/// they point to are.</item>
/// <item>A table is shared with the first equal table met in a depth-first walk over the items in order
/// (<c>_doneWriting</c>), except the tables a <see cref="DontShare"/> table points to, and beneath an
/// <see cref="IsExtension"/> table, whose tables are shared only among themselves (though the extension table itself,
/// when equal to another, is shared).</item>
/// <item>The tables are then ordered by a walk over each table's items from the last, each table after the ones it
/// points to, and the whole list reversed (<c>_gatherTables</c>); the tables beneath extension tables come after all
/// the others. A table with <see cref="SortCoverageLast"/> walks its first offset to a table named Coverage before its
/// other items, which puts that coverage after them (and the name is that of the table first met, which an equal one
/// shared from elsewhere may not have).</item>
/// </list>
/// </remarks>
internal sealed class TableWriter
{
    private readonly List<object> _items = [];
    private int? _hash;
    private int _position;

    public TableWriter(string name = "<none>") => Name = name;

    /// <summary>The name of the field that points to the table, which <see cref="SortCoverageLast"/> looks for.</summary>
    public string Name { get; }

    /// <summary>The coverage table this table points to goes after its other subtables.</summary>
    public bool SortCoverageLast { get; set; }

    /// <summary>The tables this one points to are never replaced by equal ones (fontTools' GSUB and GPOS).</summary>
    public bool DontShare { get; set; }

    /// <summary>An extension subtable: the tables beneath it are shared only among themselves and laid out last.</summary>
    public bool IsExtension { get; set; }

    public void U8(int value) => Chunk(1, Checked(value, 0, byte.MaxValue));

    public void U16(int value) => Chunk(2, Checked(value, 0, ushort.MaxValue));

    public void I16(int value) => Chunk(2, Checked(value, short.MinValue, short.MaxValue) & 0xFFFF);

    public void U24(int value) => Chunk(3, Checked(value, 0, 0xFFFFFF));

    public void U32(long value) => Chunk(4, Checked(value, 0, uint.MaxValue));

    public void Tag(string tag)
    {
        if (tag.Length != 4 || tag.Any(c => c > 0x7E || c < 0x20)) throw new GeneratorException($"bad tag '{tag}'");
        _items.Add(tag.Select(c => (byte)c).ToArray());
    }

    /// <summary>Bytes already packed, as one chunk.</summary>
    public void Bytes(byte[] bytes) => _items.Add(bytes);

    /// <summary>An array of 16-bit values, as one chunk.</summary>
    public void U16Array(IEnumerable<int> values)
    {
        var list = values.ToList();
        var bytes = new byte[list.Count * 2];
        for (var i = 0; i < list.Count; i++)
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2), (ushort)Checked(list[i], 0, ushort.MaxValue));
        _items.Add(bytes);
    }

    /// <summary>An offset of <paramref name="size"/> bytes to a new table, named after the field.</summary>
    public TableWriter Offset(string name, int size = 2)
    {
        if (size is not (2 or 3 or 4)) throw new GeneratorException($"offset size {size}");
        var sub = new TableWriter(name);
        _items.Add(new OffsetItem(sub, size));
        return sub;
    }

    /// <summary>A null offset of <paramref name="size"/> bytes.</summary>
    public void NullOffset(int size = 2)
    {
        if (size == 2) U16(0);
        else if (size == 3) U24(0);
        else U32(0);
    }

    /// <summary>The table and everything it points to, laid out.</summary>
    public byte[] GetAllData()
    {
        DoneWriting(new Dictionary<TableWriter, TableWriter>(ContentComparer.Instance));
        List<TableWriter> tables = [];
        List<TableWriter> extensionTables = [];
        Gather(tables, extensionTables, new HashSet<TableWriter>(ReferenceEqualityComparer.Instance));
        tables.Reverse();
        extensionTables.Reverse();
        var position = 0;
        foreach (var table in tables.Concat(extensionTables))
        {
            table._position = position;
            position += table.Length;
        }
        var data = new byte[position];
        foreach (var table in tables.Concat(extensionTables)) table.WriteTo(data);
        return data;
    }

    private int Length => _items.Sum(item => item is OffsetItem offset ? offset.Size : ((byte[])item).Length);

    private void WriteTo(byte[] data)
    {
        var at = _position;
        foreach (var item in _items)
        {
            if (item is OffsetItem offset)
            {
                var value = offset.Sub._position - _position;
                if (offset.Size is 2 or 3)
                {
                    var max = offset.Size == 2 ? ushort.MaxValue : 0xFFFFFF;
                    if (value < 0 || value > max) throw new GeneratorException($"offset to {offset.Sub.Name} overflows: {value}");
                    for (var i = offset.Size - 1; i >= 0; i--) data[at + i] = (byte)(value >> (8 * (offset.Size - 1 - i)));
                }
                else
                {
                    if (value < 0) throw new GeneratorException($"offset to {offset.Sub.Name} is negative: {value}");
                    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at), (uint)value);
                }
                at += offset.Size;
            }
            else
            {
                var bytes = (byte[])item;
                bytes.CopyTo(data, at);
                at += bytes.Length;
            }
        }
    }

    private void DoneWriting(Dictionary<TableWriter, TableWriter> interned)
    {
        if (IsExtension) interned = new Dictionary<TableWriter, TableWriter>(ContentComparer.Instance);
        foreach (var item in _items)
        {
            if (item is not OffsetItem offset) continue;
            offset.Sub.DoneWriting(interned);
            if (DontShare) continue;
            if (interned.TryGetValue(offset.Sub, out var existing)) offset.Sub = existing;
            else interned.Add(offset.Sub, offset.Sub);
        }
    }

    private void Gather(List<TableWriter> tables, List<TableWriter>? extensionTables, HashSet<TableWriter> done)
    {
        done.Add(this);
        var selfTables = tables;
        if (IsExtension)
        {
            if (extensionTables is null) throw new GeneratorException("an extension subtable within an extension subtable");
            (tables, extensionTables, done) = (extensionTables, null, new HashSet<TableWriter>(ReferenceEqualityComparer.Instance));
        }

        var sortCoverageLast = false;
        if (SortCoverageLast)
        {
            // As fontTools: the item left from the search, which is the last when there is no coverage.
            object? item = null;
            foreach (var each in _items)
            {
                item = each;
                if (each is OffsetItem o && o.Sub.Name == "Coverage")
                {
                    sortCoverageLast = true;
                    break;
                }
            }
            if (item is not OffsetItem found) throw new GeneratorException($"{Name} has no coverage to put last");
            if (!done.Contains(found.Sub)) found.Sub.Gather(tables, extensionTables, done);
        }

        for (var i = _items.Count - 1; i >= 0; i--)
        {
            if (_items[i] is not OffsetItem offset) continue;
            if (sortCoverageLast && i == 1 && offset.Sub.Name == "Coverage") continue;
            if (!done.Contains(offset.Sub)) offset.Sub.Gather(tables, extensionTables, done);
        }
        selfTables.Add(this);
    }

    private void Chunk(int size, long value)
    {
        var bytes = new byte[size];
        for (var i = size - 1; i >= 0; i--, value >>= 8) bytes[i] = (byte)value;
        _items.Add(bytes);
    }

    private static long Checked(long value, long min, long max) =>
        value >= min && value <= max ? value : throw new GeneratorException($"{value} is out of range {min} to {max}");

    private sealed class OffsetItem(TableWriter sub, int size)
    {
        public TableWriter Sub { get; set; } = sub;

        public int Size { get; } = size;
    }

    /// <summary>Equality item for item, through the tables the offsets point to, as fontTools compares writers.</summary>
    private sealed class ContentComparer : IEqualityComparer<TableWriter>
    {
        public static readonly ContentComparer Instance = new();

        public bool Equals(TableWriter? x, TableWriter? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x is null || y is null || x._items.Count != y._items.Count || GetHashCode(x) != GetHashCode(y)) return false;
            for (var i = 0; i < x._items.Count; i++)
            {
                switch (x._items[i], y._items[i])
                {
                    case (byte[] a, byte[] b):
                        if (!a.AsSpan().SequenceEqual(b)) return false;
                        break;
                    case (OffsetItem a, OffsetItem b):
                        if (a.Size != b.Size || !Equals(a.Sub, b.Sub)) return false;
                        break;
                    default:
                        return false;
                }
            }
            return true;
        }

        public int GetHashCode(TableWriter table)
        {
            if (table._hash is { } known) return known;
            var hash = new HashCode();
            foreach (var item in table._items)
            {
                if (item is OffsetItem offset)
                {
                    hash.Add(offset.Size);
                    hash.Add(GetHashCode(offset.Sub));
                }
                else
                {
                    var bytes = (byte[])item;
                    hash.Add(bytes.Length);
                    hash.AddBytes(bytes);
                }
            }
            table._hash = hash.ToHashCode();
            return table._hash.Value;
        }
    }
}
