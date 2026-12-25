using Cis.Graphics;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The image a drag the app started shows under the pointer: a surface given to the compositor as the drag's icon
/// (<c>wl_data_device.start_drag</c>), which it moves with the pointer, the pointer keeping its place in the image.
/// </summary>
/// <remarks>
/// <para>
/// The icon's top-left corner starts at the pointer; the surface is offset by where the pointer is in the image
/// (<c>wl_surface.offset</c> from version 5, <c>attach</c>'s offset before it), once, so a later image takes the same
/// place. The image is drawn into the drag's bounds: through a viewport onto their logical size where the compositor
/// has viewports, the buffer of the view's scale (or the image's own size, when it is smaller); without, at the nearest
/// integer scale, a smaller image showing at its size from the corner. A larger image is first scaled down to the
/// bounds' pixels, so a drag never sends more than they hold.
/// </para>
/// <para>
/// Each image is a buffer in shared memory, written once; one replaced is destroyed when the compositor lets it go,
/// and every one when the icon goes.
/// </para>
/// </remarks>
internal sealed class WaylandDragIcon : WlBuffer.IEvents
{
    private readonly WaylandConnection _wayland;
    private readonly Rect _bounds;
    private readonly Point _pointer;
    private readonly float _scale;
    private readonly List<nint> _buffers = [];
    private nint _viewport;
    private bool _placed;

    /// <param name="bounds">Where the image is in the view as the drag starts.</param>
    /// <param name="pointer">Where the pointer is in the view then, which keeps its place in the image.</param>
    /// <param name="scale">The view's scale, device pixels to a unit.</param>
    public WaylandDragIcon(WaylandConnection wayland, Rect bounds, Point pointer, float scale)
    {
        _wayland = wayland;
        _bounds = bounds;
        _pointer = pointer;
        _scale = scale;
        Surface = WlCompositor.CreateSurface(wayland.Compositor);
        if (wayland.Viewporter != 0) _viewport = WpViewporter.GetViewport(wayland.Viewporter, Surface);
    }

    /// <summary>The icon's surface; 0 once disposed.</summary>
    public nint Surface { get; private set; }

    /// <summary>Shows <paramref name="image"/> as the icon, in place of the one it showed.</summary>
    public void Show(Bitmap image)
    {
        if (Surface == 0) return;
        var width = Math.Max(1, (int)MathF.Round(_bounds.Width));
        var height = Math.Max(1, (int)MathF.Round(_bounds.Height));
        int bufferScale;
        int bufferWidth, bufferHeight;
        if (_viewport != 0)
        {
            bufferScale = 1;
            image = Fit(image, Math.Max(1, (int)MathF.Round(_bounds.Width * _scale)), Math.Max(1, (int)MathF.Round(_bounds.Height * _scale)));
            (bufferWidth, bufferHeight) = (image.Width, image.Height);
            WpViewport.SetDestination(_viewport, width, height);
        }
        else
        {
            // A buffer's size is a whole number of its scale's pixels.
            bufferScale = Math.Max(1, (int)MathF.Round(_scale));
            (bufferWidth, bufferHeight) = (width * bufferScale, height * bufferScale);
            image = Fit(image, bufferWidth, bufferHeight);
        }
        var buffer = WaylandImages.CreateBuffer(_wayland.Shm, image, bufferWidth, bufferHeight);
        if (buffer == 0) return;
        WlBuffer.Listen(buffer, this);
        _buffers.Add(buffer);
        if (WaylandProxies.VersionOf(Surface) >= WlSurface.SetBufferScaleSince) WlSurface.SetBufferScale(Surface, bufferScale);
        // The pointer keeps its place in the image: the corner, which starts at the pointer, moves back by it, once.
        var (dx, dy) = _placed ? (0, 0) : (-(int)MathF.Round(_pointer.X - _bounds.X), -(int)MathF.Round(_pointer.Y - _bounds.Y));
        _placed = true;
        if (WaylandProxies.VersionOf(Surface) >= WlSurface.OffsetSince)
        {
            WlSurface.Attach(Surface, buffer, 0, 0);
            if (dx != 0 || dy != 0) WlSurface.Offset(Surface, dx, dy);
        }
        else
        {
            WlSurface.Attach(Surface, buffer, dx, dy);
        }
        WlSurface.DamageBuffer(Surface, 0, 0, bufferWidth, bufferHeight);
        WlSurface.Commit(Surface);
    }

    /// <summary><paramref name="image"/>, scaled down to fit <paramref name="width"/> by <paramref name="height"/> pixels where it is larger.</summary>
    private static Bitmap Fit(Bitmap image, int width, int height) =>
        image.Width > width || image.Height > height ? BitmapScaler.Downscale(image, Math.Min(width, image.Width), Math.Min(height, image.Height)) : image;

    void WlBuffer.IEvents.Release(nint proxy)
    {
        // The last buffer stays the icon's; one replaced goes once the compositor lets it go.
        if (_buffers.Count == 0 || _buffers[^1] == proxy || !_buffers.Remove(proxy)) return;
        WlBuffer.Destroy(proxy);
    }

    public void Dispose()
    {
        if (Surface == 0) return;
        if (_viewport != 0) WpViewport.Destroy(_viewport);
        _viewport = 0;
        WlSurface.Destroy(Surface);
        Surface = 0;
        foreach (var buffer in _buffers) WlBuffer.Destroy(buffer);
        _buffers.Clear();
    }
}
