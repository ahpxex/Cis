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

    /// <summary>Multiplies the alpha of subsequent primitives by <see cref="SceneOp.Value"/>.</summary>
    PushOpacity,
    PopOpacity,

    /// <summary>Fills a (rounded) rectangle.</summary>
    FillRect,

    /// <summary>Strokes the inside of a (rounded) rectangle with width <see cref="SceneOp.Value"/> (a border).</summary>
    StrokeRect,

    /// <summary>A blurred box shadow behind <see cref="SceneOp.Rect"/>.</summary>
    BoxShadow,

    /// <summary>A straight line from <see cref="SceneOp.Rect"/>.TopLeft to .BottomRight-as-point (see <see cref="SceneOp.LineEnd"/>).</summary>
    Line,

    FillPath,
    StrokePath,
    GlyphRun,
    Bitmap,
}

/// <summary>
/// One display-list operation. A flat value type so a frame's scene is a single array with no per-op allocation.
/// Which fields are meaningful depends on <see cref="Kind"/>.
/// </summary>
public readonly struct SceneOp
{
    public SceneOpKind Kind { get; init; }

    /// <summary>Geometry: shape bounds, clip rect, bitmap destination, or line start (X, Y).</summary>
    public Rect Rect { get; init; }

    public CornerRadius Radius { get; init; }
    public Brush Brush { get; init; }

    /// <summary>Stroke/border width, opacity, or shadow blur radius depending on the op.</summary>
    public float Value { get; init; }

    /// <summary>Shadow spread.</summary>
    public float Spread { get; init; }

    /// <summary>Shadow offset, glyph-run origin.</summary>
    public Point Offset { get; init; }

    public Matrix3x2 Transform { get; init; }
    public StrokeStyle Stroke { get; init; }

    /// <summary>Bitmap source rectangle in pixels.</summary>
    public Rect SourceRect { get; init; }

    /// <summary><see cref="Path"/>, <see cref="Graphics.GlyphRun"/> or <see cref="Graphics.Bitmap"/>.</summary>
    public object? Payload { get; init; }

    /// <summary>For <see cref="SceneOpKind.Line"/>: the end point.</summary>
    public Point LineEnd => Offset;
}
