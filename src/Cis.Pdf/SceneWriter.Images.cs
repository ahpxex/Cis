using System.Numerics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;

namespace Cis.Pdf;

internal sealed partial class SceneWriter
{
    /// <summary>The resolution a blurred shadow is drawn at, at least: 300 dots per inch.</summary>
    private const float ShadowPixelsPerPoint = 300f / 72;

    /// <summary>The most pixels a shadow's image has along each side.</summary>
    private const int MaxShadowSide = 2048;

    private readonly Dictionary<(Bitmap Bitmap, int X, int Y, int Width, int Height), string> _bitmaps = [];
    private readonly Dictionary<(int Surface, long Sequence, int X, int Y, int Width, int Height), string> _videoFrames = [];
    private readonly Dictionary<ShadowKey, string> _shadows = [];
    private readonly CoverageRasterizer _rasterizer = new();
    private readonly RasterizerSink _sink = new();

    // ---- bitmaps -----------------------------------------------------------------------------------------

    /// <summary>
    /// Draws (part of) a bitmap: its original pixels as an image, cropped to the whole pixels the source rectangle
    /// touches, so the image holds nothing that isn't drawn and its edges are the source's (no neighboring pixels
    /// are interpolated in); a source rectangle that cuts pixels is clipped to the destination.
    /// </summary>
    private void DrawBitmap(in SceneOp op)
    {
        var bitmap = (Bitmap)op.Payload!;
        if (Crop(op, bitmap.Width, bitmap.Height) is not var (left, top, right, bottom)) return;
        var crop = (bitmap, left, top, right - left, bottom - top);
        if (!_bitmaps.TryGetValue(crop, out var name))
        {
            name = Images.Write(_resources, bitmap.Pixels[((top * bitmap.Stride) + (left * 4))..], right - left, bottom - top, bitmap.Stride);
            _bitmaps.Add(crop, name);
        }
        DrawImage(op, name, left, top, right, bottom);
    }

    /// <summary>
    /// Draws (part of) a video frame as a bitmap is drawn: the picture the scene holds, as it is now. One picture drawn
    /// several times is written once, keyed by its surface and sequence as renderers key it (the frame object is reused
    /// for later pictures).
    /// </summary>
    private void DrawVideoFrame(in SceneOp op)
    {
        var frame = (VideoFrame)op.Payload!;
        if (Crop(op, frame.Width, frame.Height) is not var (left, top, right, bottom)) return;
        var crop = (frame.Surface.Id, frame.Sequence, left, top, right - left, bottom - top);
        if (!_videoFrames.TryGetValue(crop, out var name))
        {
            name = Images.Write(_resources, frame.Pixels[((top * frame.Stride) + (left * 4))..], right - left, bottom - top, frame.Stride, bgra: true);
            _videoFrames.Add(crop, name);
        }
        DrawImage(op, name, left, top, right, bottom);
    }

    /// <summary>
    /// The whole pixels of a <paramref name="width"/> x <paramref name="height"/> image the op's source rectangle
    /// touches, or null when it draws nothing.
    /// </summary>
    private (int Left, int Top, int Right, int Bottom)? Crop(in SceneOp op, int width, int height)
    {
        Rect destination = op.Rect, source = op.SourceRect;
        if (destination.IsEmpty || source.IsEmpty || op.Value * _alpha <= 0) return null;
        int left = Math.Max(0, (int)MathF.Floor(source.Left)), top = Math.Max(0, (int)MathF.Floor(source.Top));
        int right = Math.Min(width, (int)MathF.Ceiling(source.Right)), bottom = Math.Min(height, (int)MathF.Ceiling(source.Bottom));
        return right <= left || bottom <= top ? null : (left, top, right, bottom);
    }

    /// <summary>Draws the image <paramref name="name"/>, the crop of its source the edges give, into the op's destination.</summary>
    private void DrawImage(in SceneOp op, string name, int left, int top, int right, int bottom)
    {
        Rect destination = op.Rect, source = op.SourceRect;
        var alpha = op.Value * _alpha;
        var transform = Transform;
        _content.Op("q");
        if (!transform.IsIdentity) _content.Matrix(transform).Op("cm");
        if (alpha < 1) _content.Name(_resources.State(alpha)).Op("gs");
        if (left != source.Left || top != source.Top || right != source.Right || bottom != source.Bottom)
        {
            _path.Begin(_content, Matrix3x2.Identity).Rectangle(destination);
            _content.Op("W").Op("n");
        }
        // Source pixels to the destination, the image's top row at the crop's top.
        float sx = destination.Width / source.Width, sy = destination.Height / source.Height;
        _content.Reals((right - left) * sx, 0, 0, -(bottom - top) * sy,
            destination.X + ((left - source.X) * sx), destination.Y + ((bottom - source.Y) * sy)).Op("cm");
        _content.Name(name).Op("Do").Op("Q");
    }

    // ---- shadows -----------------------------------------------------------------------------------------

