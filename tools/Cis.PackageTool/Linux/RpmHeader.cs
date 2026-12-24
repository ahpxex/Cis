using System.Buffers.Binary;
using System.Text;

namespace Cis.PackageTool;

/// <summary>
/// One of an rpm's two headers: tagged values behind an index, all big-endian. A region covers the whole of it (its
/// first entry points at a copy of itself at the end of the values), which is how rpm knows which part of a header the
/// package was built with and its digest is of.
/// </summary>
internal sealed class RpmHeader(int region)
{
    private const int Int16 = 3;
    private const int Int32 = 4;
    private const int Text = 6;
    private const int Binary = 7;
    private const int TextArray = 8;
    private const int LocalizedText = 9;

    private readonly SortedDictionary<int, (int Type, int Count, byte[] Data)> _values = [];

    public void Add(int tag, string value) => Add(tag, Text, 1, Terminated([value]));

    public void AddLocalized(int tag, string value) => Add(tag, LocalizedText, 1, Terminated([value]));

    public void Add(int tag, byte[] value) => Add(tag, Binary, value.Length, value);

    public void Add(int tag, int value) => Add(tag, [value]);

    /// <summary>An array's values, left out when there are none: rpm's headers have no empty values.</summary>
    public void Add(int tag, IReadOnlyList<string> values)
    {
        if (values.Count > 0) Add(tag, TextArray, values.Count, Terminated(values));
    }

    public void Add(int tag, IReadOnlyList<int> values)
    {
        if (values.Count == 0) return;
        var data = new byte[values.Count * 4];
        for (var i = 0; i < values.Count; i++) BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(i * 4), values[i]);
        Add(tag, Int32, values.Count, data);
    }

    public void AddShorts(int tag, IReadOnlyList<int> values)
    {
        if (values.Count == 0) return;
        var data = new byte[values.Count * 2];
        for (var i = 0; i < values.Count; i++) BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(i * 2), checked((ushort)values[i]));
        Add(tag, Int16, values.Count, data);
    }

    private void Add(int tag, int type, int count, byte[] data) => _values.Add(tag, (type, count, data));

    private static byte[] Terminated(IReadOnlyList<string> values)
    {
        var data = new MemoryStream();
        foreach (var value in values)
        {
            if (value.Contains('\0', StringComparison.Ordinal)) throw new PackageException("An rpm's text can't hold a NUL.");
            data.Write(Encoding.UTF8.GetBytes(value));
            data.WriteByte(0);
        }
        return data.ToArray();
    }

    public byte[] ToArray()
    {
        var count = _values.Count + 1;
        var store = new MemoryStream();
        var index = new MemoryStream();
        foreach (var (tag, (type, length, data)) in _values)
        {
            var alignment = type switch { Int16 => 2, Int32 => 4, _ => 1 };
            while (store.Length % alignment != 0) store.WriteByte(0);
            index.Write(Entry(tag, type, checked((int)store.Length), length));
            store.Write(data);
        }
        var trailer = checked((int)store.Length);
        // The region's trailer: an index entry whose offset counts back over the whole index.
        store.Write(Entry(region, Binary, -(count * 16), 16));

        var header = new MemoryStream();
        header.Write([0x8E, 0xAD, 0xE8, 0x01, 0, 0, 0, 0]);
        header.Write(BigEndian(count));
        header.Write(BigEndian(checked((int)store.Length)));
        header.Write(Entry(region, Binary, trailer, 16));
        index.WriteTo(header);
        store.WriteTo(header);
        return header.ToArray();
    }

    private static byte[] Entry(int tag, int type, int offset, int count) => [.. BigEndian(tag), .. BigEndian(type), .. BigEndian(offset), .. BigEndian(count)];

    private static byte[] BigEndian(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }
}
