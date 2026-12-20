using Cis.Generators.OpenType;

namespace Cis.Generators;

internal static partial class SyntheticFonts
{
    /// <summary>The glyphs of cbdt.ttf, mapped from A on in this order, and each one's outline (or none).</summary>
    private static readonly (string Name, (int X0, int Y0, int X1, int Y1)? Outline)[] s_cbdtGlyphs =
    [
        ("plain", null),
        ("boxed", (0, 0, 1000, 1000)),
        ("empty", (0, 0, 500, 500)),
        ("only_small", null),
        ("corrupt", null),
        ("corrupt_boxed", (0, 0, 500, 500)),
        ("big", null),
        ("big_low", null),
        ("same", null),
        ("same_mirrored", null),
        ("sparse", null),
        ("shadowed", (0, 0, 500, 500)),
        ("sparse_mirrored", null),
        ("sparse_same", null),
        ("gap", (0, 0, 500, 500)),
        ("sparse_same_mirrored", null),
        ("mono", (0, 0, 500, 500)),
    ];

    /// <summary>
    /// The index subtables of each of cbdt.ttf's strikes, in order: index format, image format, and the glyphs each
    /// lists (those without an image in a strike, as empty ranges, or left out of a sparse list).
    /// </summary>
    private static readonly (int IndexFormat, int ImageFormat, string[] Glyphs)[] s_cbdtSubtables =
    [
        (1, 17, ["plain", "boxed", "empty", "only_small", "corrupt", "corrupt_boxed"]),
        (3, 18, ["big", "big_low"]),
        (2, 19, ["same", "same_mirrored"]),
        (4, 17, ["sparse", "sparse_mirrored"]),
        (5, 19, ["sparse_same", "sparse_same_mirrored"]),
        (1, 1, ["mono"]),
        (1, 17, ["shadowed"]),
    ];

