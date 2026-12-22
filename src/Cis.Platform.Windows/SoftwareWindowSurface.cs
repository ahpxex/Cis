using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Interop.Windows;
using Cis.Rendering.D3D11;
using Cis.Rendering.Software;

namespace Cis.Platform.Windows;

/// <summary>
/// Draws with the CPU renderer and copies the pixels into the window with GDI: the fallback where no Direct3D 11 device
/// can be made, and the one <c>CIS_RENDERER=software</c> asks for.
/// </summary>
/// <remarks>
/// <para>
/// A frame drawn on the render thread is copied into the window there (<c>GetDC</c> and <c>SetDIBitsToDevice</c>,
/// which any thread may use on a window's device context); only what the frame drew is copied
/// (<see cref="SoftwareRenderer.Drawn"/>). A synchronous frame (the window is changing size) is copied by the UI thread
/// instead, in <see cref="ShowScheduled"/>, once the render thread is idle, so it shows with the size the window has
/// now. The window's own painting (<c>WM_PAINT</c>, when the system lost what it showed) is answered from the frame
/// drawn last, by <see cref="Paint"/> on the UI thread, again only while the render thread is idle: the renderer's
/// pixels are then still.
/// </para>
/// <para>
/// The renderer's pixels are premultiplied BGRA rows from the top, which a top-down 32-bit DIB takes as they are; the
/// window is opaque, so the alpha is ignored.
/// </para>
/// <para>
/// A see-through window (<paramref name="composed"/>) has no surface GDI could copy into: each frame is uploaded whole
/// into a composition swap chain instead (<see cref="CompositionUploader"/>), on the render thread, synchronous ones too,
/// as the GPU renderer's are presented (the UI thread waits for them inside the size message). The compositor keeps
/// what was shown last, so there is nothing to paint. Where the session can't compose (it stopped being able to since
/// the window was made), the frame isn't shown, and the next one tries again.
/// </para>
/// </remarks>
internal sealed unsafe class SoftwareWindowSurface(nint hwnd, bool composed) : IRenderSurface
{
    private readonly SoftwareRenderer _renderer = new();
    private CompositionUploader? _uploader;
    private volatile bool _scheduled;

    public string Name => "Software";

    public long GpuMemory => 0;

    public RendererCaches Caches => _renderer.Caches;

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage, bool synchronous)
    {
        var result = _renderer.Render(scene, size, scale, damage);
        if (result != RenderResult.Presented || _renderer.PixelWidth == 0 || _renderer.PixelHeight == 0) return result;
        if (composed) return Upload() ? result : RenderResult.Skipped;
        if (synchronous)
        {
            _scheduled = true;
            return result;
        }
        var hdc = User32.GetDC(hwnd);
        if (hdc == 0) return RenderResult.Skipped;
        try
        {
            Copy(hdc, _renderer.Drawn);
        }
        finally
        {
            _ = User32.ReleaseDC(hwnd, hdc);
        }
        return result;
    }

    /// <summary>Shows the frame drawn in a see-through window, the uploader made with its first frame.</summary>
    private bool Upload()
    {
        var (width, height) = (_renderer.PixelWidth, _renderer.PixelHeight);
        _uploader ??= CompositionUploader.TryCreate(hwnd, width, height);
        return _uploader is not null && _uploader.Show(_renderer.Pixels, width, height);
    }

    /// <summary>Copies the last synchronous frame into the window. On the UI thread, while the render thread is idle.</summary>
    public void ShowScheduled()
    {
        if (!_scheduled) return;
        _scheduled = false;
        var hdc = User32.GetDC(hwnd);
        if (hdc == 0) return;
        try
        {
            Copy(hdc, new PixelRect(0, 0, _renderer.PixelWidth, _renderer.PixelHeight));
        }
        finally
        {
            _ = User32.ReleaseDC(hwnd, hdc);
        }
    }

    /// <summary>Frames are copied as they are drawn: nothing is in flight.</summary>
    public void WaitUntilScheduled()
    {
    }

    /// <summary>
    /// Paints the frame drawn last into <paramref name="hdc"/> (the window's, from <c>BeginPaint</c>). On the UI
    /// thread, while the render thread is idle.
    /// </summary>
    public void Paint(nint hdc)
    {
        if (_renderer.PixelWidth == 0 || _renderer.PixelHeight == 0) return;
        _scheduled = false;
        Copy(hdc, new PixelRect(0, 0, _renderer.PixelWidth, _renderer.PixelHeight));
    }

    public CapturedFrame? Capture(float scale) =>
        _renderer.PixelWidth == 0 || _renderer.PixelHeight == 0
            ? null
            : new CapturedFrame(_renderer.PixelWidth, _renderer.PixelHeight, scale, _renderer.Pixels.ToArray());

    private void Copy(nint hdc, PixelRect region)
    {
        var (width, height) = (_renderer.PixelWidth, _renderer.PixelHeight);
        region = region.Intersect(new PixelRect(0, 0, width, height));
        if (region.IsEmpty) return;
        var header = new Gdi32.BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(Gdi32.BITMAPINFOHEADER),
            biWidth = width,
            // Negative: the rows are stored from the top.
            biHeight = -height,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = Gdi32.BI_RGB,
        };
        fixed (byte* pixels = _renderer.Pixels)
        {
            // For a top-down DIB the scan lines count from the top: the region's rows are lines Y to Y + Height of the
            // whole image, given with the source's bottom-left origin as GDI measures it.
            _ = Gdi32.SetDIBitsToDevice(hdc, region.X, region.Y, (uint)region.Width, (uint)region.Height,
                region.X, height - region.Y - region.Height, 0, (uint)height, pixels, &header, Gdi32.DIB_RGB_COLORS);
        }
    }

    public void Dispose()
    {
        _uploader?.Dispose();
        _uploader = null;
        _renderer.Dispose();
    }
}
