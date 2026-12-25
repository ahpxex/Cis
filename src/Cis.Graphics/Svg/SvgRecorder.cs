using System.Numerics;
using System.Runtime.InteropServices;
using Cis.Graphics.Rasterization;

namespace Cis.Graphics.Svg;

/// <summary>
/// Records an SVG as drawing operations: shapes stay shapes wherever renderers have an operation for them, and what they
/// have none for becomes bitmaps made for the pixels it is shown at.
/// </summary>
internal sealed class SvgRecorder
{
    /// <summary>Past this many bitmaps the whole picture becomes one, which draws for less.</summary>
    private const int MaxPieces = 12;

    /// <summary>A picture with more to draw than this (see <see cref="SvgNode.Weight"/>) becomes one bitmap too, a map say: drawn once, and not in every frame.</summary>
    private const int MaxWeight = 50_000;

    /// <summary>How many groups that fade may be in one another before they become a bitmap: each takes a layer as large as itself.</summary>
    private const int MaxLayers = 4;

    /// <summary>The longest side of a bitmap: what every GPU takes; a picture shown larger is made this large and stretched.</summary>
    private const int MaxSide = 8192;

    private readonly DrawingContext _context = new();
    private readonly SvgNode _root;
    private readonly PixelRect _area;
    private readonly float _pixelsPerUnit;
    private readonly SvgRasterizer _rasterizer;
    private int _pieces;
    private int _layers;

    private SvgRecorder(SvgNode root, Size size, float scale)
    {
        _root = root;
        _pixelsPerUnit = MathF.Min(scale, MaxSide / MathF.Max(size.Width, size.Height));
        _area = new PixelRect(0, 0, Math.Max(1, (int)MathF.Ceiling((size.Width * _pixelsPerUnit) - 0.01f)), Math.Max(1, (int)MathF.Ceiling((size.Height * _pixelsPerUnit) - 0.01f)));
        _rasterizer = new SvgRasterizer((long)_area.Width * _area.Height);
    }

    /// <summary>Records the picture of <paramref name="natural"/> size stretched to <paramref name="size"/>, for <paramref name="scale"/> pixels a unit.</summary>
    public static DisplayList Record(SvgNode root, Size natural, Size size, float scale)
    {
        var place = Matrix3x2.CreateScale(size.Width / natural.Width, size.Height / natural.Height);
        var recorder = new SvgRecorder(root, size, scale);
        var isCut = !new Rect(0, 0, natural.Width, natural.Height).Contains(root.Bounds);
        if (isCut) recorder._context.PushClip(new Rect(0, 0, size.Width, size.Height));
        if (root.Weight <= MaxWeight) recorder.Draw(root, place);
        else recorder.DrawPiece([root], place);
        if (isCut) recorder._context.PopClip();
        var list = recorder._context.FinishDisplayList();
        if (recorder._pieces <= MaxPieces) return list;
        recorder._pieces = 0;
        recorder.DrawPiece([recorder._root], place);
        return recorder._context.FinishDisplayList();
    }

    private void Draw(SvgNode node, Matrix3x2 transform)
    {
        // Enough to know that all of it will be one bitmap.
        if (_pieces > MaxPieces) return;
        if (NeedsPixels(node, transform))
        {
            DrawPiece([node], transform);
            return;
        }
        switch (node)
        {
            case SvgShape shape:
                Draw(shape, transform);
                break;
            case SvgPicture picture:
                _context.DrawBitmap(picture.Bitmap, picture.Destination.TransformBounds(transform), picture.Source);
                break;
            case SvgGroup group:
                DrawGroup(group, group.Transform * transform);
                break;
            default:
                break;
        }
    }

    private void DrawGroup(SvgGroup group, Matrix3x2 transform)
    {
        var clip = group.Clip?.Rectangle;
        if (clip is { } c)
        {
            SvgGeometry.KeepsCircles(transform, out var scale);
            _context.PushClip(c.Rect.TransformBounds(transform), c.Radius * scale);
        }
        if (group.Opacity < 1)
        {
            _layers++;
            _context.PushOpacity(group.Opacity);
        }
        var children = CollectionsMarshal.AsSpan(group.Children);
        for (var i = 0; i < children.Length; i++)
        {
            // Neighbors that need bitmaps share one.
            var count = 0;
            while (i + count < children.Length && NeedsPixels(children[i + count], transform)) count++;
            if (count > 1)
            {
                DrawPiece(children.Slice(i, count), transform);
                i += count - 1;
                continue;
            }
            Draw(children[i], transform);
        }
        if (group.Opacity < 1)
        {
            _layers--;
            _context.PopOpacity();
        }
        if (clip is not null) _context.PopClip();
    }

    private void Draw(SvgShape shape, Matrix3x2 transform)
    {
        if (shape.Fill is null && shape.Stroke is null) return;
        using var _ = _context.PushTransform(transform);
        if (shape.Fill is { } fill && TryBrush(fill, forStroke: false, out var brush, out var space))
        {
            if (space is { } own && Matrix3x2.Invert(own, out var inverse))
            {
                // Circles that are ellipses here are circles in the gradient's own space: the shape goes there.
                using (_context.PushTransform(own)) _context.FillPath(SvgGeometry.Transform(shape.Outline.Path, inverse), brush);
            }
            else if (shape.Outline.Rectangle is { } rect)
            {
                _context.FillRectangle(rect, brush, shape.Outline.Radius);
            }
            else
            {
                _context.FillPath(shape.Outline.Path, brush);
            }
        }
        if (shape.Stroke is { } stroke && TryBrush(stroke, forStroke: true, out brush, out space)) _context.StrokePath(shape.StrokePath, shape.StrokeStyle, brush);
    }

