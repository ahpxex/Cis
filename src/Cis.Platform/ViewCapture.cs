using Cis.Graphics;

namespace Cis.Platform;

/// <summary>
/// The image a view's renderer drew, for automation and tests: what the view shows, read from the renderer rather
/// than the screen, so a window covered by others, or on a locked screen, can be captured too.
/// </summary>
/// <remarks>Call it on the UI thread.</remarks>
public interface IViewCapture
{
    /// <summary>
    /// Produces and draws a frame now, as when the display asks for one, whether or not the handler requested one and
    /// even while the view is hidden (covered, minimized, or on a locked screen, when the display asks for none): so
    /// automation can let a window catch up with what it was told, and read its state, wherever the window is.
    /// </summary>
    /// <remarks>
    /// What the handler throws takes the platform's failure path, as from a frame the display asked for: on a real
    /// platform it doesn't come out of this call.
    /// </remarks>
    void DrawFrame();

    /// <summary>
    /// Captures the view's latest frame. A view with a frame requested (its content changed since it last drew), or
    /// one that never drew, draws a frame first, even while hidden; so after the handler has nothing left to do the
    /// capture shows its current state.
    /// </summary>
    /// <returns>The frame, completed on the UI thread.</returns>
    /// <exception cref="InvalidOperationException">The renderer has no image to give (its device was lost), or the view closed first.</exception>
    Task<CapturedFrame> CaptureAsync();
}

/// <summary>A captured frame: premultiplied BGRA8 pixels in rows of <see cref="PixelWidth"/> * 4 bytes, top row first.</summary>
public sealed class CapturedFrame
{
    public CapturedFrame(int pixelWidth, int pixelHeight, float scale, byte[] pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pixelWidth);
        ArgumentOutOfRangeException.ThrowIfNegative(pixelHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Length != (long)pixelWidth * pixelHeight * 4)
            throw new ArgumentException($"Expected {(long)pixelWidth * pixelHeight * 4} bytes for {pixelWidth}×{pixelHeight} pixels.", nameof(pixels));
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        Scale = scale;
        Pixels = pixels;
    }

    public int PixelWidth { get; }

    public int PixelHeight { get; }

    /// <summary>Device pixels per logical unit.</summary>
    public float Scale { get; }

    public byte[] Pixels { get; }

    /// <summary>The frame as a PNG file (straight alpha).</summary>
    public byte[] EncodePng() => PngEncoder.EncodePremultipliedBgra(PixelWidth, PixelHeight, Pixels);
}
