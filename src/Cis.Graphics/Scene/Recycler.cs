namespace Cis.Graphics;

/// <summary>
/// Reuses the display lists and glyph runs a producer of frames no longer draws, once no renderer can still be
/// reading them, so that frames drawing something new (text broken into other lines, a list's rows showing other
/// items) need not allocate; and gives the video frames it no longer draws back to their surfaces then, to be written
/// again (<see cref="DrawingContext.Release(VideoFrame)"/>).
/// </summary>
/// <remarks>
/// <para>
/// A producer gives the <see cref="DrawingContext"/> it records with a recycler, and calls <see cref="NextFrame"/>
/// as it starts producing each frame. While producing a frame it releases what it no longer draws
/// (<see cref="DrawingContext.Release(DisplayList)"/>, <see cref="DrawingContext.Release(GlyphRun)"/>), and records
/// and makes glyph runs with the context, which takes them from here when it can.
/// </para>
/// <para>
/// What is released while producing a frame may still be held by the scene of the frame before, which a render
/// thread may be drawing meanwhile, so it is reused only from the frame after: platforms guarantee that when a frame is
/// produced, renderers are done with every scene except the one produced just before it (see
/// <c>IViewHandler.OnFrame</c>). Renderers keep nothing a scene references after rendering it and never key a cache by
/// a list's or a run's identity, so a reused object is new to them. Releasing hands the object over: the producer
/// must not draw it again, nor draw a list that holds it in a later frame. A producer must release only while
/// producing a frame, and only into the recycler of the context that drew the object, whose frames are those of the
/// scenes that may hold it.
/// </para>
/// <para>
/// What is reused is first emptied, when it becomes free, so a scene that wrongly still held it would draw nothing
/// rather than what it drew before. A recycler keeps at most <see cref="Capacity"/> objects of each kind, and none
/// with room for more than a few thousand operations or glyphs; others are left to the garbage collector, which is
/// always safe. Not thread-safe: the producer's thread uses it.
/// </para>
/// </remarks>
public sealed class Recycler
{
    /// <summary>How many objects of each kind a recycler keeps by default.</summary>
    public const int DefaultCapacity = 1024;

    // Objects with room for more than this are left to the garbage collector, so a burst of big ones isn't kept.
    private const int MaxKeptLength = 4096;

    // How many free objects to look through for one with room enough, before taking one that must grow.
    private const int FitSearch = 32;

    private readonly Pool<DisplayList> _lists;
    private readonly Pool<GlyphRun> _runs;

    // Video frames let go while producing this frame, given back to their surfaces at the next: all of them, never
    // left to the garbage collector, so that a stream's buffers are reused.
    private VideoFrame[] _frames = [];
    private int _frameCount;

    /// <param name="capacity">How many objects of each kind to keep at most.</param>
    public Recycler(int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        Capacity = capacity;
        _lists = new Pool<DisplayList>(capacity);
        _runs = new Pool<GlyphRun>(capacity);
    }

    /// <summary>How many objects of each kind are kept at most.</summary>
    public int Capacity { get; }

    /// <summary>How many display lists are ready to reuse now.</summary>
    public int FreeDisplayLists => _lists.FreeCount;

    /// <summary>How many glyph runs are ready to reuse now.</summary>
    public int FreeGlyphRuns => _runs.FreeCount;

    /// <summary>
    /// Starts producing a frame: what was released while producing the one before is no longer read by any renderer,
    /// and is reused from now on.
    /// </summary>
    public void NextFrame()
    {
        foreach (var list in _lists.Advance()) list.Clear();
        foreach (var run in _runs.Advance()) run.Clear();
        for (var i = 0; i < _frameCount; i++) _frames[i].Surface.Return(_frames[i]);
        Array.Clear(_frames, 0, _frameCount);
        _frameCount = 0;
    }

    /// <summary>How many video frames let go wait for the next frame to go back to their surfaces.</summary>
    public int PendingVideoFrames => _frameCount;

    internal void Release(VideoFrame frame)
    {
        if (_frameCount == _frames.Length) Array.Resize(ref _frames, Math.Max(4, _frames.Length * 2));
        _frames[_frameCount++] = frame;
    }

    internal void Release(DisplayList list)
    {
        if (ReferenceEquals(list, DisplayList.Empty)) return;
        if (list.IsReleased) throw new InvalidOperationException("The display list was released already.");
        if (list.Capacity > MaxKeptLength || !_lists.TryRelease(list)) return;
        list.IsReleased = true;
    }

    internal void Release(GlyphRun run)
    {
        if (run.IsReleased) throw new InvalidOperationException("The glyph run was released already.");
        if (run.Capacity > MaxKeptLength || !_runs.TryRelease(run)) return;
        run.IsReleased = true;
    }

    /// <summary>A free list with room for <paramref name="count"/> operations if there is one, else any free list.</summary>
    internal DisplayList? TakeDisplayList(int count)
    {
        var free = _lists.Free;
        var i = free.Length - 1;
        // A recycled object grows to what it holds: taking one with room already keeps frames that need objects of
        // other sizes from making them grow again and again.
        for (var j = i; j >= Math.Max(0, free.Length - FitSearch); j--)
        {
            if (free[j].Capacity < count) continue;
            i = j;
            break;
        }
        if (i < 0) return null;
        var list = _lists.Take(i);
        list.IsReleased = false;
        return list;
    }

    /// <summary>A free run with room for <paramref name="count"/> glyphs if there is one, else any free run.</summary>
    internal GlyphRun? TakeGlyphRun(int count)
    {
        var free = _runs.Free;
        var i = free.Length - 1;
        for (var j = i; j >= Math.Max(0, free.Length - FitSearch); j--)
        {
            if (free[j].Capacity < count) continue;
            i = j;
            break;
        }
        if (i < 0) return null;
        var run = _runs.Take(i);
        run.IsReleased = false;
        return run;
    }

    /// <summary>Objects released in the frame being produced, and those free to reuse.</summary>
    private sealed class Pool<T>(int capacity) where T : class
    {
        private T[] _released = [];
        private int _releasedCount;
        private T[] _free = [];
        private int _freeCount;

        public int FreeCount => _freeCount;

        public ReadOnlySpan<T> Free => _free.AsSpan(0, _freeCount);

        public bool TryRelease(T item)
        {
            if (_releasedCount + _freeCount >= capacity) return false;
            if (_releasedCount == _released.Length) Array.Resize(ref _released, Math.Max(16, _released.Length * 2));
            _released[_releasedCount++] = item;
            return true;
        }

        /// <summary>Takes the free object at <paramref name="index"/>, moving the last one into its place.</summary>
        public T Take(int index)
        {
            var item = _free[index];
            _free[index] = _free[--_freeCount];
            _free[_freeCount] = null!;
            return item;
        }

        /// <summary>Moves what was released to the free objects; returns those it moved.</summary>
        public ReadOnlySpan<T> Advance()
        {
            if (_freeCount + _releasedCount > _free.Length) Array.Resize(ref _free, Math.Max(16, Math.Max(_freeCount + _releasedCount, _free.Length * 2)));
            var moved = _free.AsSpan(_freeCount, _releasedCount);
            _released.AsSpan(0, _releasedCount).CopyTo(moved);
            _released.AsSpan(0, _releasedCount).Clear();
            _freeCount += _releasedCount;
            _releasedCount = 0;
            return moved;
        }
    }
}
