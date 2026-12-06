using System.Numerics;

namespace Cis.Graphics;

/// <summary>
/// Records drawing operations into a <see cref="Scene"/>. Coordinates are logical units; state changes
/// (transform, clip, opacity) are pushed and popped and must balance before <see cref="Finish"/>.
/// </summary>
public sealed class DrawingContext
{
    private SceneOp[] _ops = new SceneOp[256];
    private int _count;
    private int _transformDepth;
    private int _clipDepth;
    private int _opacityDepth;
    private readonly Stack<Matrix3x2> _transforms = new();

    public DrawingContext()
    {
        _transforms.Push(Matrix3x2.Identity);
    }

    /// <summary>The accumulated transform from the current local space to the scene's root space.</summary>
    public Matrix3x2 CurrentTransform => _transforms.Peek();

    public int Count => _count;

    // ---- state -------------------------------------------------------------------------------------------

    public StateScope PushTransform(Matrix3x2 transform)
    {
        Append(new SceneOp { Kind = SceneOpKind.PushTransform, Transform = transform });
        _transforms.Push(transform * _transforms.Peek());
        _transformDepth++;
        return new StateScope(this, SceneOpKind.PopTransform);
    }

    public StateScope PushTranslate(float dx, float dy) => PushTransform(Matrix3x2.CreateTranslation(dx, dy));

    public void PopTransform()
    {
        if (_transformDepth == 0) throw new InvalidOperationException("PopTransform without a matching PushTransform.");
        _transformDepth--;
        _transforms.Pop();
        Append(new SceneOp { Kind = SceneOpKind.PopTransform });
    }

    public StateScope PushClip(Rect rect, CornerRadius radius = default)
    {
        Append(new SceneOp { Kind = SceneOpKind.PushClip, Rect = rect, Radius = radius.ClampTo(rect.Size) });
        _clipDepth++;
        return new StateScope(this, SceneOpKind.PopClip);
    }

    public void PopClip()
    {
        if (_clipDepth == 0) throw new InvalidOperationException("PopClip without a matching PushClip.");
        _clipDepth--;
        Append(new SceneOp { Kind = SceneOpKind.PopClip });
    }

    /// <summary>
    /// Multiplies the alpha of everything drawn until the matching pop. Overlapping primitives inside the scope
    /// are blended individually (no offscreen group).
    /// </summary>
    public StateScope PushOpacity(float opacity)
    {
        Append(new SceneOp { Kind = SceneOpKind.PushOpacity, Value = Math.Clamp(opacity, 0, 1) });
        _opacityDepth++;
        return new StateScope(this, SceneOpKind.PopOpacity);
    }

    public void PopOpacity()
    {
        if (_opacityDepth == 0) throw new InvalidOperationException("PopOpacity without a matching PushOpacity.");
        _opacityDepth--;
        Append(new SceneOp { Kind = SceneOpKind.PopOpacity });
    }

    // ---- primitives --------------------------------------------------------------------------------------

    public void FillRectangle(Rect rect, Brush brush, CornerRadius radius = default)
    {
        if (rect.IsEmpty || brush.IsTransparent) return;
        Append(new SceneOp { Kind = SceneOpKind.FillRect, Rect = rect, Brush = brush, Radius = radius.ClampTo(rect.Size) });
    }

