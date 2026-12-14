using System.Numerics;

namespace Cis.Graphics;

public enum SceneOpKind : byte
{
    /// <summary>Multiplies <see cref="SceneOp.Transform"/> onto the current transform.</summary>
    PushTransform,
    PopTransform,

    /// <summary>Intersects the clip with <see cref="SceneOp.Rect"/> (rounded by <see cref="SceneOp.Radius"/>) in local space.</summary>
    PushClip,
    PopClip,

    /// <summary>
    /// Starts a group faded as a whole by opacity <see cref="SceneOp.Value"/>: overlapping content inside the group
    /// does not show through itself. <see cref="SceneOp.Rect"/> holds the bounds of the group's content in the
    /// coordinates of the containing display list. When <see cref="SceneOp.RequiresLayer"/> is false the group is fully
    /// opaque or holds at most one primitive whose parts do not overlap (a glyph run with
    /// <see cref="GlyphRun.HasOverlappingGlyphs"/> does not qualify), so multiplying each primitive's alpha gives the
    /// same result as an offscreen layer and renderers should take that cheaper path.
    /// </summary>
    PushOpacity,
    PopOpacity,

    /// <summary>Fills a (rounded) rectangle.</summary>
    FillRect,

    /// <summary>Strokes the inside of a (rounded) rectangle with width <see cref="SceneOp.Value"/> (a border).</summary>
    StrokeRect,

    /// <summary>
    /// A blurred box shadow behind <see cref="SceneOp.Rect"/>, left out inside it when <see cref="SceneOp.OutsideOnly"/>.
    /// </summary>
    BoxShadow,

    /// <summary>A straight line from <see cref="SceneOp.Rect"/>.TopLeft to <see cref="SceneOp.LineEnd"/>.</summary>
    Line,

    FillPath,
    StrokePath,
    GlyphRun,
    Bitmap,

    /// <summary>
    /// Draws the retained <see cref="DisplayList"/> in <see cref="SceneOp.Payload"/> with <see cref="SceneOp.Transform"/>
    /// applied. Lists are immutable, so one list can be drawn from many places and from any number of frames.
    /// </summary>
    DrawDisplayList,

    /// <summary>
    /// A stretch of a circle's edge <see cref="SceneOp.Value"/> wide, capped by <see cref="SceneOp.Stroke"/>'s cap: the
    /// circle is the one <see cref="SceneOp.Rect"/> bounds, measured to the middle of the stroke, and the stretch starts
    /// at angle <see cref="SceneOp.ArcStart"/> and turns through <see cref="SceneOp.ArcSweep"/> (see
    /// <see cref="DrawingContext.DrawArc"/>).
    /// </summary>
    Arc,

    /// <summary>
    /// Draws the <see cref="Graphics.VideoFrame"/> in <see cref="SceneOp.Payload"/> as <see cref="Bitmap"/> draws a
    /// bitmap: its pixels <see cref="SceneOp.SourceRect"/> scaled into <see cref="SceneOp.Rect"/> with opacity
    /// <see cref="SceneOp.Value"/>. Renderers key what they upload by the frame's surface and sequence, never by the
    /// frame object, which its surface reuses for later pictures.
    /// </summary>
    VideoFrame,
}

/// <summary>
/// One display-list operation. A flat value type so a display list is a single array with no per-op allocation.
/// Which fields are meaningful depends on <see cref="Kind"/>.
/// </summary>
public readonly struct SceneOp
{
    public SceneOpKind Kind { get; init; }

    /// <summary>Geometry: shape bounds, clip rect, bitmap or video frame destination, line start (X, Y), or opacity-group bounds.</summary>
    public Rect Rect { get; init; }

    public CornerRadius Radius { get; init; }
    public Brush Brush { get; init; }

    /// <summary>Stroke/border width, opacity, or shadow blur radius depending on the op.</summary>
    public float Value { get; init; }

    /// <summary>Shadow spread.</summary>
    public float Spread { get; init; }

    /// <summary>Shadow offset, glyph-run origin, a line's end, an arc's start and sweep angles.</summary>
    public Point Offset { get; init; }

    /// <summary>The transform pushed by <see cref="SceneOpKind.PushTransform"/> or applied to a drawn display list.</summary>
    public Matrix3x2 Transform { get; init; }

    public StrokeStyle Stroke { get; init; }

    /// <summary>Bitmap or video frame source rectangle in pixels.</summary>
    public Rect SourceRect { get; init; }

    /// <summary>For <see cref="SceneOpKind.PushOpacity"/>: whether the group needs an offscreen layer.</summary>
    public bool RequiresLayer { get; init; }

    /// <summary>
    /// For <see cref="SceneOpKind.BoxShadow"/>: whether the shadow is drawn only outside <see cref="Rect"/> (rounded by
    /// <see cref="Radius"/>), multiplied by one minus the coverage a fill of that shape has.
    /// </summary>
    public bool OutsideOnly { get; init; }

    /// <summary>
    /// <see cref="Path"/>, <see cref="Graphics.GlyphRun"/>, <see cref="Graphics.Bitmap"/>, <see cref="Graphics.VideoFrame"/>
    /// or <see cref="DisplayList"/>.
    /// </summary>
    public object? Payload { get; init; }

    /// <summary>For <see cref="SceneOpKind.Line"/>: the end point.</summary>
    public Point LineEnd => Offset;

    /// <summary>For <see cref="SceneOpKind.Arc"/>: where it starts, in radians clockwise from the positive x axis (y down).</summary>
    public float ArcStart => Offset.X;

    /// <summary>For <see cref="SceneOpKind.Arc"/>: how far it turns, in radians, clockwise when positive; a whole turn or more is a ring.</summary>
    public float ArcSweep => Offset.Y;
}
