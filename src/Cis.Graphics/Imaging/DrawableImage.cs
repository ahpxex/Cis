namespace Cis.Graphics;

/// <summary>
/// A picture an app shows: a <see cref="Bitmap"/> (pixels), an <see cref="AnimatedBitmap"/> (pixels that change as time
/// passes) or an <see cref="SvgImage"/> (shapes). <see cref="ImageDecoder.DecodeImage"/> gives whichever a file is.
/// </summary>
/// <remarks>Immutable, so any thread may use one. There are no other kinds: code may tell them apart with a <c>switch</c>.</remarks>
public abstract class DrawableImage
{
    private protected DrawableImage()
    {
    }

    /// <summary>The picture's own size: a unit for each of its pixels, or the size an SVG says it has.</summary>
    public abstract Size NaturalSize { get; }
}
