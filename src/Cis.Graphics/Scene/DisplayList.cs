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
/// </remarks>
public sealed class DisplayList
{
    private readonly SceneOp[] _ops;

    internal DisplayList(SceneOp[] ops, Rect bounds, int primitiveCount, bool selfOverlapping)
    {
        _ops = ops;
        Bounds = bounds;
        PrimitiveCount = primitiveCount;
        SelfOverlapping = selfOverlapping;
    }

    public static DisplayList Empty { get; } = new([], Rect.Empty, 0, selfOverlapping: false);

    public ReadOnlySpan<SceneOp> Ops => _ops;

    public int Count => _ops.Length;

    /// <summary>
    /// Conservative bounds of everything the list draws, in its own coordinates, after its clips.
    /// <see cref="Rect.Empty"/> when it draws nothing.
    /// </summary>
    public Rect Bounds { get; }

    /// <summary>Number of primitives the list draws, counting those inside nested lists.</summary>
    public int PrimitiveCount { get; }

    /// <summary>Whether some primitive in the list overlaps itself (see <see cref="GlyphRun.HasOverlappingGlyphs"/>).</summary>
    internal bool SelfOverlapping { get; }
}
