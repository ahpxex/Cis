using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text;
using Cis.Graphics.Rasterization;
using Cis.Graphics.Svg;

namespace Cis.Graphics;

/// <summary>
/// A picture made of shapes, read from an SVG file: sharp at whatever size it is drawn.
/// </summary>
/// <remarks>
/// <para>
/// It has SVG's shapes and paths, groups, transforms, fills and strokes with dashes, gradients (with any number of
/// colors, reflected and repeated, a focus), patterns, clip paths, masks, opacity, blend modes, filters, <c>use</c> and
/// <c>symbol</c>, nested pictures, <c>viewBox</c> and <c>preserveAspectRatio</c>, <c>style</c> attributes and simple
/// style sheets, and pictures in the file itself. It has no text (what is shown to people is better drawn by the app,
/// in its language; drawing programs write text as outlines when asked), markers, HTML, animation or scripts: what it
/// doesn't have isn't drawn, and the rest is.
/// </para>
/// <para>
/// Filters have blurs, shadows, offsets, floods, color matrices and transfer functions, blending, compositing,
/// merging, morphology and tiles. Of the steps they lack, turbulence, lighting and pictures make nothing, and
/// displacement and convolution leave what they are given as it is; CSS's filter functions do nothing.
/// </para>
/// <para>
/// Data is untrusted. Nothing outside the file is read, how deep it nests and how much it draws are limited, and a
/// file that isn't well formed or goes past a limit fails with <see cref="InvalidDataException"/>.
/// </para>
/// <para>
/// Colors are composited as they are encoded, in sRGB, as browsers do. Immutable, and can be drawn from any thread.
/// </para>
/// </remarks>
public sealed class SvgImage : DrawableImage
{
    private readonly SvgNode _root;
    private readonly Lock _lock = new();

    /// <summary>What was recorded for the sizes drawn last, the newest first: a picture is often drawn at two, when it shows in two places.</summary>
    private readonly (Size Size, float Scale, DisplayList List)?[] _recorded = new (Size, float, DisplayList)?[2];

    private SvgImage(SvgNode root, Size size, string? title)
    {
        _root = root;
        NaturalSize = size;
        Title = title;
    }

    /// <summary>
    /// The size the file gives: its <c>width</c> and <c>height</c>, the size of its <c>viewBox</c> if it gives neither,
    /// and 300 by 150 if it gives nothing, as in a browser.
    /// </summary>
    public override Size NaturalSize { get; }

    /// <summary>What the file calls the picture (its <c>title</c>), for people who can't see it; null if nothing.</summary>
    public string? Title { get; }

    /// <summary>Reads an SVG.</summary>
    /// <param name="currentColor">The color of what the file paints in <c>currentColor</c>, as icons often do; black by default.</param>
    /// <exception cref="InvalidDataException">The data isn't an SVG, isn't well formed, or goes past a limit.</exception>
    public static SvgImage Decode(ReadOnlySpan<byte> svg, Color? currentColor = null)
    {
        var root = SvgXml.Read(svg);
        var (node, size) = SvgBuilder.Build(root, currentColor ?? Colors.Black);
        string? title = null;
        foreach (var child in root.Children)
        {
            if (child.Name == "title" && child.Text.Trim() is { Length: > 0 } text)
            {
                title = text;
                break;
            }
        }
        return new SvgImage(node, size, title);
    }

    /// <summary>Reads an SVG written as text, in code say; see <see cref="Decode"/>.</summary>
    /// <exception cref="InvalidDataException">The text isn't an SVG, isn't well formed, or goes past a limit.</exception>
    public static SvgImage Parse(string svg, Color? currentColor = null)
    {
        ArgumentNullException.ThrowIfNull(svg);
        return Decode(Encoding.UTF8.GetBytes(svg), currentColor);
    }

    /// <summary>As <see cref="Decode"/>, with false in place of the exception.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> svg, [NotNullWhen(true)] out SvgImage? image, Color? currentColor = null)
    {
        try
        {
            image = Decode(svg, currentColor);
            return true;
        }
        catch (InvalidDataException)
        {
            image = null;
            return false;
        }
    }

    /// <summary>Reads just the size, from the start of the file; false if it isn't an SVG.</summary>
    public static bool TryReadSize(ReadOnlySpan<byte> svg, out Size size)
    {
        try
        {
            size = SvgBuilder.NaturalSize(SvgXml.Read(svg, rootOnly: true));
            return true;
        }
        catch (InvalidDataException)
        {
            size = default;
            return false;
        }
    }

    /// <summary>Whether data starts as an SVG does: with an <c>svg</c> element, after a declaration, comments and a document type if it has them.</summary>
    internal static bool HasSignature(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) data = data[3..];
        data = data.TrimStart(" \t\r\n"u8);
        if (data.IsEmpty || data[0] != '<') return false;
        if (data.StartsWith("<svg"u8)) return true;
        if (!data.StartsWith("<?xml"u8) && !data.StartsWith("<!--"u8) && !data.StartsWith("<!DOCTYPE"u8)) return false;
        // A license in a comment may come first; an HTML page doesn't have an svg element this early.
        return data[..Math.Min(data.Length, 8192)].IndexOf("<svg"u8) >= 0;
    }

    /// <summary>
    /// Draws the picture stretched over <paramref name="destination"/>. Shapes are drawn as shapes; the parts renderers
    /// have no operation for are made into bitmaps for <paramref name="scale"/> device pixels to a unit, and are
    /// sharpest when the destination starts and ends at whole ones.
    /// </summary>
    /// <remarks>What it takes is kept for the size it was drawn at last, and the one before, so drawing it again takes nothing.</remarks>
    public void Draw(DrawingContext context, Rect destination, float scale)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        if (destination.IsEmpty || !float.IsFinite(destination.X + destination.Y + destination.Width + destination.Height)) return;
        context.DrawDisplayList(Recorded(destination.Size, scale), Matrix3x2.CreateTranslation(destination.X, destination.Y));
    }

    private DisplayList Recorded(Size size, float scale)
    {
        lock (_lock)
        {
            for (var i = 0; i < _recorded.Length; i++)
            {
                if (_recorded[i] is not { } known || known.Size != size || known.Scale != scale) continue;
                (_recorded[0], _recorded[i]) = (known, _recorded[0]);
                return known.List;
            }
            var list = SvgRecorder.Record(_root, NaturalSize, size, scale);
            (_recorded[1], _recorded[0]) = (_recorded[0], (size, scale, list));
            return list;
        }
    }

    /// <summary>The picture as a bitmap of a size in pixels, stretched to it: for what takes only bitmaps.</summary>
    public Bitmap Rasterize(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        // What is worked on takes four times what comes of it.
        if ((long)width * height > ImageDecoder.DefaultMaxPixels) throw new ArgumentOutOfRangeException(nameof(width), $"{width} x {height} is more than the {ImageDecoder.DefaultMaxPixels} pixels an image may have.");
        var toPixels = Matrix3x2.CreateScale(width / NaturalSize.Width, height / NaturalSize.Height);
        return new SvgRasterizer((long)width * height).Render([_root], toPixels, new PixelRect(0, 0, width, height));
    }
}
