using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;

namespace Cis.Text;

/// <summary>
/// The <c>sbix</c> table: color bitmap glyphs (PNG images) in strikes designed for particular sizes, as Apple's color
/// emoji use.
/// </summary>
/// <remarks>
/// <para>
/// The table's structure is checked when the face loads, and each glyph is classified by its records' types alone: it
/// has a bitmap when some strike holds a PNG record for it, directly or through <c>dupe</c> and <c>flip</c>
/// references. Images are decoded only when drawn. One that fails to decode is skipped for the next strike, and when
/// none decodes the glyph falls back to its outline, as CoreText does; other graphic types (JPEG, TIFF, PDF) are not
/// read, so a glyph with only those draws its outline too.
/// </para>
/// <para>
/// Placement follows the specification, which CoreText agrees with: an image's bottom-left corner sits at its
/// record's origin offset, in the strike's pixels, from the glyph's origin, or, when the glyph has an outline, from
/// the outline's bottom-left corner (xMin, yMin). Records reached through a reference use the target's offsets.
/// </para>
/// <para>
/// <c>flip</c> is Apple's: the referenced glyph's image mirrored left to right in place.
/// </para>
/// <para>
/// Every strike holds an offset for every glyph, and strikes may not overlap, so the table spends four bytes on each
/// glyph in each strike: classifying the glyphs costs the table's size, as does bounding all of them. One glyph,
/// though, may be in a great many strikes of a font of few glyphs, and drawing it would look in each one that lacks it
/// on the way to the next that has it, every time it is drawn. So the strikes that have an image for a glyph are found
/// once, when it is first drawn or bounded, and kept (<see cref="Located"/>): drawing it again tries at most
/// <see cref="StrikeOrder.MaxAttempts"/> of them, however many strikes the table has.
/// </para>
/// </remarks>
internal sealed class ColorBitmaps : IBitmapGlyphs
{
    /// <summary>How many <c>dupe</c> and <c>flip</c> references may lead to an image; a longer chain, or a cycle, has none.</summary>
    public const int MaxReferences = 8;

    private const ushort DrawOutlinesFlag = 2;

    private static readonly uint s_png = Tags.Make("png ");
    private static readonly uint s_dupe = Tags.Make("dupe");
    private static readonly uint s_flip = Tags.Make("flip");

    private readonly FontBytes _sbix;
    private readonly int _glyphCount;

    /// <summary>The strikes' offsets in the table, ordered by size.</summary>
    private readonly long[] _strikes;
    private readonly ushort[] _ppems;

    /// <summary>For each glyph, whether some strike resolves it to a PNG record.</summary>
    private readonly bool[] _hasBitmap;

    /// <summary>For each glyph found so far, the strikes (indices in size order) that resolve it to a PNG record.</summary>
    private readonly int[]?[] _located;

    /// <summary>
    /// Reads the table, or returns null when its version is not one this reads. Throws
    /// <see cref="InvalidFontException"/> when its structure is malformed: data past its end, strikes that overlap,
    /// or glyph data offsets out of order.
    /// </summary>
    public static ColorBitmaps? Read(FontBytes sbix, int glyphCount)
    {
        if (sbix.Length < 8) InvalidFontException.Throw("The sbix table is too short.");
        return sbix.U16(0) == 1 ? new ColorBitmaps(sbix, glyphCount) : null;
    }

    private ColorBitmaps(FontBytes sbix, int glyphCount)
    {
        _sbix = sbix;
        _glyphCount = glyphCount;
        DrawsOutlines = (sbix.U16(2) & DrawOutlinesFlag) != 0;

        var count = sbix.U32(4);
        sbix.CheckArray(8, count, 4, "sbix strike offsets");
        var strikes = new long[count];
        var headerSize = 4 + (4L * (glyphCount + 1));
        for (var i = 0; i < count; i++)
        {
            var strike = sbix.U32(8 + (4L * i));
            sbix.CheckArray(strike, 1, headerSize, "sbix strike");
            strikes[i] = strike;
        }

        // Strike headers may not overlap: then the work classifying glyphs, and the strikes a glyph can try, are
        // bounded by the table's size, where aliased offsets could repeat one strike without limit.
        Array.Sort(strikes);
        for (var i = 1; i < strikes.Length; i++)
        {
            if (strikes[i] - strikes[i - 1] < headerSize) InvalidFontException.Throw("The sbix strikes overlap.");
        }
        foreach (var strike in strikes)
        {
            var previous = sbix.U32(strike + 4);
            for (var g = 1; g <= glyphCount; g++)
            {
                var next = sbix.U32(strike + 4 + (4L * g));
                if (next < previous) InvalidFontException.Throw("The sbix glyph data offsets are out of order.");
                previous = next;
            }
            if (!sbix.Contains(strike, previous)) InvalidFontException.Throw("The sbix glyph data runs past the end of the table.");
        }
        // A strike for 0 pixels per em gives its images no size: it has none to draw.
        _strikes = Array.FindAll(strikes, strike => sbix.U16(strike) > 0);
        _ppems = Array.ConvertAll(_strikes, strike => sbix.U16(strike));
        Array.Sort(_ppems, _strikes);

        _located = new int[]?[glyphCount];
        _hasBitmap = new bool[glyphCount];
        for (var g = 0; g < glyphCount; g++)
        {
            foreach (var strike in _strikes)
            {
                if (!Resolve(strike, (ushort)g, out _, out _)) continue;
                _hasBitmap[g] = true;
                break;
            }
        }
    }

    /// <summary>Images are placed from the outline's bottom-left corner.</summary>
    public bool PlacesFromOutline => true;

