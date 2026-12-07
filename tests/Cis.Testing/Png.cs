using System.Buffers.Binary;
using System.IO.Compression;

namespace Cis.Testing;

/// <summary>
/// A minimal PNG codec for snapshots: writes and reads 8-bit RGBA (straight alpha), non-interlaced. Decoding accepts
/// every filter type, so files re-encoded by other tools in that format still load.
/// </summary>
public static class Png
{
    private static readonly byte[] s_signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] s_crcTable = BuildCrcTable();

    public static byte[] Encode(int width, int height, ReadOnlySpan<byte> rgba)
    {
        var stride = width * 4;
        if (width <= 0 || height <= 0 || rgba.Length != stride * height)
            throw new ArgumentException($"Expected {width}x{height} RGBA pixels.", nameof(rgba));

        using var output = new MemoryStream();
        output.Write(s_signature);

        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8; // bit depth
        header[9] = 6; // color type: RGBA
        // compression, filter and interlace methods: 0
        WriteChunk(output, "IHDR", header);

        using (var compressed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                var filtered = new byte[stride + 1];
                var best = new byte[stride + 1];
                for (var y = 0; y < height; y++)
                {
                    var row = rgba.Slice(y * stride, stride);
                    var previous = y == 0 ? default : rgba.Slice((y - 1) * stride, stride);
                    // Pick the filter whose output has the smallest sum of absolute values, the usual heuristic.
                    var bestScore = long.MaxValue;
                    for (byte filter = 0; filter <= 4; filter++)
                    {
                        filtered[0] = filter;
                        Filter(filter, row, previous, filtered.AsSpan(1));
                        long score = 0;
                        for (var i = 1; i < filtered.Length; i++) score += Math.Abs((int)(sbyte)filtered[i]);
                        if (score < bestScore)
                        {
                            bestScore = score;
                            filtered.CopyTo(best, 0);
                        }
                    }
                    zlib.Write(best);
                }
            }
            WriteChunk(output, "IDAT", compressed.ToArray());
        }
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    public static (int Width, int Height, byte[] Rgba) Decode(ReadOnlySpan<byte> png)
    {
        if (png.Length < s_signature.Length || !png[..s_signature.Length].SequenceEqual(s_signature))
            throw new InvalidDataException("Not a PNG file.");
        var position = s_signature.Length;
        int width = 0, height = 0;
        using var idat = new MemoryStream();
        while (true)
        {
            if (position + 12 > png.Length) throw new InvalidDataException("Truncated PNG chunk.");
            var length = BinaryPrimitives.ReadInt32BigEndian(png[position..]);
            if (length < 0 || position + 12 + length > png.Length) throw new InvalidDataException("Truncated PNG chunk.");
            var typeAndData = png.Slice(position + 4, 4 + length);
            var type = System.Text.Encoding.ASCII.GetString(typeAndData[..4]);
            var data = typeAndData[4..];
            if (Crc(typeAndData) != BinaryPrimitives.ReadUInt32BigEndian(png[(position + 8 + length)..]))
                throw new InvalidDataException($"Bad CRC in PNG chunk {type}.");
            position += 12 + length;

            switch (type)
            {
                case "IHDR":
                    width = BinaryPrimitives.ReadInt32BigEndian(data);
                    height = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                    if (data[8] != 8 || data[9] != 6 || data[10] != 0 || data[11] != 0 || data[12] != 0)
                        throw new NotSupportedException("Only non-interlaced 8-bit RGBA PNG files are supported.");
                    break;
                case "IDAT":
                    idat.Write(data);
                    break;
                case "IEND":
                    return (width, height, Unfilter(idat, width, height));
            }
        }
    }

    private static byte[] Unfilter(MemoryStream idat, int width, int height)
    {
        if (width <= 0 || height <= 0) throw new InvalidDataException("PNG has no IHDR chunk.");
        var stride = width * 4;
        var raw = new byte[(stride + 1) * height];
        idat.Position = 0;
        using (var zlib = new ZLibStream(idat, CompressionMode.Decompress, leaveOpen: true))
        {
            zlib.ReadExactly(raw);
        }
        var rgba = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            var filter = raw[y * (stride + 1)];
            var source = raw.AsSpan(y * (stride + 1) + 1, stride);
            var row = rgba.AsSpan(y * stride, stride);
            var previous = y == 0 ? default : rgba.AsSpan((y - 1) * stride, stride);
            for (var i = 0; i < stride; i++)
            {
                int left = i >= 4 ? row[i - 4] : 0, up = y > 0 ? previous[i] : 0, upLeft = y > 0 && i >= 4 ? previous[i - 4] : 0;
                row[i] = (byte)(source[i] + filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, upLeft),
                    _ => throw new InvalidDataException($"Unknown PNG filter {filter}."),
                });
            }
        }
        return rgba;
    }

    private static void Filter(byte filter, ReadOnlySpan<byte> row, ReadOnlySpan<byte> previous, Span<byte> output)
    {
        var hasPrevious = !previous.IsEmpty;
        for (var i = 0; i < row.Length; i++)
        {
            int left = i >= 4 ? row[i - 4] : 0, up = hasPrevious ? previous[i] : 0, upLeft = hasPrevious && i >= 4 ? previous[i - 4] : 0;
            output[i] = (byte)(row[i] - filter switch
            {
                1 => left,
                2 => up,
                3 => (left + up) / 2,
                4 => Paeth(left, up, upLeft),
                _ => 0,
            });
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream output, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, data.Length);
        output.Write(buffer);
        var typeAndData = new byte[4 + data.Length];
        System.Text.Encoding.ASCII.GetBytes(type, typeAndData);
        data.CopyTo(typeAndData.AsSpan(4));
        output.Write(typeAndData);
        BinaryPrimitives.WriteUInt32BigEndian(buffer, Crc(typeAndData));
        output.Write(buffer);
    }

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data) crc = s_crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (var n = 0u; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
