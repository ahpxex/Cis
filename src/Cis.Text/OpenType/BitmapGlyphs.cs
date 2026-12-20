using System.Numerics;
using Cis.Graphics;

namespace Cis.Text;

/// <summary>
/// A table of color bitmap glyphs, PNG images in strikes designed for particular sizes, which a typeface draws in
/// place of a glyph's outline: Apple's <c>sbix</c> (<see cref="ColorBitmaps"/>) or Google's <c>CBLC</c> and
/// <c>CBDT</c> (<see cref="CbdtBitmaps"/>).
/// </summary>
/// <remarks>
/// Both are read the same way: which glyphs have a bitmap is known from the table's structure when the face loads,
/// images are decoded only when drawn, and a strike whose image cannot be drawn gives way to the next suitable one
/// (<see cref="StrikeOrder"/>). When none can be drawn the glyph falls back to its outline, if it has one.
/// </remarks>
internal interface IBitmapGlyphs
{
    /// <summary>
    /// Whether images are placed from the bottom-left corner of the glyph's outline (sbix), rather than from the
    /// glyph's origin alone (CBDT, whose metrics give each image's place).
    /// </summary>
    bool PlacesFromOutline { get; }

    /// <summary>Whether the table asks for the outline to be drawn over the bitmap.</summary>
    bool DrawsOutlines { get; }

    /// <summary>Whether some strike has a PNG image for the glyph, by the table's structure. Its image may still fail to decode.</summary>
    bool HasBitmap(ushort glyphId);

    /// <summary>
    /// Draws the glyph's image from the strike that suits <paramref name="pixelsPerEm"/> (see
    /// <see cref="StrikeOrder"/>). Returns false, writing nothing, when no image was drawn.
    /// </summary>
    /// <param name="origin">
    /// Where images are placed from, in font units: the outline's bottom-left corner when
    /// <see cref="PlacesFromOutline"/> and the glyph has an outline, else the glyph's origin.
    /// </param>
    bool Emit(ushort glyphId, float pixelsPerEm, float unitsPerEm, Point origin, IColorGlyphSink sink);

    /// <summary>
    /// The union of where the glyph's images lie in every strike, in font units with y up; empty when it has none
    /// whose size can be read.
    /// </summary>
    /// <param name="origin">Where images are placed from, as for <see cref="Emit"/>.</param>
    Rect Bounds(ushort glyphId, float unitsPerEm, Point origin);
}

/// <summary>
/// The order in which bitmap glyph tables try their strikes for a size: first the smallest strike at least that many
/// pixels per em, else the largest; then the larger strikes in increasing size, then the smaller ones in decreasing
/// size, as downscaling an image loses less than upscaling.
/// </summary>
internal static class StrikeOrder
{
    /// <summary>
    /// How many strikes drawing a glyph tries before giving up (and falling back to its outline), when their images
    /// fail to decode.
    /// </summary>
    public const int MaxAttempts = 4;

    /// <summary>
    /// The index, in <paramref name="ppems"/> (the strikes' sizes in increasing order, none empty), of the strike to try
    /// first for <paramref name="pixelsPerEm"/>. A size that is not a positive number (a degenerate transform) takes
    /// the largest strike.
    /// </summary>
    public static int Preferred(ReadOnlySpan<ushort> ppems, float pixelsPerEm)
    {
        if (!(pixelsPerEm > 0) || !float.IsFinite(pixelsPerEm)) return ppems.Length - 1;
        for (var i = 0; i < ppems.Length; i++)
        {
            if (ppems[i] >= pixelsPerEm) return i;
        }
        return ppems.Length - 1;
    }

    /// <summary>
    /// The <paramref name="n"/>th strike in order of preference after <paramref name="first"/>, of
    /// <paramref name="count"/>. <paramref name="first"/> may be <paramref name="count"/>, when no strike is at least
    /// the size: then the order runs from the largest down.
    /// </summary>
    public static int Candidate(int first, int n, int count) => first + n < count ? first + n : first - (n - (count - 1 - first));

    /// <summary>
    /// Where, in <paramref name="located"/> (some strikes' indices in increasing order), the order of preference starts
    /// for the strike <paramref name="preferred"/>: at the first located strike at least that one, so that
    /// <see cref="Candidate"/> over the located strikes takes them in the order it takes them among all strikes.
    /// </summary>
    public static int Start<T>(ReadOnlySpan<T> located, int preferred) where T : IBinaryInteger<T>
    {
        int low = 0, high = located.Length;
        while (low < high)
        {
            var mid = (low + high) >>> 1;
            if (int.CreateTruncating(located[mid]) < preferred) low = mid + 1;
            else high = mid;
        }
        return low;
    }
}