    /// <summary>
    /// Draws a box shadow: PDF has no blur, so a blurred shadow is an image, the shadow's color through a soft mask of
    /// the blurred shape; a shadow without blur is the shape itself. A shadow left out inside its box is clipped to
    /// everything but the box, an exact edge rather than an image's.
    /// </summary>
    /// <remarks>
    /// The blur is drawn in the shadow's own space, as <see cref="DrawingContext.DrawBoxShadow"/> defines it: a
    /// Gaussian with a standard deviation of half the blur radius, out to three of them, of the shape grown by the
    /// spread (corners growing and shrinking with it, square ones staying square). The image goes through the same
    /// transform, so a rotated or scaled shadow is the transformed blur. It has at least
    /// <see cref="ShadowPixelsPerPoint"/> pixels a point, and at least two a standard deviation.
    /// </remarks>
    private void DrawBoxShadow(in SceneOp op)
    {
        var shape = op.Rect.Offset(op.Offset).Inflate(op.Spread);
        if (shape.IsEmpty) return;
        var color = op.Brush.ColorAt(shape.Center);
        var alpha = Math.Clamp(color.A, 0, 1) * _alpha;
        if (alpha <= 0) return;
        var r = op.Radius;
        var spread = op.Spread;
        var radius = new CornerRadius(Spread(r.TopLeft, spread), Spread(r.TopRight, spread), Spread(r.BottomRight, spread), Spread(r.BottomLeft, spread));
        var transform = Transform;
        var points = MathF.Sqrt(MathF.Abs(transform.GetDeterminant()));
        var sigma = op.Value * 0.5f;

        _content.Op("q");
        if (!transform.IsIdentity) _content.Matrix(transform).Op("cm");
        if (alpha < 1) _content.Name(_resources.State(alpha)).Op("gs");
        // A negligible blur is none, as the renderers have it: a hundredth of a pixel at one pixel a point.
        if (sigma * points <= 0.01f)
        {
            if (op.OutsideOnly) ClipOutside(shape, op.Rect, op.Radius);
            _content.Reals(Math.Clamp(color.R, 0, 1), Math.Clamp(color.G, 0, 1), Math.Clamp(color.B, 0, 1)).Op("rg");
            _path.Begin(_content, Matrix3x2.Identity);
            AddRoundedRect(shape, radius);
            _content.Op("f").Op("Q");
            return;
        }

        var extent = shape.Inflate(3 * sigma);
        var scale = MathF.Max(ShadowPixelsPerPoint * points, 2 / sigma);
        scale = MathF.Min(scale, MaxShadowSide / MathF.Max(extent.Width, extent.Height));
        var width = Math.Max(1, (int)MathF.Ceiling(extent.Width * scale));
        var height = Math.Max(1, (int)MathF.Ceiling(extent.Height * scale));
        var key = new ShadowKey(shape.Size, radius, sigma, scale, color with { A = 1 });
        if (!_shadows.TryGetValue(key, out var name))
        {
            name = ShadowImage(shape, radius, extent, sigma, scale, width, height, color);
            _shadows.Add(key, name);
        }
        if (op.OutsideOnly) ClipOutside(extent, op.Rect, op.Radius);
        _content.Reals(width / scale, 0, 0, -height / scale, extent.X, extent.Y + (height / scale)).Op("cm");
        _content.Name(name).Op("Do").Op("Q");

        static float Spread(float corner, float spread) => corner > 0 ? MathF.Max(0, corner + spread) : 0;
    }

    /// <summary>Clips to <paramref name="outer"/> less the (rounded) <paramref name="box"/>: the even-odd rule leaves the box out.</summary>
    private void ClipOutside(Rect outer, Rect box, CornerRadius radius)
    {
        _path.Begin(_content, Matrix3x2.Identity).Rectangle(outer.Union(box).Inflate(1));
        AddRoundedRect(box, radius);
        _content.Op("W*").Op("n");
    }

    /// <summary>
    /// Writes the image of a blurred shadow: <paramref name="color"/> through the coverage of the rounded
    /// <paramref name="shape"/> blurred by <paramref name="sigma"/>, over <paramref name="extent"/> at
    /// <paramref name="scale"/> pixels a unit, from its top-left corner.
    /// </summary>
    private string ShadowImage(Rect shape, CornerRadius radius, Rect extent, float sigma, float scale, int width, int height, Color color)
    {
        var coverage = new byte[width * height];
        _rasterizer.Reset(width, height);
        _sink.Begin(_rasterizer, Matrix3x2.CreateTranslation(-extent.X, -extent.Y) * Matrix3x2.CreateScale(scale), 0.1f);
        Outlines.AddRoundedRect(_sink, shape, radius);
        _sink.End();
        _rasterizer.Resolve(coverage, width, FillRule.NonZero);
        GaussianBlur.Apply(coverage, width, height, sigma * scale);

        var rgb = new byte[width * height * 3];
        byte red = Level(color.R), green = Level(color.G), blue = Level(color.B);
        for (var i = 0; i < rgb.Length; i += 3)
        {
            rgb[i] = red;
            rgb[i + 1] = green;
            rgb[i + 2] = blue;
        }
        return Images.WriteImage(_resources, rgb, coverage, width, height);

        static byte Level(float v) => (byte)MathF.Round(Math.Clamp(v, 0, 1) * 255);
    }

    /// <summary>
    /// What a shadow's image depends on: the shape's size (its position only moves the image), corners, blur, the
    /// resolution and the color.
    /// </summary>
    private readonly record struct ShadowKey(Size Size, CornerRadius Radius, float Sigma, float Scale, Color Color);
}
