using System.Numerics;

namespace Cis.Graphics.Svg;

/// <summary>Part of the picture an SVG makes, with everything looked up and worked out that doesn't depend on its size.</summary>
internal abstract class SvgNode
{
    /// <summary>What it may draw in, in the space around it.</summary>
    public Rect Bounds { get; protected init; }

    /// <summary>The box of its shapes without their strokes, which units of an element's box are of; null for none.</summary>
    public Rect? Box { get; protected init; }

    /// <summary>What drawing it takes, about, in points of paths.</summary>
    public int Weight { get; protected init; }

    /// <summary>Whether it, or something in it, is mixed with what was drawn before it: that needs pixels of both.</summary>
    public bool Blends { get; protected init; }
}

/// <summary>A shape filled, stroked or both, in that order.</summary>
internal sealed class SvgShape : SvgNode
{
    public SvgShape(SvgOutline outline, SvgPaint? fill, SvgPaint? stroke, StrokeStyle strokeStyle, Path? strokePath)
    {
        Outline = outline;
        Fill = fill;
        Stroke = stroke;
        StrokeStyle = strokeStyle;
        StrokePath = strokePath ?? outline.Path;
        Box = SvgGeometry.TightBounds(outline.Path);
        Bounds = stroke is null ? outline.Path.Bounds : outline.Path.Bounds.Inflate(strokeStyle.OutlineReach);
        Weight = (fill is null ? 0 : outline.Weight) + (stroke is null ? 0 : SvgOutline.WeightOf(StrokePath));
    }

    public SvgOutline Outline { get; }

    public SvgPaint? Fill { get; }

    public SvgPaint? Stroke { get; }

    public StrokeStyle StrokeStyle { get; }

    /// <summary>What is stroked: the outline, or its dashes.</summary>
    public Path StrokePath { get; }
}

/// <summary>A shape's path, and the rectangle it is if it is one, rounded alike at its corners, which draws for less.</summary>
internal sealed record SvgOutline(Path Path, Rect? Rectangle = null, float Radius = 0)
{
    public int Weight => WeightOf(Path);

    /// <summary>Its points, and as many again as a shape takes that has hardly any.</summary>
    public static int WeightOf(Path path) => 16 + path.Points.Length;
}

/// <summary>A picture in the file.</summary>
internal sealed class SvgPicture : SvgNode
{
    public SvgPicture(Bitmap bitmap, Rect destination, Rect source)
    {
        (Bitmap, Destination, Source) = (bitmap, destination, source);
        Box = Bounds = destination;
        Weight = 16;
    }

    public Bitmap Bitmap { get; }

    public Rect Destination { get; }

    public Rect Source { get; }
}

/// <summary>Nodes drawn as one: filtered, clipped, masked, faded and moved together, in that order.</summary>
internal sealed class SvgGroup : SvgNode
{
    public SvgGroup(List<SvgNode> children, Matrix3x2 transform, float opacity = 1, SvgClip? clip = null, SvgMask? mask = null, SvgFilter? filter = null, string? blendMode = null, bool isIsolated = false)
    {
        (Children, Transform, Opacity, Clip, Mask, Filter, BlendMode) = (children, transform, opacity, clip, mask, filter, blendMode);
        HasLayer = isIsolated || blendMode is not null || opacity < 1 || clip is not null || mask is not null || filter is not null;
        Rect? bounds = null, box = null;
        foreach (var child in children)
        {
            if (!child.Bounds.IsEmpty) bounds = bounds is { } b ? b.Union(child.Bounds) : child.Bounds;
            if (child.Box is { } childBox) box = Union(box, childBox);
            Weight += child.Weight;
            HasBlends |= child.Blends;
        }
        Blends = blendMode is not null || (HasBlends && !HasLayer);
        Weight += (clip?.Weight ?? 0) + (mask?.Content.Weight ?? 0) + (16 * (filter?.Steps.Count ?? 0));
        // A filter may put something anywhere in its region.
        var inside = filter?.Region ?? bounds ?? Rect.Empty;
        if (clip is not null) inside = inside.Intersect(clip.Bounds);
        if (mask is not null) inside = inside.Intersect(mask.Region);
        Bounds = inside.IsEmpty ? Rect.Empty : inside.TransformBounds(transform);
        Box = box?.TransformBounds(transform);
    }

    public List<SvgNode> Children { get; }

    /// <summary>From inside to the space around it.</summary>
    public Matrix3x2 Transform { get; }

