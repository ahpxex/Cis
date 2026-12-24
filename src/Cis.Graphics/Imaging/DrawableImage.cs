namespace Cis.Graphics;

/// <summary>
/// A picture an app shows: a <see cref="Bitmap"/> (pixels), or an <see cref="AnimatedBitmap"/> (pixels that change as time
/// passes). <see cref="ImageDecoder.DecodeImage"/> gives
/// whichever a file is.
/// </summary>
/// <remarks>Immutable, so any thread may use one. There are no other kinds: code may tell them apart with a <c>switch</c>.</remarks>
public abstract class DrawableImage
{
    private protected DrawableImage()
    {
    }

    /// <summary>The picture's own size: a one unit for each of its pixels.</summary>
    public abstract Size NaturalSize { get; }
}
