using System.Runtime.InteropServices;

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
        var needed = _stride * height;
        if (_acc.Length < needed) _acc = new float[needed];
        else Array.Clear(_acc, 0, needed);
    }

    /// <summary>Adds every edge of a closed polygon (the closing edge is implied).</summary>
    public void AddPolygon(ReadOnlySpan<Point> points)
    {
        if (points.Length < 2) return;
        for (var i = 0; i < points.Length - 1; i++) AddLine(points[i], points[i + 1]);
        AddLine(points[^1], points[0]);
    }

    /// <summary>Adds every contour, closed whether or not it is: fill semantics close them all.</summary>
    public void AddContours(Contours contours)
    {
        ArgumentNullException.ThrowIfNull(contours);
        for (var i = 0; i < contours.Count; i++) AddPolygon(contours[i]);
    }

    /// <summary>
    /// Adds one directed edge, in pixel coordinates. Contours must be closed for a correct result. An edge with a
    /// coordinate that is not finite encloses no meaningful area and is dropped.
    /// </summary>
    public void AddLine(Point p0, Point p1)
    {
        if (!(float.IsFinite(p0.X) && float.IsFinite(p0.Y) && float.IsFinite(p1.X) && float.IsFinite(p1.Y))) return;
        if (MathF.Abs(p0.Y - p1.Y) <= float.Epsilon) return;
        var dir = 1f;
        if (p0.Y > p1.Y)
        {
            (p0, p1) = (p1, p0);
            dir = -1f;
        }
        if (p1.Y <= 0 || p0.Y >= _height) return;

        // Rows outside the canvas take no area, so cut the edge to them first, interpolating between the original
        // endpoints: stepping x from an endpoint far outside would carry that distance's rounding into the canvas.
        if (p0.Y < 0) p0 = AtY(p0, p1, 0);
        if (p1.Y > _height) p1 = AtY(p0, p1, _height);
        AddClippedEdge(p0, p1, dir);

        static Point AtY(Point a, Point b, float y) => new(a.X + ((y - a.Y) * (b.X - a.X) / (b.Y - a.Y)), y);
    }

    /// <summary>
    /// Splits an edge (with <paramref name="p0"/> above <paramref name="p1"/>) where it crosses the canvas's left or
    /// right border, so the part inside keeps its exact slope. A part left of the canvas becomes a vertical edge on the
    /// left border: it still adds its winding to every pixel to its right. A part right of the canvas lands in the slack
    /// column, which <see cref="Resolve"/> never reads.
    /// </summary>
    private void AddClippedEdge(Point p0, Point p1, float dir)
    {
        if (p1.Y - p0.Y <= float.Epsilon) return;
        float width = _width;
        if (Crosses(p0.X, p1.X, 0))
        {
            var mid = AtX(p0, p1, 0);
            AddClippedEdge(p0, mid, dir);
            AddClippedEdge(mid, p1, dir);
            return;
        }
        if (Crosses(p0.X, p1.X, width))
        {
            var mid = AtX(p0, p1, width);
            AddClippedEdge(p0, mid, dir);
            AddClippedEdge(mid, p1, dir);
            return;
        }
        if (p0.X <= 0 && p1.X <= 0)
        {
            RasterizeEdge(new Point(0, p0.Y), new Point(0, p1.Y), dir);
        }
        else if (p0.X >= width && p1.X >= width)
        {
            RasterizeEdge(new Point(width, p0.Y), new Point(width, p1.Y), dir);
        }
        else
        {
            RasterizeEdge(p0, p1, dir);
        }

        static bool Crosses(float a, float b, float x) => (a < x && b > x) || (a > x && b < x);

        static Point AtX(Point a, Point b, float x) => new(x, a.Y + ((x - a.X) * (b.Y - a.Y) / (b.X - a.X)));
    }

    /// <summary>
    /// Deposits an edge that lies within [0, width] horizontally and [0, height] vertically, with
    /// <paramref name="p0"/> above <paramref name="p1"/>.
    /// </summary>
    /// <remarks>
    /// Stepping x row by row rounds, and on a long or steep edge the rounding can carry x a hair past the canvas,
    /// which would index outside the row. The edge lies within [0, width], so x is held there.
    /// </remarks>
    private void RasterizeEdge(Point p0, Point p1, float dir)
    {
        float width = _width;
        var dxdy = (p1.X - p0.X) / (p1.Y - p0.Y);
        var x = Math.Clamp(p0.X, 0, width);
        var yStart = (int)MathF.Floor(p0.Y);
        var yEnd = Math.Min(_height, (int)MathF.Ceiling(p1.Y));
        var a = _acc;

        for (var y = yStart; y < yEnd; y++)
        {
            var row = y * _stride;
            var dy = MathF.Min(y + 1, p1.Y) - MathF.Max(y, p0.Y);
            var xNext = Math.Clamp(x + dxdy * dy, 0, width);
            var d = dy * dir;
            float x0 = MathF.Min(x, xNext), x1 = MathF.Max(x, xNext);
            var x0Floor = MathF.Floor(x0);
            var x0i = (int)x0Floor;
            var x1Ceil = MathF.Ceiling(x1);
            var x1i = (int)x1Ceil;

            if (x1i <= x0i + 1)
            {
                // The edge stays within one pixel column in this row.
                var xmf = 0.5f * (x + xNext) - x0Floor;
                a[row + x0i] += d - d * xmf;
                a[row + x0i + 1] += d * xmf;
            }
            else
            {
                var s = 1f / (x1 - x0);
                var x0f = x0 - x0Floor;
                var a0 = 0.5f * s * (1 - x0f) * (1 - x0f);
                var x1f = x1 - x1Ceil + 1;
                var am = 0.5f * s * x1f * x1f;
                a[row + x0i] += d * a0;
                if (x1i == x0i + 2)
                {
                    a[row + x0i + 1] += d * (1 - a0 - am);
                }
                else
                {
                    var a1 = s * (1.5f - x0f);
                    a[row + x0i + 1] += d * (a1 - a0);
                    for (var xi = x0i + 2; xi < x1i - 1; xi++) a[row + xi] += d * s;
                    var a2 = a1 + (x1i - x0i - 3) * s;
                    a[row + x1i - 1] += d * (1 - a2 - am);
                }
                a[row + x1i] += d * am;
            }
            x = xNext;
        }
    }

    /// <summary>Resolves coverage into 8-bit alpha, writing <c>Width</c> bytes per row at <paramref name="stride"/>.</summary>
    /// <remarks>
    /// Edges deposit only around themselves, so most cells of a large outline's canvas are +0, and adding +0 leaves the
    /// running sum, and so the coverage, as it is. Runs of +0 cells (found on their bits, which a vector search can
    /// compare) are therefore one fill with the coverage before them; every other cell, -0 included, is summed. The
    /// bytes are those of summing every cell.
    /// </remarks>
    public void Resolve(Span<byte> destination, int stride, FillRule rule)
    {
        var bits = MemoryMarshal.Cast<float, uint>(_acc.AsSpan());
        for (var y = 0; y < _height; y++)
        {
            float acc = 0;
            byte coverage = 0;
            var row = _acc.AsSpan(y * _stride, _width);
            var rowBits = bits.Slice(y * _stride, _width);
            var dst = destination.Slice(y * stride, _width);
            for (var x = 0; x < row.Length;)
            {
                if (rowBits[x] == 0)
                {
                    var run = rowBits[x..].IndexOfAnyExcept(0u);
                    if (run < 0) run = row.Length - x;
                    dst.Slice(x, run).Fill(coverage);
                    x += run;
                    continue;
                }
                acc += row[x];
                coverage = Coverage(acc, rule);
                dst[x++] = coverage;
            }
        }
    }

    /// <summary>The 8-bit alpha of a running sum <paramref name="acc"/> (0 at the start of a row: 0 alpha).</summary>
    private static byte Coverage(float acc, FillRule rule)
    {
        float cov;
        if (rule == FillRule.NonZero)
        {
            cov = MathF.Min(1f, MathF.Abs(acc));
        }
        else
        {
            var m = MathF.Abs(acc) % 2f;
            cov = m > 1f ? 2f - m : m;
        }
        return (byte)(cov * 255f + 0.5f);
    }

    /// <summary>The accumulation cells, rows <c>Width + 2</c> apart, for tests that resolve them by the definition.</summary>
    internal ReadOnlySpan<float> Cells => _acc.AsSpan(0, _stride * _height);
}