    /// <summary>Fills a circle (exactly, via the rounded-rectangle primitive).</summary>
    public void FillCircle(Point center, float radius, Brush brush) =>
        FillRectangle(new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2), brush, radius);

    /// <summary>Draws a border of <paramref name="width"/> along the inside edge of <paramref name="rect"/>.</summary>
    public void DrawBorder(Rect rect, float width, Brush brush, CornerRadius radius = default)
    {
        if (rect.IsEmpty || width <= 0 || brush.IsTransparent) return;
        Append(new SceneOp { Kind = SceneOpKind.StrokeRect, Rect = rect, Brush = brush, Value = width, Radius = radius.ClampTo(rect.Size) });
    }

    public void DrawCircleOutline(Point center, float radius, float width, Brush brush) =>
        DrawBorder(new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2), width, brush, radius);

    /// <summary>Draws the shadow cast by a (rounded) rectangle. Draw it before the shape itself.</summary>
    public void DrawBoxShadow(Rect rect, CornerRadius radius, BoxShadow shadow)
    {
        if (!shadow.IsVisible || rect.IsEmpty) return;
        Append(new SceneOp
        {
            Kind = SceneOpKind.BoxShadow,
            Rect = rect,
            Radius = radius.ClampTo(rect.Size),
            Brush = shadow.Color,
            Value = MathF.Max(0, shadow.Blur),
            Spread = shadow.Spread,
            Offset = new Point(shadow.OffsetX, shadow.OffsetY),
        });
    }

    /// <summary>Draws a straight line segment. Only butt and round caps are supported for lines.</summary>
    public void DrawLine(Point from, Point to, float width, Brush brush, LineCap cap = LineCap.Butt)
    {
        if (width <= 0 || brush.IsTransparent) return;
        Append(new SceneOp
        {
            Kind = SceneOpKind.Line,
            Rect = new Rect(from.X, from.Y, 0, 0),
            Offset = to,
            Value = width,
            Brush = brush,
            Stroke = new StrokeStyle(width, cap),
        });
    }

    /// <summary>Fills an arbitrary path. Reuse <see cref="Path"/> instances across frames so their masks stay cached.</summary>
    public void FillPath(Path path, Brush brush)
    {
        if (path.IsEmpty || brush.IsTransparent) return;
        Append(new SceneOp { Kind = SceneOpKind.FillPath, Payload = path, Brush = brush, Rect = path.Bounds });
    }

    public void StrokePath(Path path, StrokeStyle stroke, Brush brush)
    {
        if (path.IsEmpty || brush.IsTransparent || stroke.Width <= 0) return;
        Append(new SceneOp { Kind = SceneOpKind.StrokePath, Payload = path, Brush = brush, Stroke = stroke, Rect = path.Bounds.Inflate(stroke.Width) });
    }

    /// <summary>Draws glyphs with their baseline origin at <paramref name="origin"/>.</summary>
    public void DrawGlyphRun(GlyphRun run, Point origin, Brush brush)
    {
        if (run.Glyphs.Length == 0 || brush.IsTransparent) return;
        Append(new SceneOp { Kind = SceneOpKind.GlyphRun, Payload = run, Offset = origin, Brush = brush });
    }

    /// <summary>Draws (part of) a bitmap scaled into <paramref name="destination"/>.</summary>
    public void DrawBitmap(Bitmap bitmap, Rect destination, Rect? source = null, float opacity = 1f)
    {
        if (destination.IsEmpty || opacity <= 0) return;
        Append(new SceneOp
        {
            Kind = SceneOpKind.Bitmap,
            Payload = bitmap,
            Rect = destination,
            SourceRect = source ?? new Rect(0, 0, bitmap.Width, bitmap.Height),
            Value = Math.Clamp(opacity, 0, 1),
        });
    }

    // ---- lifecycle ---------------------------------------------------------------------------------------

    /// <summary>Produces the scene and resets the context for the next frame.</summary>
    public Scene Finish(Color background)
    {
        if (_transformDepth != 0 || _clipDepth != 0 || _opacityDepth != 0)
            throw new InvalidOperationException("Unbalanced Push/Pop operations in the drawing context.");
        var scene = new Scene(_ops, _count, background);
        _ops = new SceneOp[Math.Max(256, _count)];
        _count = 0;
        return scene;
    }

    private void Append(in SceneOp op)
    {
        if (_count == _ops.Length) Array.Resize(ref _ops, _ops.Length * 2);
        _ops[_count++] = op;
    }

    /// <summary>Pops the state pushed by the call that returned it.</summary>
    public readonly struct StateScope : IDisposable
    {
        private readonly DrawingContext _context;
        private readonly SceneOpKind _pop;

        internal StateScope(DrawingContext context, SceneOpKind pop)
        {
            _context = context;
            _pop = pop;
        }

        public void Dispose()
        {
            switch (_pop)
            {
                case SceneOpKind.PopTransform: _context.PopTransform(); break;
                case SceneOpKind.PopClip: _context.PopClip(); break;
                case SceneOpKind.PopOpacity: _context.PopOpacity(); break;
            }
        }
    }
}
