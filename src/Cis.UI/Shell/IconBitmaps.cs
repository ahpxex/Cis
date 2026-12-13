using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;

namespace Cis.UI;

/// <summary>Draws a <see cref="VectorIcon"/> into a bitmap, for a picture the system shows rather than the app (a status item's).</summary>
internal static class IconBitmaps
{
    /// <summary>
    /// The icon drawn as large as fits a square of <paramref name="pixels"/> on a side, <paramref name="scale"/> pixels
    /// a point, in opaque black where it covers: what a template picture needs, which only its alpha counts in. Its
    /// lines are as thick as they are drawn in the window at that size and scale.
    /// </summary>
    public static Bitmap Render(VectorIcon icon, int pixels, float scale)
    {
        ArgumentNullException.ThrowIfNull(icon);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixels);
        var unit = pixels / icon.GridSize;
        var transform = Matrix3x2.CreateScale(unit);
        // As VectorIcon.Draw has it, in grid units: a point and a half while a unit is a point or less, then growing.
        var pointsPerUnit = unit / scale;
        var width = MathF.Max(1.25f * icon.GridSize / 16, 1.5f / pointsPerUnit);
        const float Tolerance = 0.1f;
        var rasterizer = new CoverageRasterizer();
        var part = new byte[pixels * pixels];
        var alpha = new float[pixels * pixels];
        foreach (var p in icon.Parts)
        {
            rasterizer.Reset(pixels, pixels);
            var outline = Flattener.Flatten(p.Path, transform, Tolerance);
            if (p.IsFilled)
            {
                rasterizer.AddContours(outline);
            }
            else
            {
                var style = new StrokeStyle(width * p.Weight * unit, LineCap.Round, LineJoin.Round);
                rasterizer.AddContours(Stroker.Stroke(outline, style, Tolerance));
            }
            rasterizer.Resolve(part, pixels, p.IsFilled ? p.Path.FillRule : FillRule.NonZero);
            // Parts drawn over one another, as one brush paints them.
            for (var i = 0; i < part.Length; i++)
            {
                var a = part[i] / 255f;
                alpha[i] = a + (alpha[i] * (1 - a));
            }
        }
        var rgba = new byte[pixels * pixels * 4];
        for (var i = 0; i < alpha.Length; i++)
        {
            // Premultiplied black: only alpha.
            rgba[(i * 4) + 3] = (byte)MathF.Round(alpha[i] * 255);
        }
        return new Bitmap(pixels, pixels, rgba);
    }
}
