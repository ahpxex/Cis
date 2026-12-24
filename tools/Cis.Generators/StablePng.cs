using System.Buffers.Binary;
using System.Text;

namespace Cis.Generators;

/// <summary>
/// Writes RGBA PNG images whose bytes depend on their pixels alone, for test files whose bytes are checked: rows
/// unfiltered, deflated in one block of the fixed codes with matches only at the pixel before and the pixel above
/// (which is what flat test images repeat). <see cref="Cis.Graphics.PngEncoder"/> goes through the runtime's zlib,
/// whose output may change with the runtime.
/// </summary>
internal static class StablePng
{
    private static readonly uint[] s_crcTable = MakeCrcTable();

    /// <summary>The PNG of <paramref name="rgba"/>, straight-alpha RGBA8 in rows of <paramref name="width"/> pixels.</summary>
    public static byte[] Encode(int width, int height, ReadOnlySpan<byte> rgba)
    {
        var stride = width * 4;
        if (width <= 0 || height <= 0 || rgba.Length != stride * height) throw new GeneratorException($"expected {width}x{height} RGBA pixels");
        var raw = new byte[(stride + 1) * height];
        for (var y = 0; y < height; y++) rgba.Slice(y * stride, stride).CopyTo(raw.AsSpan(y * (stride + 1) + 1));

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6;
        var png = new List<byte>([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", Zlib(raw, [4, stride + 1]));
        Chunk(png, "IEND", []);
        return [.. png];
    }

    /// <summary>
    /// <paramref name="data"/> as a zlib stream: one final block of the fixed Huffman codes, each position taking the
    /// longest match of three bytes or more at one of <paramref name="distances"/> (the first of equals), else a literal.
    /// </summary>
    private static byte[] Zlib(byte[] data, int[] distances)
    {
        var bits = new BitWriter();
        bits.Write(1, 1); // final block
        bits.Write(1, 2); // fixed codes
        var at = 0;
        while (at < data.Length)
        {
            var (length, distance) = (0, 0);
            foreach (var d in distances)
            {
                if (d > at) continue;
                var l = 0;
                while (l < 258 && at + l < data.Length && data[at + l] == data[at + l - d]) l++;
                if (l > length) (length, distance) = (l, d);
            }
            if (length >= 3)
            {
                WriteLength(bits, length);
                WriteDistance(bits, distance);
                at += length;
            }
            else
            {
                WriteLiteral(bits, data[at]);
                at++;
            }
        }
        WriteLiteral(bits, 256);
        var deflated = bits.ToArray();

        uint a = 1, b = 0;
        foreach (var value in data)
        {
            a = (a + value) % 65521;
            b = (b + a) % 65521;
        }
        var stream = new byte[2 + deflated.Length + 4];
        stream[0] = 0x78;
        stream[1] = 0x01;
        deflated.CopyTo(stream, 2);
        BinaryPrimitives.WriteUInt32BigEndian(stream.AsSpan(2 + deflated.Length), (b << 16) | a);
        return stream;
    }

    /// <summary>A literal or the end of the block in the fixed code (RFC 1951, 3.2.6).</summary>
    private static void WriteLiteral(BitWriter bits, int value)
    {
        if (value < 144) bits.WriteCode(0x30 + value, 8);
        else if (value < 256) bits.WriteCode(0x190 + value - 144, 9);
        else if (value < 280) bits.WriteCode(value - 256, 7);
        else bits.WriteCode(0xC0 + value - 280, 8);
    }

    private static readonly int[] s_lengthBases = [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];
    private static readonly int[] s_lengthExtra = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];
    private static readonly int[] s_distanceBases = [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577];
    private static readonly int[] s_distanceExtra = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];

    private static void WriteLength(BitWriter bits, int length)
    {
        var code = Array.FindLastIndex(s_lengthBases, b => b <= length);
        WriteLiteral(bits, 257 + code);
        bits.Write(length - s_lengthBases[code], s_lengthExtra[code]);
    }

    private static void WriteDistance(BitWriter bits, int distance)
    {
        if (distance > 32768) throw new GeneratorException($"a match {distance} bytes back is beyond deflate's window");
        var code = Array.FindLastIndex(s_distanceBases, b => b <= distance);
        bits.WriteCode(code, 5);
        bits.Write(distance - s_distanceBases[code], s_distanceExtra[code]);
    }

    internal static void Chunk(List<byte> png, string type, byte[] data)
    {
        var typed = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        var length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        var crc = uint.MaxValue;
        foreach (var value in typed) crc = s_crcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        var check = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(check, ~crc);
        png.AddRange(length);
        png.AddRange(typed);
        png.AddRange(check);
    }

    private static uint[] MakeCrcTable()
    {
        var table = new uint[256];
        for (var n = 0u; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    /// <summary>Bits packed from the least significant bit of each byte, as deflate packs them.</summary>
    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _count;

        /// <summary>A value's <paramref name="count"/> low bits, least significant first (extra bits and headers).</summary>
        public void Write(int value, int count)
        {
            for (var i = 0; i < count; i++) Bit((value >> i) & 1);
        }

        /// <summary>A Huffman code of <paramref name="count"/> bits, most significant first.</summary>
        public void WriteCode(int code, int count)
        {
            for (var i = count - 1; i >= 0; i--) Bit((code >> i) & 1);
        }

        public byte[] ToArray() => [.. _bytes];

        private void Bit(int bit)
        {
            if (_count % 8 == 0) _bytes.Add(0);
            _bytes[^1] |= (byte)(bit << (_count % 8));
            _count++;
        }
    }
}
