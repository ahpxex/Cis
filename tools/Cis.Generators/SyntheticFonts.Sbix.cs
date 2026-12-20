using Cis.Generators.OpenType;

namespace Cis.Generators;

internal static partial class SyntheticFonts
{
    /// <summary>
    /// The bitmap glyphs of sbix.ttf, mapped from A on in this order: each one's outline (or none), its origin offset in
    /// strike pixels, its record type, and the glyph a dupe or flip record refers to. The references' own offsets differ
    /// from their targets' to show whose apply.
    /// </summary>
    private static readonly (string Name, (int X0, int Y0, int X1, int Y1)? Outline, (int X, int Y) Origin, string Type, string? Reference)[] s_sbixRecords =
    [
        ("plain", null, (2, -3), "png ", null),
        ("boxed", (0, 0, 1000, 1000), (0, 0), "png ", null),
        ("boxed_offset", (100, -200, 700, 600), (2, -3), "png ", null),
        ("dupe", null, (7, 7), "dupe", "plain"),
        ("dupe_chain", null, (0, 0), "dupe", "dupe"),
        ("dupe_cycle", null, (0, 0), "dupe", "dupe_cycle"),
        ("flip", null, (6, 4), "flip", "plain"),
        ("only_small", null, (0, 0), "png ", null),
        ("jpeg", (0, 0, 500, 500), (0, 0), "jpg ", null),
        ("corrupt", null, (0, 0), "png ", null),
        ("corrupt_boxed", (0, 0, 500, 500), (0, 0), "png ", null),
    ];

    /// <summary>The strikes of sbix.ttf, each image in its three colors.</summary>
    private static readonly (int Ppem, (byte R, byte G, byte B)[] Colors)[] s_sbixStrikes =
    [
        (20, [(220, 40, 40), (40, 160, 60), (40, 70, 220)]),
        (64, [(250, 210, 0), (0, 200, 220), (210, 0, 200)]),
    ];

    /// <summary>
    /// sbix.ttf: bitmap glyphs in two strikes with different colors, placed by their origin offsets or by the corner of
    /// their outline's bounds, through dupe records (chained and cyclic), mirrored through a flip record, in only the
    /// small strike, and in forms that cannot be drawn: JPEG data, and a PNG cut off after 40 bytes, with and without an
    /// outline to fall back on (SbixTests, which compare with CoreText's rendering).
    /// </summary>
    /// <remarks>
    /// The script drew the images with Pillow, whose PNG bytes come from zlib; they are drawn here to the same pixels
    /// and written with <see cref="StablePng"/>, so the bytes depend on the pixels alone.
    /// </remarks>
    private static byte[] Sbix()
    {
        (string, TrueTypeGlyph)[] glyphs =
        [
            (".notdef", TrueTypeGlyph.Empty),
            .. s_sbixRecords.Select(r => (r.Name, r.Outline is var (x0, y0, x1, y1) ? TrueTypeGlyph.Rectangle(x0, y0, x1, y1) : TrueTypeGlyph.Empty)),
        ];
        // The left side bearings are the outlines' xMin, as in any font with outlines.
        var metrics = s_sbixRecords.ToDictionary(r => r.Name, r => (1000, r.Outline?.X0 ?? 0));
        metrics[".notdef"] = (1000, 0);
        var builder = TrueType("Cis Sbix", glyphs, Letters('A', s_sbixRecords.Select(r => r.Name)), metrics);

        var order = builder.GlyphOrder;
        var table = new ByteWriter().U16(1).U16(1).U32(s_sbixStrikes.Length);
        var strikes = new List<byte[]>();
        var offset = 8 + 4 * s_sbixStrikes.Length;
        foreach (var (ppem, colors) in s_sbixStrikes.OrderBy(s => s.Ppem))
        {
            var image = StrikeImage(ppem, colors);
            var records = order.Select(name =>
            {
                var index = Array.FindIndex(s_sbixRecords, r => r.Name == name);
                if (index < 0 || (name == "only_small" && ppem != 20)) return [];
                var (_, _, (x, y), type, reference) = s_sbixRecords[index];
                var record = new ByteWriter().I16(x).I16(y).Tag(type);
                if (reference is not null) record.U16(builder.Gid(reference));
                else if (type == "jpg ") record.Bytes([0xFF, 0xD8, 0xFF, 0xE0, .. "not really a jpeg"u8]);
                else if (name.StartsWith("corrupt", StringComparison.Ordinal)) record.Bytes(image.AsSpan(0, 40));
                else record.Bytes(image);
                return record.ToArray();
            }).ToList();
            var strike = new ByteWriter().U16(ppem).U16(72);
            var at = 4 + 4 * (records.Count + 1);
            foreach (var record in records)
            {
                strike.U32(at);
                at += record.Length;
            }
            strike.U32(at);
            foreach (var record in records) strike.Bytes(record);
            table.U32(offset);
            offset += strike.Length;
            strikes.Add(strike.ToArray());
        }
        foreach (var strike in strikes) table.Bytes(strike);
        builder.SetTable("sbix", table.ToArray());
        return builder.Build();
    }

    /// <summary>
    /// An image 3/4 of the strike's em wide and the em tall, asymmetric so mirroring and orientation show: the top left
    /// quarter in the first color, the top right in the second, the bottom half in the third, and a notch of the first
    /// color in the bottom right corner (bottom left when <paramref name="mirrored"/>); transparent nowhere, as the
    /// rectangles cover it. sbix.ttf's and cbdt.ttf's bitmap glyphs draw it.
    /// </summary>
    private static byte[] StrikeImage(int ppem, (byte R, byte G, byte B)[] colors, bool mirrored = false)
    {
        var (width, height) = (ppem * 3 / 4, ppem);
        var rgba = new byte[width * height * 4];
        void Fill(int x0, int y0, int x1, int y1, (byte R, byte G, byte B) color)
        {
            for (var y = y0; y <= y1; y++)
            {
                for (var x = x0; x <= x1; x++)
                {
                    var at = (y * width + (mirrored ? width - 1 - x : x)) * 4;
                    (rgba[at], rgba[at + 1], rgba[at + 2], rgba[at + 3]) = (color.R, color.G, color.B, 255);
                }
            }
        }
        Fill(0, 0, width / 2 - 1, height / 2 - 1, colors[0]);
        Fill(width / 2, 0, width - 1, height / 2 - 1, colors[1]);
        Fill(0, height / 2, width - 1, height - 1, colors[2]);
        Fill(width * 3 / 4, height * 3 / 4, width - 1, height - 1, colors[0]);
        return StablePng.Encode(width, height, rgba);
    }
}
