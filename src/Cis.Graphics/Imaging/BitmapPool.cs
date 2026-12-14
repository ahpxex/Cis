using System.Buffers;

namespace Cis.Graphics;

/// <summary>
/// The pixels of bitmaps of one size, reused for the frames of a stream (a screen recording, a video) so that a
/// steady stream doesn't allocate a frame's pixels for each frame: a frame is a new <see cref="Bitmap"/> whose pixels
/// are a buffer of the pool, written again for a later frame once nothing can show the earlier one.
/// </summary>
/// <remarks>
/// <para>
/// The producer (on any thread) <see cref="Rent"/>s a bitmap for each frame, filling its pixels, and holds it: it hands
/// the bitmap to whoever shows it, and <see cref="Return"/>s it once a later frame took its place. A buffer is written
/// again only once its bitmap was returned and nothing draws it: drawing a bitmap of a pool (in a
/// <see cref="DrawingContext"/>) holds it for as long as the display list or scene drawn into holds it, which is until
/// a <see cref="Recycler"/> empties the list (no renderer reads it any more) or the scene is filled again. A display
/// list never emptied (one left to the garbage collector) keeps its buffer from the pool for good, which then makes
/// another when one is needed: safe, at the cost of the allocation the pool saves.
/// </para>
/// <para>
/// So a frame's bitmap is the producer's while it holds it, and anyone's to draw meanwhile; once returned, it stays
/// valid as long as something draws it, and no longer: its pixels are then another frame's, and reading them
/// (<see cref="Bitmap.Pixels"/>) or drawing it throws once that frame took them. To keep a frame, copy it
/// (<c>new Bitmap(frame.Width, frame.Height, frame.Pixels)</c>) while it is valid. A bitmap never returned (a stream's
/// last frame once the stream ended) stays valid for good.
/// </para>
/// <para>
/// Each frame is a new <see cref="Bitmap"/> object, with an <see cref="Bitmap.Id"/> of its own, as its pixels are new;
/// the object is small, its pixels are the buffer. Renderers keep one GPU copy per buffer
/// (<see cref="Bitmap.TextureKey"/>), written again with each frame's pixels, not one per frame.
/// </para>
/// <para>
/// The pool keeps at most <see cref="Capacity"/> free buffers; more are made when the frames held and drawn need them,
/// and left to the garbage collector when returned beyond that. Thread-safe.
/// </para>
/// </remarks>
public sealed class BitmapPool : IDisposable
{
    private readonly Lock _lock = new();
    private readonly List<PooledPixels> _free = new();
    private bool _disposed;