    /// <summary>Draws nodes as one bitmap of the pixels they are shown at.</summary>
    private void DrawPiece(ReadOnlySpan<SvgNode> nodes, Matrix3x2 transform)
    {
        if (++_pieces > MaxPieces) return;
        var toPixels = transform * Matrix3x2.CreateScale(_pixelsPerUnit);
        Rect? bounds = null;
        foreach (var node in nodes)
        {
            if (!node.Bounds.IsEmpty) bounds = SvgGroup.Union(bounds, node.Bounds.TransformBounds(toPixels));
        }
        if (bounds is not { } b) return;
        var area = SvgRasterizer.Pixels(b, _area);
        if (area.Width == 0 || area.Height == 0) return;
        var bitmap = _rasterizer.Render(nodes, toPixels, area);
        _context.DrawBitmap(bitmap, new Rect(area.X / _pixelsPerUnit, area.Y / _pixelsPerUnit, area.Width / _pixelsPerUnit, area.Height / _pixelsPerUnit));
    }

    /// <summary>Whether renderers have no operation for a node itself (what is in a group is asked for on its own).</summary>
    private bool NeedsPixels(SvgNode node, Matrix3x2 transform)
    {
        switch (node)
        {
            case SvgShape shape:
                return (shape.Fill is { } fill && !TryBrush(fill, forStroke: false, out _, out _)) || (shape.Stroke is { } stroke && !TryBrush(stroke, forStroke: true, out _, out _));
            case SvgPicture picture:
                // Renderers sample a bitmap's nearest pixels: turned, or at less than half its size, it needs more.
                if (!SvgGeometry.KeepsAxes(transform) || transform.M12 != 0 || transform.M11 < 0 || transform.M22 < 0) return true;
                return picture.Destination.Width * transform.M11 * _pixelsPerUnit < picture.Source.Width / 2 || picture.Destination.Height * transform.M22 * _pixelsPerUnit < picture.Source.Height / 2;
            case SvgGroup group:
                if (group.HasBlends || group.Filter is not null || group.Mask is not null || (group.Opacity < 1 && _layers == MaxLayers)) return true;
                if (group.Clip is null) return false;
                transform = group.Transform * transform;
                return group.Clip.Rectangle is not { } clip || !SvgGeometry.KeepsAxes(transform) || (clip.Radius > 0 && !SvgGeometry.KeepsCircles(transform, out _));
            default:
                return false;
        }
    }

    /// <summary>
    /// The brush that paints as <paramref name="paint"/> does, if there is one: brushes go from one color to another,
    /// along a line or out from a center.
    /// </summary>
    /// <param name="space">The space the brush is of, where that isn't the shape's.</param>
    private static bool TryBrush(SvgPaint paint, bool forStroke, out Brush brush, out Matrix3x2? space)
    {
        space = null;
        brush = default;
        if (paint.Pattern is not null) return false;
        brush = paint.Color.MultiplyAlpha(paint.Opacity);
        if (paint.Gradient is not { } gradient) return true;
        if (gradient.Spread != SvgSpread.Pad || gradient.Stops.Length != 2) return false;
        var (first, last) = (gradient.Stops[0], gradient.Stops[1]);
        Color from = first.Color, to = last.Color;
        // Brushes interpolate colors already multiplied by alpha, which comes to the same only if one of the two stays.
        if (last.Offset <= first.Offset || (from.A != to.A && (from.R != to.R || from.G != to.G || from.B != to.B))) return false;
        (from, to) = (from.MultiplyAlpha(paint.Opacity), to.MultiplyAlpha(paint.Opacity));
        var transform = gradient.Transform;
        if (gradient.IsRadial)
        {
            if (gradient.Start != gradient.End || gradient.StartRadius != 0 || first.Offset != 0) return false;
            var radius = gradient.EndRadius * last.Offset;
            if (SvgGeometry.KeepsCircles(transform, out var scale))
            {
                brush = Brush.RadialGradient(gradient.Start.Transform(transform), radius * scale, from, to);
                return true;
            }
            if (forStroke) return false;
            space = transform;
            brush = Brush.RadialGradient(gradient.Start, radius, from, to);
            return true;
        }
        Vector2 along = gradient.End - gradient.Start;
        Vector2 start = gradient.Start + ((gradient.End - gradient.Start) * first.Offset);
        along *= last.Offset - first.Offset;
        // The lines of one color stay lines, but not at a right angle to where the gradient goes: that is found again.
        var level = Vector2.TransformNormal(new Vector2(-along.Y, along.X), transform);
        var normal = new Vector2(level.Y, -level.X);
        var moved = Vector2.TransformNormal(along, transform);
        moved = normal * (Vector2.Dot(moved, normal) / normal.LengthSquared());
        start = Vector2.Transform(start, transform);
        if (!float.IsFinite(moved.X + moved.Y)) return false;
        brush = Brush.LinearGradient(start, start + moved, from, to);
        return true;
    }
}
