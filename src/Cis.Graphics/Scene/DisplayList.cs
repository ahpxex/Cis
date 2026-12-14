namespace Cis.Graphics;

/// <summary>
/// An immutable, retained list of drawing operations, recorded with <see cref="DrawingContext.FinishDisplayList"/>.
/// </summary>
/// <remarks>
/// <para>
/// Retained lists are how frames stay cheap: each element keeps the list of its own drawing and records it again only
/// when its own appearance changes. A frame is then composed by drawing those lists with
/// <see cref="DrawingContext.DrawDisplayList(DisplayList, System.Numerics.Matrix3x2)"/>, which costs one operation per list rather than one per primitive.
/// A list should hold only its owner's drawing and not its children's, so a child that re-records never forces
/// its ancestors to re-record.
/// </para>
/// <para>
/// Everything a list references (paths, glyph runs, bitmaps, other lists) is immutable, so lists can be shared
/// between frames and rendered on another thread.
/// </para>
/// <para>
/// A list recorded by a context with a <see cref="Recycler"/> stays unchanged until it is released to it
/// (<see cref="DrawingContext.Release(DisplayList)"/>); the recycler then fills it again with another recording once
/// no renderer can still be reading it.
/// </para>
/// <para>
/// A list holds the frames of a <see cref="BitmapPool"/> it draws, so their pixels aren't reused, until a recycler
/// empties it; one left to the garbage collector holds them for good (their pool makes others meanwhile).
/// </para>
/// </remarks>
public sealed class DisplayList
{
    private SceneOp[] _ops;
    private int _count;
    // The pooled frames the list draws, held until it is emptied; null until it first draws one.
    private List<Bitmap>? _holds;

    internal DisplayList(SceneOp[] ops, Rect bounds, int primitiveCount, bool selfOverlapping)
    {
        _ops = ops;
        _count = ops.Length;
        Bounds = bounds;
        PrimitiveCount = primitiveCount;
        SelfOverlapping = selfOverlapping;
    }

    public static DisplayList Empty { get; } = new([], Rect.Empty, 0, selfOverlapping: false);

    public ReadOnlySpan<SceneOp> Ops => _ops.AsSpan(0, _count);

    public int Count => _count;

    /// <summary>
    /// Conservative bounds of everything the list draws, in its own coordinates, after its clips.
    /// <see cref="Rect.Empty"/> when it draws nothing.
    /// </summary>
    public Rect Bounds { get; private set; }

    /// <summary>Number of primitives the list draws, counting those inside nested lists.</summary>
    public int PrimitiveCount { get; private set; }

    /// <summary>Whether some primitive in the list overlaps itself (see <see cref="GlyphRun.HasOverlappingGlyphs"/>).</summary>
    internal bool SelfOverlapping { get; private set; }

    /// <summary>How many operations the list can hold without growing.</summary>
    internal int Capacity => _ops.Length;

    /// <summary>Whether the list is waiting in a <see cref="Recycler"/> (released, and not yet taken again).</summary>
    internal bool IsReleased { get; set; }

    /// <summary>Makes a recycled list hold another recording.</summary>
    internal void Refill(ReadOnlySpan<SceneOp> ops, Rect bounds, int primitiveCount, bool selfOverlapping)
    {
        if (_ops.Length < ops.Length) _ops = new SceneOp[Math.Max(ops.Length, _ops.Length * 2)];
        ops.CopyTo(_ops);
        _count = ops.Length;
        Bounds = bounds;
        PrimitiveCount = primitiveCount;
        SelfOverlapping = selfOverlapping;
    }

    /// <summary>Takes over the holds of the pooled frames the recording drew (see <see cref="BitmapPool"/>).</summary>
    internal void TakeHolds(List<Bitmap> holds) => (_holds ??= new(holds.Count)).AddRange(holds);

    /// <summary>Empties a list no renderer reads any more, dropping the references it held.</summary>
    internal void Clear()
    {
        if (_holds is { Count: > 0 } holds)
        {
            foreach (var bitmap in holds) bitmap.ReleaseHold();
            holds.Clear();
        }
        Array.Clear(_ops, 0, _count);
        _count = 0;
        Bounds = Rect.Empty;
        PrimitiveCount = 0;
        SelfOverlapping = false;
    }
}