    /// <summary>
    /// cbdt.ttf: color bitmap glyphs in CBLC and CBDT, in two strikes (20 and 64 pixels per em) whose images are those
    /// of sbix.ttf, in their colors (CbdtTests, and the reference data fontTools reads). Each index format locates
    /// some: offsets of 4 bytes (1) and of 2 (3), one image size and metrics for a range (2) and for a sparse list (5),
    /// and offsets for a sparse list (4), with glyphs in the sparse lists' ranges that they leave out, one with no
    /// image at all and one with an image in a later subtable, which the sparse one hides. The images carry small
    /// metrics (format 17), big metrics (18), or none, their index subtable's (19); the same glyph's metrics differ
    /// between the strikes, and bearings reach below the baseline and left of the origin. There are glyphs with no
    /// image (an empty range, and one only in the small strike), images that can't be drawn (a PNG cut off after 40
    /// bytes, with and without an outline to fall back on), and a monochrome image (EBDT's format 1), which is not
    /// read. The constant-size formats pad the shorter of their two images (the second is the first mirrored).
    /// </summary>
    /// <remarks>
    /// The tables are laid out as fontTools 4.63 compiles them (<c>E_B_L_C_.py</c>, <c>E_B_D_T_.py</c>,
    /// <c>C_B_D_T_.py</c>), so that fontTools reads the font and writes it back byte for byte: the strikes' size
    /// records, then each strike's index subtable array followed by its subtables; the image data strike by strike and
    /// subtable by subtable, each subtable's offsets from the start of its own images.
    /// </remarks>
    private static byte[] Cbdt()
    {
        (string, TrueTypeGlyph)[] glyphs =
        [
            (".notdef", TrueTypeGlyph.Empty),
            .. s_cbdtGlyphs.Select(g => (g.Name, g.Outline is var (x0, y0, x1, y1) ? TrueTypeGlyph.Rectangle(x0, y0, x1, y1) : TrueTypeGlyph.Empty)),
        ];
        var metrics = s_cbdtGlyphs.ToDictionary(g => g.Name, g => (1000, g.Outline?.X0 ?? 0));
        metrics[".notdef"] = (1000, 0);
        var builder = TrueType("Cis CBDT", glyphs, Letters('A', s_cbdtGlyphs.Select(g => g.Name)), metrics);

        // CBDT: each strike's images, subtable by subtable, those of the constant-size formats padded to the largest.
        var cbdt = new ByteWriter().U16(3).U16(0);
        var located = new List<List<(int[] Ids, (int Start, int End)[] Locations, int ImageSize)>>();
        foreach (var (ppem, colors) in s_sbixStrikes)
        {
            var strike = new List<(int[], (int, int)[], int)>();
            foreach (var (indexFormat, imageFormat, names) in s_cbdtSubtables)
            {
                var records = names.Select(name => (Id: builder.Gid(name), Data: CbdtRecord(name, imageFormat, ppem, colors))).Where(r => r.Data is not null).ToList();
                var imageSize = indexFormat is 2 or 5 ? records.Max(r => r.Data!.Length) : 0;
                var locations = new List<(int, int)>();
                foreach (var (_, data) in records)
                {
                    var start = cbdt.Length;
                    cbdt.Bytes(data).Zeros(imageSize > 0 ? imageSize - data!.Length : 0);
                    locations.Add((start, cbdt.Length));
                }
                strike.Add(([.. records.Select(r => r.Id)], [.. locations], imageSize));
            }
            located.Add(strike);
        }

        // CBLC: the size records, then each strike's array of index subtable records and its subtables.
        var dataSize = 8 + 48 * s_sbixStrikes.Length;
        var sizes = new ByteWriter();
        var arrays = new ByteWriter();
        for (var s = 0; s < s_sbixStrikes.Length; s++)
        {
            var ppem = s_sbixStrikes[s].Ppem;
            var arrayOffset = dataSize;
            dataSize += 8 * located[s].Count;
            var records = new ByteWriter();
            var subtables = new ByteWriter();
            for (var i = 0; i < located[s].Count; i++)
            {
                var (indexFormat, imageFormat, names) = s_cbdtSubtables[i];
                var (ids, locations, imageSize) = located[s][i];
                var subtable = CbdtIndexSubtable(indexFormat, imageFormat, ids, locations, imageSize, CbdtBearings(names[0], ppem), ppem);
                records.U16(ids.Min()).U16(ids.Max()).U32(dataSize - arrayOffset);
                subtables.Bytes(subtable);
                dataSize += subtable.Length;
            }
            var width = ppem * 3 / 4;
            sizes.U32(arrayOffset).U32(dataSize - arrayOffset).U32(located[s].Count).U32(0);
            // Line metrics, horizontal and vertical: ascender, descender and the widest image; the rest unset.
            sizes.I8(ppem * 4 / 5).I8(-(ppem / 5)).U8(width).Zeros(9);
            sizes.I8(width / 2).I8(-(width / 2)).U8(ppem).Zeros(9);
            sizes.U16(located[s].Min(l => l.Ids.Min())).U16(located[s].Max(l => l.Ids.Max())).U8(ppem).U8(ppem).U8(32).I8(1);
            arrays.Bytes(records.ToArray()).Bytes(subtables.ToArray());
        }
        var cblc = new ByteWriter().U16(3).U16(0).U32(s_sbixStrikes.Length).Bytes(sizes.ToArray()).Bytes(arrays.ToArray());

        builder.SetTable("CBDT", cbdt.ToArray());
        builder.SetTable("CBLC", cblc.ToArray());
        return builder.Build();
    }

