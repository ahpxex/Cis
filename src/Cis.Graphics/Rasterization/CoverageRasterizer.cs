namespace Cis.Graphics.Rasterization;

/// <summary>
/// An exact-area anti-aliasing scanline rasterizer. Each edge deposits its signed area contribution into an
/// accumulation buffer; a running sum across each row then yields the coverage of every pixel.
/// </summary>
/// <remarks>
/// The accumulated value is the area-weighted winding number, so the non-zero rule is <c>min(1, |acc|)</c> and
/// the even-odd rule folds it into a triangle wave. This is the technique popularized by font-rs; it handles
/// arbitrary polygons with any number of overlapping contours and needs no edge sorting.
/// </remarks>
public sealed class CoverageRasterizer
{
    private float[] _acc = [];
    private int _width;
    private int _height;
    private int _stride;

    public int Width => _width;
    public int Height => _height;

    /// <summary>Prepares an empty <paramref name="width"/> x <paramref name="height"/> canvas.</summary>
    public void Reset(int width, int height)
    {
        _width = width;
        _height = height;
        _stride = width + 2; // one cell of slack on the right: edges at x == width deposit there
        int needed = _stride * height;
        if (_acc.Length < needed) _acc = new float[needed];
        else Array.Clear(_acc, 0, needed);
    }

    /// <summary>Adds every edge of a closed polygon (the closing edge is implied).</summary>
    public void AddPolygon(ReadOnlySpan<Point> points)
    {
        if (points.Length < 2) return;
        for (int i = 0; i < points.Length - 1; i++) AddLine(points[i], points[i + 1]);
        AddLine(points[^1], points[0]);
    }

    public void AddPolylines(List<Polyline> polylines)
    {
        foreach (var pl in polylines)
        {
            // Fill semantics close every contour, open or not.
            AddPolygon(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(pl.Points));
        }
    }

    /// <summary>Adds one directed edge, in pixel coordinates. Contours must be closed for a correct result.</summary>
    public void AddLine(Point p0, Point p1)
    {
        if (MathF.Abs(p0.Y - p1.Y) <= float.Epsilon) return;
        float dir = 1f;
        if (p0.Y > p1.Y)
        {
            (p0, p1) = (p1, p0);
            dir = -1f;
        }
        if (p1.Y <= 0 || p0.Y >= _height) return;

        // Horizontal clamping keeps the winding contribution: an edge left of the canvas still covers
        // everything to its right, so it is equivalent to an edge on the left border.
        float maxX = _width;
        p0 = new Point(Math.Clamp(p0.X, 0, maxX), p0.Y);
        p1 = new Point(Math.Clamp(p1.X, 0, maxX), p1.Y);

        float dxdy = (p1.X - p0.X) / (p1.Y - p0.Y);
        float x = p0.X;
        int yStart = (int)MathF.Max(0, MathF.Floor(p0.Y));
        if (p0.Y < 0) x -= p0.Y * dxdy;
        int yEnd = Math.Min(_height, (int)MathF.Ceiling(p1.Y));
        var a = _acc;

        for (int y = yStart; y < yEnd; y++)
        {
            int row = y * _stride;
            float dy = MathF.Min(y + 1, p1.Y) - MathF.Max(y, p0.Y);
            float xNext = x + dxdy * dy;
            float d = dy * dir;
            float x0 = MathF.Min(x, xNext), x1 = MathF.Max(x, xNext);
            float x0Floor = MathF.Floor(x0);
            int x0i = (int)x0Floor;
            float x1Ceil = MathF.Ceiling(x1);
            int x1i = (int)x1Ceil;

            if (x1i <= x0i + 1)
            {
                // The edge stays within one pixel column in this row.
                float xmf = 0.5f * (x + xNext) - x0Floor;
                a[row + x0i] += d - d * xmf;
                a[row + x0i + 1] += d * xmf;
            }
            else
            {
                float s = 1f / (x1 - x0);
                float x0f = x0 - x0Floor;
                float a0 = 0.5f * s * (1 - x0f) * (1 - x0f);
                float x1f = x1 - x1Ceil + 1;
                float am = 0.5f * s * x1f * x1f;
                a[row + x0i] += d * a0;
                if (x1i == x0i + 2)
                {
                    a[row + x0i + 1] += d * (1 - a0 - am);
                }
                else
                {
                    float a1 = s * (1.5f - x0f);
                    a[row + x0i + 1] += d * (a1 - a0);
                    for (int xi = x0i + 2; xi < x1i - 1; xi++) a[row + xi] += d * s;
                    float a2 = a1 + (x1i - x0i - 3) * s;
                    a[row + x1i - 1] += d * (1 - a2 - am);
                }
                a[row + x1i] += d * am;
            }
            x = xNext;
        }
    }

    /// <summary>Resolves coverage into 8-bit alpha, writing <c>Width</c> bytes per row at <paramref name="stride"/>.</summary>
    public void Resolve(Span<byte> destination, int stride, FillRule rule)
    {
        var a = _acc;
        for (int y = 0; y < _height; y++)
        {
            float acc = 0;
            int row = y * _stride;
            var dst = destination.Slice(y * stride, _width);
            for (int x = 0; x < _width; x++)
            {
                acc += a[row + x];
                float cov;
                if (rule == FillRule.NonZero)
                {
                    cov = MathF.Min(1f, MathF.Abs(acc));
                }
                else
                {
                    float m = MathF.Abs(acc) % 2f;
                    cov = m > 1f ? 2f - m : m;
                }
                dst[x] = (byte)(cov * 255f + 0.5f);
            }
        }
    }
}
