using Cis.Graphics.Rasterization;

namespace Cis.Platform.Linux;

/// <summary>Cuts a window's corners round in the CPU renderer's pixels, as the OpenGL renderer does while it copies a frame into the window.</summary>
internal static class WindowCorners
{
    /// <summary>
    /// Fades the pixels of <paramref name="region"/> that are outside the corners of <paramref name="radius"/> (in
    /// pixels, at most half of either side; 0 leaves them square) of a frame of premultiplied BGRA rows of
    /// <paramref name="width"/> by <paramref name="height"/>. The region's pixels are the frame's own, not cut before.
    /// </summary>
    public static void Cut(Span<byte> pixels, int width, int height, PixelRect region, float radius)
    {
        if (radius <= 0) return;
        var reach = (int)MathF.Ceiling(radius);
        for (var y = region.Y; y < region.Y + region.Height; y++)
        {
            // The middle rows have no corner.
            if (y >= reach && y < height - reach) continue;
            var row = pixels.Slice(y * width * 4, width * 4);
            var end = region.X + region.Width;
            for (var x = region.X; x < end; x++)
            {
                if (x >= reach && x < width - reach)
                {
                    x = width - reach - 1;
                    continue;
                }
                var inside = Coverage(x, y, width, height, radius);
                if (inside >= 1) continue;
                foreach (ref var channel in row.Slice(x * 4, 4)) channel = (byte)MathF.Round(channel * inside);
            }
        }
    }

    /// <summary>
    /// How much of pixel (<paramref name="x"/>, <paramref name="y"/>) is inside the rounded window, by its center's
    /// distance from the corner's circle (the same in the OpenGL renderer's shader).
    /// </summary>
    internal static float Coverage(int x, int y, int width, int height, float radius)
    {
        var pastX = MathF.Abs(x + 0.5f - (width * 0.5f)) - ((width * 0.5f) - radius);
        var pastY = MathF.Abs(y + 0.5f - (height * 0.5f)) - ((height * 0.5f) - radius);
        if (pastX <= 0 || pastY <= 0) return 1;
        return Math.Clamp(radius - MathF.Sqrt((pastX * pastX) + (pastY * pastY)) + 0.5f, 0, 1);
    }
}
