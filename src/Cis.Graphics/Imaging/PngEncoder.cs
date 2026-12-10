using System.Buffers.Binary;
using System.IO.Compression;

namespace Cis.Graphics;

/// <summary>Writes 8-bit RGBA PNG images (straight alpha, non-interlaced): snapshots, and captures of windows for automation.</summary>
public static class PngEncoder
{
    private static ReadOnlySpan<byte> Signature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// Encodes <paramref name="rgba"/>, straight-alpha RGBA8 in rows of <paramref name="width"/> * 4 bytes. Each row
    /// takes the filter whose output has the smallest sum of absolute values (the usual heuristic), so the same pixels
    /// always make the same file.
    /// </summary>
    public static byte[] Encode(int width, int height, ReadOnlySpan<byte> rgba, CompressionLevel compression = CompressionLevel.Optimal)
    {
        var stride = width * 4;
        if (width <= 0 || height <= 0 || rgba.Length != (long)stride * height)
            throw new ArgumentException($"Expected {width}x{height} RGBA pixels.", nameof(rgba));

        using var output = new MemoryStream();
        output.Write(Signature);

        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8; // bit depth
        header[9] = 6; // color type: RGBA
        // compression, filter and interlace methods: 0
        WriteChunk(output, "IHDR", header);

        using (var compressed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressed, compression, leaveOpen: true))
            {
                var filtered = new byte[stride + 1];
                var best = new byte[stride + 1];
                for (var y = 0; y < height; y++)
                {
                    var row = rgba.Slice(y * stride, stride);
                    var previous = y == 0 ? default : rgba.Slice((y - 1) * stride, stride);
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
            WriteChunk(output, "IDAT", compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        }
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    /// <summary>
    /// Encodes premultiplied BGRA8 pixels (the renderers' output) in rows of <paramref name="width"/> * 4 bytes, as
    /// straight-alpha RGBA.
    /// </summary>
    public static byte[] EncodePremultipliedBgra(int width, int height, ReadOnlySpan<byte> bgra, CompressionLevel compression = CompressionLevel.Optimal)
    {
        if (width <= 0 || height <= 0 || bgra.Length != (long)width * 4 * height)
            throw new ArgumentException($"Expected {width}x{height} BGRA pixels.", nameof(bgra));
        var rgba = new byte[bgra.Length];
        StraightRgba(bgra, rgba);
        return Encode(width, height, rgba, compression);
    }

    /// <summary>
    /// Writes <paramref name="bgra"/>, premultiplied BGRA8 (the renderers' output), into <paramref name="rgba"/> as
    /// straight-alpha RGBA8, rounded; a pixel with no opacity has no color to recover and comes out black.
    /// </summary>
    public static void StraightRgba(ReadOnlySpan<byte> bgra, Span<byte> rgba)
    {
        if (bgra.Length % 4 != 0 || rgba.Length != bgra.Length)
            throw new ArgumentException("Expected as many RGBA bytes as BGRA bytes, four to a pixel.", nameof(rgba));
        for (var i = 0; i < bgra.Length; i += 4)
        {
            int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2], a = bgra[i + 3];
            if (a is not (0 or 255))
            {
                r = Math.Min(255, ((r * 255) + (a / 2)) / a);
                g = Math.Min(255, ((g * 255) + (a / 2)) / a);
                b = Math.Min(255, ((b * 255) + (a / 2)) / a);
            }
            rgba[i] = (byte)r;
            rgba[i + 1] = (byte)g;
            rgba[i + 2] = (byte)b;
            rgba[i + 3] = (byte)a;
        }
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
        BinaryPrimitives.WriteUInt32BigEndian(buffer, PngDecoder.Crc(typeAndData));
        output.Write(buffer);
    }
}
