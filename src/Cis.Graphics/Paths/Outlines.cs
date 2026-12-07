namespace Cis.Graphics;

/// <summary>
/// Writes the outlines of common shapes to any <see cref="IPathSink"/>: a <see cref="PathBuilder"/> to keep them, or a
/// <see cref="Rasterization.RasterizerSink"/> to rasterize them without building a <see cref="Path"/>.
/// </summary>
public static class Outlines
{
    /// <summary>Cubic Bézier control distance for approximating a quarter circle: 4/3 * (sqrt(2) - 1).</summary>
    public const float Kappa = 0.5522847498f;

    public static void AddRect(IPathSink sink, Rect r)
    {
        ArgumentNullException.ThrowIfNull(sink);
        sink.MoveTo(new(r.Left, r.Top));
        sink.LineTo(new(r.Right, r.Top));
        sink.LineTo(new(r.Right, r.Bottom));
        sink.LineTo(new(r.Left, r.Bottom));
        sink.Close();
    }

    /// <summary>Adds a rectangle with elliptical-quadrant corners; <paramref name="radius"/> is clamped to fit.</summary>
    public static void AddRoundedRect(IPathSink sink, Rect r, CornerRadius radius)
    {
        ArgumentNullException.ThrowIfNull(sink);
        radius = radius.ClampTo(r.Size);
        if (radius.IsZero)
        {
            AddRect(sink, r);
            return;
        }
        var k = 1 - Kappa;
        sink.MoveTo(new(r.Left + radius.TopLeft, r.Top));
        sink.LineTo(new(r.Right - radius.TopRight, r.Top));
        if (radius.TopRight > 0)
            sink.CubicTo(new(r.Right - radius.TopRight * k, r.Top), new(r.Right, r.Top + radius.TopRight * k), new(r.Right, r.Top + radius.TopRight));
        sink.LineTo(new(r.Right, r.Bottom - radius.BottomRight));
        if (radius.BottomRight > 0)
            sink.CubicTo(new(r.Right, r.Bottom - radius.BottomRight * k), new(r.Right - radius.BottomRight * k, r.Bottom), new(r.Right - radius.BottomRight, r.Bottom));
        sink.LineTo(new(r.Left + radius.BottomLeft, r.Bottom));
        if (radius.BottomLeft > 0)
            sink.CubicTo(new(r.Left + radius.BottomLeft * k, r.Bottom), new(r.Left, r.Bottom - radius.BottomLeft * k), new(r.Left, r.Bottom - radius.BottomLeft));
        sink.LineTo(new(r.Left, r.Top + radius.TopLeft));
        if (radius.TopLeft > 0)
            sink.CubicTo(new(r.Left, r.Top + radius.TopLeft * k), new(r.Left + radius.TopLeft * k, r.Top), new(r.Left + radius.TopLeft, r.Top));
        sink.Close();
    }

    public static void AddEllipse(IPathSink sink, Rect r)
    {
        ArgumentNullException.ThrowIfNull(sink);
        float rx = r.Width / 2, ry = r.Height / 2;
        float cx = r.X + rx, cy = r.Y + ry;
        float kx = rx * Kappa, ky = ry * Kappa;
        sink.MoveTo(new(cx + rx, cy));
        sink.CubicTo(new(cx + rx, cy + ky), new(cx + kx, cy + ry), new(cx, cy + ry));
        sink.CubicTo(new(cx - kx, cy + ry), new(cx - rx, cy + ky), new(cx - rx, cy));
        sink.CubicTo(new(cx - rx, cy - ky), new(cx - kx, cy - ry), new(cx, cy - ry));
        sink.CubicTo(new(cx + kx, cy - ry), new(cx + rx, cy - ky), new(cx + rx, cy));
        sink.Close();
    }

    /// <summary>
    /// Adds the band of a border <paramref name="width"/> thick along the inside edge of a (rounded) rectangle, as an
    /// outer and an inner contour with the same orientation: fill it with <see cref="FillRule.EvenOdd"/>. The inner
    /// corners are the outer radii reduced by the width, as in CSS.
    /// </summary>
    public static void AddBorder(IPathSink sink, Rect r, CornerRadius radius, float width)
    {
        AddRoundedRect(sink, r, radius);
        var inset = new Thickness(width);
        var inner = r.Deflate(inset);
        if (!inner.IsEmpty) AddRoundedRect(sink, inner, radius.ClampTo(r.Size).Deflate(inset));
    }

    /// <summary>
    /// Adds the outline of a straight line <paramref name="width"/> wide. A butt cap ends the line at its endpoints,
    /// a square cap extends it by half the width, a round cap adds a half disc. A zero-length line draws nothing with a
    /// butt cap and a dot (square or disc) otherwise, like SVG.
    /// </summary>
    public static void AddLine(IPathSink sink, Point from, Point to, float width, LineCap cap)
    {
        ArgumentNullException.ThrowIfNull(sink);
        var half = width / 2;
        if (half <= 0) return;
        var delta = to - from;
        var length = delta.Length;
        Point d;
        if (length > 1e-6f)
        {
            d = delta / length;
        }
        else
        {
            if (cap == LineCap.Butt) return;
            d = new Point(1, 0);
        }
        var n = new Point(-d.Y, d.X) * half;
        var along = d * half;
        if (cap == LineCap.Square)
        {
            from -= along;
            to += along;
        }
        sink.MoveTo(from + n);
        if (cap == LineCap.Round)
        {
            // Half disc around `from`, from +n through -along to -n, as two quarter arcs.
            sink.CubicTo(from + n - along * Kappa, from - along + n * Kappa, from - along);
            sink.CubicTo(from - along - n * Kappa, from - n - along * Kappa, from - n);
        }
        else
        {
            sink.LineTo(from - n);
        }
        sink.LineTo(to - n);
        if (cap == LineCap.Round)
        {
            sink.CubicTo(to - n + along * Kappa, to + along - n * Kappa, to + along);
            sink.CubicTo(to + along + n * Kappa, to + n + along * Kappa, to + n);
        }
        else
        {
            sink.LineTo(to + n);
        }
        sink.Close();
    }
}
