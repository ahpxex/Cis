namespace Cis.Generators.Jpeg;

/// <summary>
/// The synthetic pictures the JPEG suite encodes: what JPEG finds hard, that is smooth gradients, hard color edges,
/// thin lines and noise, drawn from a seed.
/// </summary>
/// <remarks>
/// The pictures were first drawn in Python with Pillow 12.2, and are drawn here pixel for pixel the same: the random
/// numbers are <see cref="PythonRandom"/>'s, and the rectangles and lines are drawn as Pillow's <c>Draw.c</c> draws
/// them (a filled rectangle's corners both inside it, a one-pixel line by Bresenham's algorithm with its last point
/// added), so the images already encoded from them don't change.
/// </remarks>
internal static class SuitePicture
{
    /// <summary>The picture of the size and seed, as 8-bit RGB rows from the top.</summary>
    public static byte[] Draw(int width, int height, int seed)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var random = new PythonRandom(seed);
        var picture = new Picture(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                picture.Set(x, y, ((x * 255) / Math.Max(1, width - 1), (y * 255) / Math.Max(1, height - 1), ((x + y) * 7) % 256));
        }
        for (var i = 0; i < Math.Max(1, width * height / 600); i++)
        {
            int x0 = random.Below(width), y0 = random.Below(height);
            var x1 = x0 + random.Range(1, Math.Max(2, width / 3));
            var y1 = y0 + random.Range(1, Math.Max(2, height / 3));
            var color = Color(random);
            if (random.NextDouble() < 0.5)
            {
                picture.FillRectangle(x0, y0, x1, y1, color);
            }
            else
            {
                picture.Line(x0, y0, x1, y1, color);
                picture.Point(x1, y1, color);
            }
        }
        for (var i = 0; i < width * height / 20; i++)
        {
            int x = random.Below(width), y = random.Below(height);
            picture.Set(x, y, Color(random));
        }
        return picture.Pixels;
    }

    private static (int R, int G, int B) Color(PythonRandom random)
    {
        var r = random.Below(256);
        var g = random.Below(256);
        return (r, g, random.Below(256));
    }

    private sealed class Picture(int width, int height)
    {
        public byte[] Pixels { get; } = new byte[width * height * 3];

        public void Set(int x, int y, (int R, int G, int B) color)
        {
            var i = (y * width + x) * 3;
            Pixels[i] = (byte)color.R;
            Pixels[i + 1] = (byte)color.G;
            Pixels[i + 2] = (byte)color.B;
        }

        /// <summary>A point, dropped outside the picture (Pillow's <c>point32</c>).</summary>
        public void Point(int x, int y, (int R, int G, int B) color)
        {
            if (x >= 0 && x < width && y >= 0 && y < height) Set(x, y, color);
        }

        /// <summary>A filled rectangle with both corners in it, clipped (Pillow's <c>ImagingDrawRectangle</c> with fill).</summary>
        public void FillRectangle(int x0, int y0, int x1, int y1, (int R, int G, int B) color)
        {
            if (y0 > y1) (y0, y1) = (y1, y0);
            if (y0 < 0) y0 = 0;
            else if (y0 >= height) return;
            if (y1 < 0) return;
            if (y1 > height) y1 = height;
            for (var y = y0; y <= y1; y++) HorizontalLine(x0, y, x1, color);
        }

        /// <summary>A row of points from x0 to x1 inclusive, clipped (Pillow's <c>hline32</c>).</summary>
        private void HorizontalLine(int x0, int y, int x1, (int R, int G, int B) color)
        {
            if (y < 0 || y >= height) return;
            if (x0 < 0) x0 = 0;
            else if (x0 >= width) return;
            if (x1 < 0) return;
            if (x1 >= width) x1 = width - 1;
            for (var x = x0; x <= x1; x++) Set(x, y, color);
        }

        /// <summary>A one-pixel line without its last point, by Bresenham's algorithm (Pillow's <c>line32</c>).</summary>
        public void Line(int x0, int y0, int x1, int y1, (int R, int G, int B) color)
        {
            var dx = x1 - x0;
            var xs = 1;
            if (dx < 0) (dx, xs) = (-dx, -1);
            var dy = y1 - y0;
            var ys = 1;
            if (dy < 0) (dy, ys) = (-dy, -1);

            if (dx == 0)
            {
                for (var i = 0; i < dy; i++, y0 += ys) Point(x0, y0, color);
            }
            else if (dy == 0)
            {
                for (var i = 0; i < dx; i++, x0 += xs) Point(x0, y0, color);
            }
            else if (dx > dy)
            {
                var n = dx;
                dy += dy;
                var e = dy - dx;
                dx += dx;
                for (var i = 0; i < n; i++)
                {
                    Point(x0, y0, color);
                    if (e >= 0)
                    {
                        y0 += ys;
                        e -= dx;
                    }
                    e += dy;
                    x0 += xs;
                }
            }
            else
            {
                var n = dy;
                dx += dx;
                var e = dx - dy;
                dy += dy;
                for (var i = 0; i < n; i++)
                {
                    Point(x0, y0, color);
                    if (e >= 0)
                    {
                        x0 += xs;
                        e -= dy;
                    }
                    e += dx;
                    y0 += ys;
                }
            }
        }
    }
}