    public float Opacity { get; }

    public SvgClip? Clip { get; }

    public SvgMask? Mask { get; }

    public SvgFilter? Filter { get; }

    /// <summary>One of CSS's blend modes, for how it goes onto what is behind it; null for over it.</summary>
    public string? BlendMode { get; }

    /// <summary>Whether what is in it is drawn on its own first, and what comes of that then.</summary>
    public bool HasLayer { get; }

    /// <summary>Whether something directly in it is mixed with what was drawn before it.</summary>
    public bool HasBlends { get; }

    /// <summary>The smallest box around both; boxes with no width or no height count, as a straight line's.</summary>
    public static Rect Union(Rect? a, Rect b) => a is not { } r
        ? b
        : Rect.FromLTRB(MathF.Min(r.Left, b.Left), MathF.Min(r.Top, b.Top), MathF.Max(r.Right, b.Right), MathF.Max(r.Bottom, b.Bottom));
}

/// <summary>What a clip lets through: all its shapes cover, less what the clip on itself does not.</summary>
internal sealed class SvgClip
{
    public SvgClip(List<Part> parts, SvgClip? outer = null)
    {
        (Parts, Outer) = (parts, outer);
        var bounds = Rect.Empty;
        foreach (var part in parts)
        {
            var own = part.Outline.Path.Bounds.TransformBounds(part.Transform);
            if (part.Clip is not null) own = own.Intersect(part.Clip.Bounds.TransformBounds(part.Transform));
            bounds = bounds.IsEmpty ? own : own.IsEmpty ? bounds : bounds.Union(own);
            Weight += part.Outline.Weight + (part.Clip?.Weight ?? 0);
        }
        Weight += outer?.Weight ?? 0;
        Bounds = outer is null ? bounds : bounds.Intersect(outer.Bounds);
    }

    public readonly record struct Part(SvgOutline Outline, FillRule Rule, Matrix3x2 Transform, SvgClip? Clip);

    public List<Part> Parts { get; }

    public SvgClip? Outer { get; }

    public Rect Bounds { get; }

    /// <summary>As <see cref="SvgNode.Weight"/>.</summary>
    public int Weight { get; }

    /// <summary>The upright rectangle the clip is, if it is one.</summary>
    public (Rect Rect, float Radius)? Rectangle
    {
        get
        {
            if (Outer is not null || Parts.Count != 1 || Parts[0].Clip is not null || Parts[0].Outline.Rectangle is not { } rect) return null;
            var transform = Parts[0].Transform;
            var radius = Parts[0].Outline.Radius;
            var scale = 1f;
            if (!SvgGeometry.KeepsAxes(transform) || (radius > 0 && !SvgGeometry.KeepsCircles(transform, out scale))) return null;
            return (rect.TransformBounds(transform), radius * scale);
        }
    }
}

/// <summary>What a mask lets through: how bright (or, for one of alpha, how solid) its content is, inside its region.</summary>
internal sealed record SvgMask(SvgGroup Content, Rect Region, bool IsAlpha);

/// <summary>What a shape is painted with: a color, a gradient, or a pattern; and how solidly.</summary>
internal sealed record SvgPaint(Color Color, SvgGradient? Gradient, float Opacity, SvgPattern? Pattern = null);

/// <summary>A picture repeated side by side.</summary>
/// <param name="Content">The picture, in the pattern's space.</param>
/// <param name="Tile">The part of that space shown, over and over in every direction.</param>
/// <param name="Transform">From the pattern's space to the shape's.</param>
internal sealed record SvgPattern(SvgGroup Content, Rect Tile, Matrix3x2 Transform);

internal enum SvgSpread : byte
{
    Pad,
    Reflect,
    Repeat,
}

/// <summary>A gradient as its element gives it: along a line, or from a circle to one around it.</summary>
/// <param name="Start">Where the line starts, or the center of the inner circle (the focus).</param>
/// <param name="StartRadius">The inner circle's radius; of a line, nothing.</param>
/// <param name="End">Where the line ends, or the center of the outer circle.</param>
/// <param name="Stops">The colors along it, in order, between 0 and 1; two at least.</param>
/// <param name="Transform">From the gradient's space to the shape's.</param>
internal sealed record SvgGradient(bool IsRadial, Point Start, float StartRadius, Point End, float EndRadius, SvgStop[] Stops, SvgSpread Spread, Matrix3x2 Transform);

internal readonly record struct SvgStop(float Offset, Color Color);