    /// <summary>Whether the table's flags ask for the outline to be drawn over the bitmap (bit 1).</summary>
    public bool DrawsOutlines { get; }

    public bool HasBitmap(ushort glyphId) => glyphId < _glyphCount && _hasBitmap[glyphId];

    /// <summary>
    /// Draws the glyph's image from the strike that suits <paramref name="pixelsPerEm"/>. Strikes whose image fails to
    /// decode give way to the next suitable one, up to <see cref="StrikeOrder.MaxAttempts"/>. Returns false, writing
    /// nothing, when no image was drawn.
    /// </summary>
    /// <param name="origin">The glyph's outline's bottom-left corner, or the origin for a glyph without one.</param>
    public bool Emit(ushort glyphId, float pixelsPerEm, float unitsPerEm, Point origin, IColorGlyphSink sink)
    {
        if (!HasBitmap(glyphId)) return false;
        // The strikes in order of preference, skipping those without an image for the glyph: the located ones from
        // the first preferred onwards, then those before it.
        var located = Located(glyphId);
        var first = StrikeOrder.Start(located, StrikeOrder.Preferred(_ppems, pixelsPerEm));
        for (var n = 0; n < located.Length && n < StrikeOrder.MaxAttempts; n++)
        {
            var i = located[StrikeOrder.Candidate(first, n, located.Length)];
            if (!Resolve(_strikes[i], glyphId, out var record, out var mirrored)) continue;
            if (!PngDecoder.TryDecode(Image(record), out var image, ColorGlyphRasterizer.MaxPixels, applyOrientation: false)) continue;
            var destination = Place(record, image.Width, image.Height, unitsPerEm / _ppems[i], origin);
            if (mirrored)
            {
                // Mirror about the image's vertical center line: x -> 2c - x.
                var center = destination.X + (destination.Width / 2);
                sink.PushTransform(new Matrix3x2(-1, 0, 0, 1, 2 * center, 0));
                sink.DrawImage(image, destination);
                sink.PopTransform();
            }
            else
            {
                sink.DrawImage(image, destination);
            }
            return true;
        }
        return false;
    }

    /// <summary>
    /// The union of where the glyph's images lie in every strike, in font units with y up; empty when it has none
    /// whose size can be read. Mirroring keeps an image in place, so it does not change the bounds.
    /// </summary>
    public Rect Bounds(ushort glyphId, float unitsPerEm, Point origin)
    {
        var bounds = Rect.Empty;
        if (!HasBitmap(glyphId)) return bounds;
        foreach (var i in Located(glyphId))
        {
            if (!Resolve(_strikes[i], glyphId, out var record, out _) || !PngDecoder.TryReadSize(Image(record), out var width, out var height, applyOrientation: false)) continue;
            var placed = Place(record, width, height, unitsPerEm / _ppems[i], origin);
            bounds = bounds.IsEmpty ? placed : bounds.Union(placed);
        }
        return bounds;
    }

    /// <summary>
    /// Where the image of <paramref name="record"/> lies: from its origin offset, <paramref name="unitsPerPixel"/>
    /// font units to each of the strike's pixels.
    /// </summary>
    private Rect Place(PngRecord record, int width, int height, float unitsPerPixel, Point origin)
    {
        var left = origin.X + (_sbix.I16(record.Offset) * unitsPerPixel);
        var bottom = origin.Y + (_sbix.I16(record.Offset + 2) * unitsPerPixel);
        return new Rect(left, bottom, width * unitsPerPixel, height * unitsPerPixel);
    }

    /// <summary>
    /// The strikes, by their indices in size order, that resolve the glyph to a PNG record: found on first use and kept.
    /// Threads racing on one glyph find the same strikes, so whichever list is kept is right.
    /// </summary>
    private int[] Located(ushort glyphId)
    {
        if (Volatile.Read(ref _located[glyphId]) is { } known) return known;
        var located = new List<int>();
        for (var i = 0; i < _strikes.Length; i++)
        {
            if (Resolve(_strikes[i], glyphId, out _, out _)) located.Add(i);
        }
        var list = located.ToArray();
        Volatile.Write(ref _located[glyphId], list);
        return list;
    }

    /// <summary>The image data of a PNG record: what follows its 8-byte header.</summary>
    private ReadOnlySpan<byte> Image(PngRecord record) => _sbix.Span.Slice((int)record.Offset + 8, record.Length - 8);

    /// <summary>
    /// Follows the glyph's record in one strike through <c>dupe</c> and <c>flip</c> references to a PNG record.
    /// Returns false when there is none: no data, another graphic type, a reference to a glyph that does not exist, or
    /// more than <see cref="MaxReferences"/> references (which a cycle always is).
    /// </summary>
    private bool Resolve(long strike, ushort glyphId, out PngRecord record, out bool mirrored)
    {
        mirrored = false;
        for (var hops = 0; hops <= MaxReferences; hops++)
        {
            // The offsets were checked to be in order and inside the table when it loaded.
            var start = strike + _sbix.U32(strike + 4 + (4L * glyphId));
            var end = strike + _sbix.U32(strike + 8 + (4L * glyphId));
            if (end - start < 8) break;
            var type = _sbix.U32(start + 4);
            if (type == s_png)
            {
                record = new PngRecord(start, (int)(end - start));
                return true;
            }
            if ((type != s_dupe && type != s_flip) || end - start < 10) break;
            var target = _sbix.U16(start + 8);
            if (target >= _glyphCount) break;
            if (type == s_flip) mirrored = !mirrored;
            glyphId = target;
        }
        record = default;
        return false;
    }

    /// <summary>A PNG glyph record: where it starts in the table, and its length with its header.</summary>
    private readonly record struct PngRecord(long Offset, int Length);
}
