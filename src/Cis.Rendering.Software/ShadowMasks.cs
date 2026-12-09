using System.Numerics;

namespace Cis.Rendering.Software;

/// <summary>
/// Everything a blurred shadow mask's bytes depend on: the window it covers (its size), the transform from the shape's
/// space to the window's pixels, the grown shape and its corners, the blur, and the box left out of it (empty when
/// none is). Two draws with equal keys rasterize the same outlines into the same canvas and blur them alike, so they
/// give the same mask.
/// </summary>
/// <remarks>
/// The box is a key of its own: it cannot be told from the shape, as a box moved by the shadow's offset casts the same
/// shape from another place.
/// </remarks>
internal readonly record struct ShadowMaskKey(
    int Width, int Height, Matrix3x2 Transform, Rect Shape, CornerRadius Radius, float SigmaX, float SigmaY, Rect Cut, CornerRadius CutRadius);

/// <summary>
/// Blurred shadow masks kept across frames: a shadow is rasterized and blurred whole whenever any of it is drawn, so a
/// frame whose damage touches a large shadow would otherwise blur all of it again.
/// </summary>
/// <remarks>
/// <para>
/// A mask is kept only when its key is offered a second time while still among the recent keys: a still shadow is
/// kept from its second frame, and one whose geometry animates, whose key changes every frame, is never kept.
/// </para>
/// <para>
/// Kept masks live in a few slots, each with a buffer at least as long as its mask, whose buffers together stay within
/// a byte budget. A mask to keep goes into a new buffer while the budget (and the number of slots) has room for it;
/// else over the least recently used mask whose buffer is long enough. Only
/// a mask longer than every buffer held takes a new buffer once the budget is spent, giving up the least recently used
/// buffers to make room. Between two such masks, each longer than the last, buffers are only added, while the budget
/// has room; so any repeating sequence of shadows, even one whose masks together far exceed the budget (each kept,
/// each pushing out one needed soon), settles into reusing the same buffers, and the renderer's steady state
/// allocates nothing.
/// </para>
/// </remarks>
internal sealed class ShadowMasks
{
    /// <summary>Memory budget of the kept masks' buffers, in bytes.</summary>
    internal const long Budget = 32L << 20;

    /// <summary>Most slots held: a window has a handful of distinct still shadows, and finding a slot scans them all.</summary>
    internal const int MaxSlots = 64;

    private readonly Dictionary<ShadowMaskKey, int> _index = new();
    private Slot[] _slots = new Slot[8];
    private int _slotCount;
    // The bytes of every slot's buffer, holding a mask or not.
    private long _bytes;
    // Ticks on every use, so a slot's last use orders it.
    private long _clock;
    // The keys offered most recently and not kept, oldest overwritten first.
    private readonly ShadowMaskKey[] _recent = new ShadowMaskKey[64];
    private int _recentCount;
    private int _recentNext;

    /// <summary>The bytes of the buffers held, which never exceed <see cref="Budget"/>.</summary>
    internal long Bytes => _bytes;

    /// <summary>The kept mask of <paramref name="key"/>, at the start of <paramref name="mask"/> (which may be longer).</summary>
    public bool TryGet(in ShadowMaskKey key, out byte[] mask)
    {
        if (!_index.TryGetValue(key, out var slot))
        {
            mask = [];
            return false;
        }
        _slots[slot].LastUse = ++_clock;
        mask = _slots[slot].Buffer;
        return true;
    }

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
        // Kept now, so no longer recent: an empty key never matches a real draw, whose window is never empty.
        _recent[index] = default;
        if (mask.Length > Budget || _index.ContainsKey(key)) return;
        var slot = SlotFor(mask.Length);
        mask.CopyTo(_slots[slot].Buffer);
        _slots[slot].Key = key;
        _slots[slot].Kept = true;
        _slots[slot].LastUse = ++_clock;
        _index.Add(key, slot);
    }

    public void Clear()
    {
        _index.Clear();
        Array.Clear(_slots);
        _slotCount = 0;
        _bytes = 0;
        Array.Clear(_recent);
        _recentCount = _recentNext = 0;
    }

    /// <summary>A slot holding no mask, with a buffer of at least <paramref name="length"/> bytes, within the budget.</summary>
    /// <remarks>Outside this method, a slot has a buffer exactly when it holds a mask.</remarks>
    private int SlotFor(int length)
    {
        // The least recently used mask whose buffer is long enough, a slot with no mask (nor buffer), and the least
        // recently used mask of all.
        int roomy = -1, bare = -1, oldest = -1;
        for (var i = 0; i < _slotCount; i++)
        {
            ref var s = ref _slots[i];
            if (!s.Kept)
            {
                bare = i;
                continue;
            }
            if (s.Buffer.Length >= length && (roomy < 0 || s.LastUse < _slots[roomy].LastUse)) roomy = i;
            if (oldest < 0 || s.LastUse < _slots[oldest].LastUse) oldest = i;
        }
        var canAdd = bare >= 0 || _slotCount < MaxSlots;
        if (roomy >= 0 && (_bytes + length > Budget || !canAdd))
        {
            Empty(roomy);
            return roomy;
        }

        // A new buffer: in a slot without one, else a new slot, else in place of the least recently used mask.
        int slot;
        if (bare >= 0)
        {
            slot = bare;
        }
        else if (_slotCount < MaxSlots)
        {
            if (_slotCount == _slots.Length) Array.Resize(ref _slots, _slots.Length * 2);
            slot = _slotCount++;
            _slots[slot] = new Slot { Buffer = [] };
        }
        else
        {
            slot = oldest;
            Release(slot);
        }
        // Terminates: the mask fits the budget, and the bytes held are those of masks that can all be given up.
        while (_bytes + length > Budget) Release(LeastRecentlyUsed());
        _slots[slot].Buffer = new byte[length];
        _bytes += length;
        return slot;
    }

    /// <summary>The slot of the least recently used mask.</summary>
    private int LeastRecentlyUsed()
    {
        var oldest = -1;
        for (var i = 0; i < _slotCount; i++)
        {
            if (_slots[i].Kept && (oldest < 0 || _slots[i].LastUse < _slots[oldest].LastUse)) oldest = i;
        }
        return oldest;
    }

    /// <summary>Forgets the slot's mask, keeping its buffer.</summary>
    private void Empty(int slot)
    {
        ref var s = ref _slots[slot];
        if (s.Kept) _index.Remove(s.Key);
        s.Kept = false;
        s.Key = default;
    }

    /// <summary>Forgets the slot's mask and gives up its buffer.</summary>
    private void Release(int slot)
    {
        Empty(slot);
        _bytes -= _slots[slot].Buffer.Length;
        _slots[slot].Buffer = [];
    }

    private struct Slot
    {
        public ShadowMaskKey Key;
        public byte[] Buffer;
        public bool Kept;
        public long LastUse;
    }
}
