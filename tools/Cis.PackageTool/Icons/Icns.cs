using System.Buffers.Binary;

namespace Cis.PackageTool;

/// <summary>Apple's icon container: a header, then each image with its four-letter type and length, big-endian.</summary>
internal static class Icns
{
    /// <summary>
    /// An image of the ARGB kind: "ARGB", then the alpha, red, green and blue planes one after another, straight
    /// alpha, each run-length encoded: a byte below 128 is followed by that many plus one bytes as they are; one of
    /// 128 or more by a single byte repeated that many less 125 times.
    /// </summary>
    public static byte[] Argb(ReadOnlySpan<byte> rgba)
    {
        var output = new List<byte>(rgba.Length) { (byte)'A', (byte)'R', (byte)'G', (byte)'B' };
        var plane = new byte[rgba.Length / 4];
        foreach (var channel in (ReadOnlySpan<int>)[3, 0, 1, 2])
        {
            for (var i = 0; i < plane.Length; i++) plane[i] = rgba[(i * 4) + channel];
            Encode(plane, output);
        }
        return [.. output];
    }

    private static void Encode(ReadOnlySpan<byte> plane, List<byte> output)
    {
        var literalStart = 0;
        var i = 0;
        while (i < plane.Length)
        {
            var run = 1;
            while (i + run < plane.Length && run < 130 && plane[i + run] == plane[i]) run++;
            if (run >= 3)
            {
                Literals(plane[literalStart..i], output);
                output.Add((byte)(0x80 + run - 3));
                output.Add(plane[i]);
                i += run;
                literalStart = i;
            }
            else
            {
                i++;
            }
        }
        Literals(plane[literalStart..], output);
    }

    private static void Literals(ReadOnlySpan<byte> bytes, List<byte> output)
    {
        for (var start = 0; start < bytes.Length; start += 128)
        {
            var chunk = bytes.Slice(start, Math.Min(128, bytes.Length - start));
            output.Add((byte)(chunk.Length - 1));
            foreach (var b in chunk) output.Add(b);
        }
    }

    public static byte[] Write(IEnumerable<(string Type, byte[] Png)> entries)
    {
        var list = entries.ToList();
        var length = 8 + list.Sum(e => 8 + e.Png.Length);
        var bytes = new byte[length];
        "icns"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(4), length);
        var at = 8;
        foreach (var (type, png) in list)
        {
            if (type.Length != 4) throw new PackageException($"'{type}' is not an icns type");
            for (var i = 0; i < 4; i++) bytes[at + i] = (byte)type[i];
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(at + 4), 8 + png.Length);
            png.CopyTo(bytes, at + 8);
            at += 8 + png.Length;
        }
        return bytes;
    }
}
