using System.Numerics;
using Cis.Graphics;

namespace Cis.Rendering.Software;

/// <summary>
/// Everything a blurred shadow mask's bytes depend on: the window it covers (its size), the transform from the shape's
/// space to the window's pixels, the grown shape and its corners, and the blur. Two draws with equal keys rasterize
/// the same outline into the same canvas and blur it alike, so they give the same mask.
/// </summary>
internal readonly record struct ShadowMaskKey(int Width, int Height, Matrix3x2 Transform, Rect Shape, CornerRadius Radius, float SigmaX, float SigmaY);

/// <summary>
/// Blurred shadow masks kept across frames: a shadow is rasterized and blurred whole whenever any of it is drawn, so a
/// frame whose damage touches a large shadow would otherwise blur all of it again.
/// </summary>
/// <remarks>
/// A mask is kept only when its key is offered a second time while still among the recent keys: a still shadow is
/// kept from its second frame, and one whose geometry animates, whose key changes every frame, is never kept, so it
/// costs no allocation (the renderer's steady state allocates nothing). Kept masks are bounded by a byte budget,
/// least recently used first out.
/// </remarks>
internal sealed class ShadowMasks
{
    /// <summary>Memory budget of the kept masks, in bytes.</summary>
    private const long Budget = 32L << 20;

    private readonly LruCache<ShadowMaskKey, byte[]> _kept = new(Budget, null);
    // The keys offered most recently and not kept, oldest overwritten first.
    private readonly ShadowMaskKey[] _recent = new ShadowMaskKey[64];
    private int _recentCount;
    private int _recentNext;

    public bool TryGet(in ShadowMaskKey key, out byte[] mask) => _kept.TryGet(key, out mask!);

    /// <summary>A mask just made for <paramref name="key"/>: kept if the key was offered recently, otherwise noted.</summary>
    public void Offer(in ShadowMaskKey key, ReadOnlySpan<byte> mask)
    {
        var index = Array.IndexOf(_recent, key, 0, _recentCount);
        if (index < 0)
        {
            _recent[_recentNext] = key;
            _recentNext = (_recentNext + 1) % _recent.Length;
            _recentCount = Math.Min(_recentCount + 1, _recent.Length);
            return;
        }
        // Kept now, so no longer recent: an invalid key never matches a real draw's window size.
        _recent[index] = default;
        if (mask.Length <= Budget) _kept.Add(key, mask.ToArray(), mask.Length);
    }

    public void Clear()
    {
        _kept.Clear();
        Array.Clear(_recent);
        _recentCount = _recentNext = 0;
    }
}