    /// <param name="width">The bitmaps' width, in pixels.</param>
    /// <param name="height">The bitmaps' height, in pixels.</param>
    /// <param name="capacity">How many free buffers to keep at most.</param>
    public BitmapPool(int width, int height, int capacity = 4)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _ = checked(width * height * 4);
        Width = width;
        Height = height;
        Capacity = capacity;
    }

    /// <summary>The bitmaps' width, in pixels.</summary>
    public int Width { get; }

    /// <summary>The bitmaps' height, in pixels.</summary>
    public int Height { get; }

    /// <summary>How many free buffers the pool keeps at most.</summary>
    public int Capacity { get; }

    /// <summary>How many buffers the pool made so far: in a steady stream, it stops growing.</summary>
    public int Created { get; private set; }

    /// <summary>How many buffers are free now, ready for the next frame.</summary>
    public int FreeCount
    {
        get
        {
            lock (_lock) return _free.Count;
        }
    }

    /// <summary>
    /// A new bitmap for a frame, its pixels a free buffer (or a new one), written by <paramref name="fill"/> on the
    /// calling thread; the caller holds it until it <see cref="Return"/>s it. The span passed to
    /// <paramref name="fill"/> holds an earlier frame's pixels (or zeros) and must not be kept.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The pool was disposed.</exception>
    public Bitmap Rent<TState>(TState state, SpanAction<byte, TState> fill)
    {
        ArgumentNullException.ThrowIfNull(fill);
        PooledPixels buffer;
        int generation;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_free.Count > 0)
            {
                buffer = _free[^1];
                _free.RemoveAt(_free.Count - 1);
                buffer.IsFree = false;
            }
            else
            {
                buffer = new PooledPixels(this, new byte[Width * Height * 4], Bitmap.NextId());
                Created++;
            }
            // A bitmap the buffer made before is stale from now on: what still has it can neither draw nor read it.
            generation = ++buffer.Generation;
            buffer.Owned = true;
        }
        // Nothing holds the buffer now (it was free, so returned and not drawn), and no bitmap made before can take a
        // hold: it is the caller's alone to write.
        fill(buffer.Pixels, state);
        return new Bitmap(buffer, generation);
    }

    /// <summary>
    /// Gives back the caller's hold of <paramref name="bitmap"/>: its buffer is written for a later frame once nothing
    /// draws it. Returning a bitmap of a disposed pool lets its buffer go to the garbage collector instead.
    /// </summary>
    /// <exception cref="ArgumentException">The bitmap isn't one this pool rented.</exception>
    /// <exception cref="InvalidOperationException">The bitmap was returned already.</exception>
    public void Return(Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (bitmap.Pooled is not { } buffer || buffer.Pool != this) throw new ArgumentException("The bitmap isn't one this pool rented.", nameof(bitmap));
        lock (_lock)
        {
            if (!buffer.Owned || buffer.Generation != bitmap.Generation) throw new InvalidOperationException("The bitmap was returned already.");
            buffer.Owned = false;
            FreeIfUnused(buffer);
        }
    }

    /// <summary>
    /// Drops the free buffers; those still held or drawn go to the garbage collector once nothing has them. Bitmaps
    /// rented stay valid as long as they would have, and renting throws from now on.
    /// </summary>
    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            foreach (var buffer in _free) buffer.IsFree = false;
            _free.Clear();
        }
    }

    /// <summary>Adds a hold for drawing <paramref name="bitmap"/>, one of this pool's (see <see cref="Bitmap.Hold"/>).</summary>
    internal void Hold(Bitmap bitmap, PooledPixels buffer)
    {
        lock (_lock)
        {
            if (buffer.Generation != bitmap.Generation || (!buffer.Owned && buffer.Holds == 0))
            {
                throw new InvalidOperationException(
                    "The frame's pixels were given back to its pool for later frames (BitmapPool): a frame stays valid while its producer holds it or something draws it. Copy one to keep it.");
            }
            buffer.Holds++;
        }
    }

    /// <summary>Lets go of a hold <see cref="Hold"/> added.</summary>
    internal void Release(PooledPixels buffer)
    {
        lock (_lock)
        {
            buffer.Holds--;
            FreeIfUnused(buffer);
        }
    }

    private void FreeIfUnused(PooledPixels buffer)
    {
        if (buffer.Owned || buffer.Holds > 0 || buffer.IsFree || _disposed || _free.Count >= Capacity) return;
        buffer.IsFree = true;
        _free.Add(buffer);
    }
}

/// <summary>A pixel buffer of a <see cref="BitmapPool"/>, made into a bitmap for frame after frame.</summary>
internal sealed class PooledPixels(BitmapPool pool, byte[] pixels, int textureKey)
{
    public BitmapPool Pool { get; } = pool;
    public byte[] Pixels { get; } = pixels;

    /// <summary>What renderers key the buffer's GPU copy by, the same for every bitmap it makes.</summary>
    public int TextureKey { get; } = textureKey;

    // Guarded by the pool's lock.
    /// <summary>Which rent the buffer is on: the bitmap of that rent is the only one valid.</summary>
    public int Generation;

    /// <summary>Whether the producer holds the bitmap of this rent (it hasn't returned it).</summary>
    public bool Owned;

    /// <summary>How many display lists and scenes draw it.</summary>
    public int Holds;

    /// <summary>Whether it is in the pool's free list.</summary>
    public bool IsFree;
}
