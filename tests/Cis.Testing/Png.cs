using System.Buffers.Binary;
using System.IO.Compression;
using Cis.Graphics;

namespace Cis.Testing;

/// <summary>
/// A minimal PNG codec for snapshots: writes (with <see cref="PngEncoder"/>, compressed hardest) and reads 8-bit RGBA
/// (straight alpha), non-interlaced. Decoding is strict, apart from accepting every filter type, so files re-encoded
/// by other tools in that format still load.
/// </summary>
public static class Png
{
    private static readonly byte[] s_signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] s_crcTable = BuildCrcTable();

    public static byte[] Encode(int width, int height, ReadOnlySpan<byte> rgba) =>
        PngEncoder.Encode(width, height, rgba, CompressionLevel.SmallestSize);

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

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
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