    /// <summary>
    /// A glyph's record in a strike in <paramref name="imageFormat"/>, or null when it has no image there: its metrics
    /// (in formats 17, 18 and 1) and its image, a PNG behind its length (17, 18, 19) or a monochrome bitmap (1).
    /// </summary>
    private static byte[]? CbdtRecord(string name, int imageFormat, int ppem, (byte R, byte G, byte B)[] colors)
    {
        if (name == "empty" || (name == "only_small" && ppem != 20)) return null;
        var (bearingX, bearingY) = CbdtBearings(name, ppem);
        var record = new ByteWriter();
        if (imageFormat == 1)
        {
            // Eight rows of a byte each, alternating stripes.
            record.U8(8).U8(8).I8(bearingX).I8(bearingY).U8(9);
            for (var row = 0; row < 8; row++) record.U8(row % 2 == 0 ? 0xAA : 0x55);
            return record.ToArray();
        }
        var image = StrikeImage(ppem, colors, mirrored: name.EndsWith("_mirrored", StringComparison.Ordinal));
        if (name.StartsWith("corrupt", StringComparison.Ordinal)) image = image[..40];
        var (width, height) = (ppem * 3 / 4, ppem);
        if (imageFormat == 17) record.U8(height).U8(width).I8(bearingX).I8(bearingY).U8(width + 2);
        else if (imageFormat == 18) record.U8(height).U8(width).I8(bearingX).I8(bearingY).U8(width + 2).I8(-(width / 2)).I8(ppem / 10).U8(height + 2);
        return record.U32(image.Length).Bytes(image).ToArray();
    }

    /// <summary>
    /// Where a glyph's image lies in a strike: its top-left corner's distance right of the origin and above the
    /// baseline, in pixels. Format 19's glyphs share their index subtable's metrics, so they share their bearings.
    /// </summary>
    private static (int X, int Y) CbdtBearings(string name, int ppem) => name switch
    {
        "plain" or "corrupt" or "shadowed" => (ppem / 10, ppem * 4 / 5),
        "boxed" or "corrupt_boxed" or "only_small" or "empty" => (0, ppem),
        "big" => (-(ppem / 20), ppem * 9 / 10),
        "big_low" => (ppem / 5, -(ppem / 10)),
        "same" or "same_mirrored" => (ppem / 20, ppem * 3 / 4),
        "sparse" or "sparse_mirrored" => (0, ppem / 2),
        "sparse_same" or "sparse_same_mirrored" => (ppem / 5, ppem),
        "mono" => (0, 8),
        _ => throw new GeneratorException($"no bearings for '{name}'"),
    };

    /// <summary>
    /// An index subtable for the glyphs <paramref name="ids"/> whose images lie at <paramref name="locations"/> in CBDT,
    /// compiled as fontTools compiles each format: offsets relative to the first image, the ranges' glyphs without an
    /// image given empty ones, 2-byte offsets and glyph ids padded to four bytes.
    /// </summary>
    private static byte[] CbdtIndexSubtable(int indexFormat, int imageFormat, int[] ids, (int Start, int End)[] locations, int imageSize, (int X, int Y) bearings, int ppem)
    {
        var imageData = locations[0].Start;
        var subtable = new ByteWriter().U16(indexFormat).U16(imageFormat).U32(imageData);
        var (width, height) = (ppem * 3 / 4, ppem);
        ByteWriter BigMetrics() => subtable.U8(height).U8(width).I8(bearings.X).I8(bearings.Y).U8(width + 2).I8(-(width / 2)).I8(ppem / 10).U8(height + 2);
        switch (indexFormat)
        {
            case 1 or 3:
                // Every glyph of the range, a glyph without an image at the start of the next one's.
                var offsets = new List<int> { locations[0].Start - imageData };
                var next = 0;
                for (var id = ids[0]; id <= ids[^1]; id++)
                {
                    offsets.Add((id == ids[next] ? locations[next++].End : locations[next].Start) - imageData);
                }
                foreach (var offset in offsets)
                {
                    if (indexFormat == 1) subtable.U32(offset);
                    else subtable.U16(offset);
                }
                if (indexFormat == 3 && offsets.Count % 2 == 1) subtable.U16(0);
                break;
            case 2:
                subtable.U32(imageSize);
                BigMetrics();
                break;
            case 4:
                subtable.U32(ids.Length);
                for (var i = 0; i < ids.Length; i++) subtable.U16(ids[i]).U16(locations[i].Start - imageData);
                subtable.U16(0).U16(locations[^1].End - imageData);
                break;
            case 5:
                subtable.U32(imageSize);
                BigMetrics();
                subtable.U32(ids.Length);
                foreach (var id in ids) subtable.U16(id);
                if (ids.Length % 2 == 1) subtable.U16(0);
                break;
        }
        return subtable.ToArray();
    }
}
