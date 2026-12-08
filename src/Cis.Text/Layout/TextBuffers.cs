using System.Runtime.CompilerServices;

namespace Cis.Text;

/// <summary>
/// How the buffers that text layout and shaping keep between uses are sized: they grow to the longest text, and one
/// over <see cref="LargeBytes"/> that a use needs less than a quarter of is replaced by one of that use's length.
/// </summary>
/// <remarks>
/// Ordinary text keeps its buffers below <see cref="LargeBytes"/>, or within a quarter of what it needs, so its steady
/// state allocates nothing. A huge text once laid out (pasted into a text box, then deleted) would otherwise stay in
/// those buffers for good, a layout's and its thread's shared ones alike: a million characters kept about 230 MB.
/// Replacing them allocates only after such a text, and far less than laying it out cost; a text that alternates
/// between huge and small reallocates at each switch, which is small beside laying out the huge one again.
/// </remarks>
internal static class TextBuffers
{
    /// <summary>Bytes a buffer may hold before it is replaced when a use needs less than a quarter of it.</summary>
    public const int LargeBytes = 1 << 18;

    /// <summary>Whether a buffer of <paramref name="capacity"/> items is to be replaced for a use needing <paramref name="length"/>.</summary>
    public static bool Oversized<T>(int capacity, int length) => (long)capacity * Unsafe.SizeOf<T>() > LargeBytes && capacity / 4 > length;

    /// <summary>
    /// Makes <paramref name="array"/> hold at least <paramref name="length"/> items, growing it (keeping its items) or,
    /// when it is <see cref="Oversized{T}"/>, replacing it by an empty one of the length.
    /// </summary>
    public static void Fit<T>(ref T[] array, int length)
    {
        if (Oversized<T>(array.Length, length)) array = new T[length];
        else if (array.Length < length) Array.Resize(ref array, Math.Max(length, array.Length * 2));
    }

    /// <summary>Drops <paramref name="array"/> when it is <see cref="Oversized{T}"/> for a use of <paramref name="length"/> items, to grow again as needed.</summary>
    public static void Trim<T>(ref T[] array, int length)
    {
        if (Oversized<T>(array.Length, length)) array = [];
    }
}
