using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Interop.Linux;
using Cis.Rendering.OpenGL;

namespace Cis.Platform.Linux;

/// <summary>
/// Draws with the OpenGL renderer into the window's surface, through an EGL window surface on a <c>wl_egl_window</c>
/// (<see cref="IGLPresenter"/>).
/// </summary>
/// <remarks>
/// <para>
/// The view paces frames as it does for the CPU renderer: it asks for the surface's frame callback on the UI thread
/// before a frame is drawn, and sets the buffer scale or the viewport's destination there too, all of which the swap
/// commits with the frame's buffer. So the presenter asks for nothing itself; it lets a frame be shown only while the
/// window can be (<c>presenting</c>), and a frame drawn while it can't (a capture of a hidden window) is drawn without
/// taking a buffer. Every frame is swapped by the render thread, synchronous ones too: the configure they answer is
/// acknowledged on the UI thread before they are drawn, and the swap's commit carries their buffer.
/// </para>
/// <para>
/// The renderer owns the presenter, which owns the <c>wl_egl_window</c> but not the <c>wl_surface</c>: the view
/// destroys that after the render loop has disposed the surface, and the connection after every view's.
/// </para>
/// </remarks>
internal sealed class GLWindowSurface : IRenderSurface
{
    private readonly GLRenderer _renderer;
    private readonly WindowPresenter _presenter;
    private readonly nint _display;
    private readonly nint _surface;

    private GLWindowSurface(GLRenderer renderer, WindowPresenter presenter, nint display, nint surface)
    {
        _renderer = renderer;
        _presenter = presenter;
        _display = display;
        _surface = surface;
    }

    /// <summary>
    /// Creates the surface for <paramref name="surface"/> on the render thread, or returns null when no OpenGL 4.5 core
    /// context can be made on the connection's display.
    /// </summary>
    /// <param name="presenting">Whether the frame being rendered may be shown (the window can be), read as each frame renders.</param>
    /// <param name="cornerRadius">The radius the window's corners are cut to, in device pixels; read as each frame renders.</param>
    public static GLWindowSurface? TryCreate(WaylandConnection wayland, nint surface, Func<bool> presenting, Func<float> cornerRadius)
    {
        var presenter = new WindowPresenter(wayland.Display, surface, presenting, cornerRadius);
        GLRenderer? renderer;
        try
        {
            renderer = GLRenderer.TryCreate(presenter, new MaskAtlas());
        }
        catch
        {
            presenter.Dispose();
            throw;
        }
        if (renderer is null)
        {
            presenter.Dispose();
            return null;
        }
        // The renderer owns the presenter from here.
        return new GLWindowSurface(renderer, presenter, wayland.Display, surface);
    }

    public string Name => "OpenGL";

    public long GpuMemory => _renderer.DeviceAllocatedSize;

    public RendererCaches Caches => _renderer.Caches;

    /// <remarks>
    /// A frame that changed nothing isn't swapped (the renderer has nothing to show), but the view asked for the frame
    /// callback that paces the next one, and may have changed the buffer's geometry, expecting this frame's commit to
    /// carry them: the surface is committed without a new buffer then.
    /// </remarks>
    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage, bool synchronous)
    {
        _presenter.Swapped = false;
        var result = _renderer.Render(scene, size, scale, damage);
        if (result == RenderResult.Presented && !_presenter.Swapped && _presenter.CanPresent)
        {
            WlSurface.Commit(_surface);
            _ = WaylandClient.wl_display_flush(_display);
        }
        return result;
    }

    /// <summary>Synchronous frames were swapped by the render thread already (see the remarks).</summary>
    public void ShowScheduled()
    {
    }

    /// <summary>Swaps are committed as they are made: nothing to wait for.</summary>
    public void WaitUntilScheduled()
    {
    }

    public CapturedFrame? Capture(float scale)
    {
        var (width, height) = (_renderer.PixelWidth, _renderer.PixelHeight);
        if (width == 0 || height == 0) return null;
        var pixels = new byte[width * height * 4];
        return _renderer.TryReadPixels(pixels) ? new CapturedFrame(width, height, scale, pixels) : null;
    }

    /// <summary>Disposes the renderer, which destroys its window surface, then the presenter's <c>wl_egl_window</c>.</summary>
    public void Dispose() => _renderer.Dispose();

    /// <summary>The view's surface as the OpenGL renderer draws into it, paced by the view (see the remarks above).</summary>
    private sealed class WindowPresenter : IGLPresenter
    {
        private readonly Func<bool> _presenting;
        private readonly Func<float> _cornerRadius;
        private nint _window;

        public WindowPresenter(nint display, nint surface, Func<bool> presenting, Func<float> cornerRadius)
        {
            _presenting = presenting;
            _cornerRadius = cornerRadius;
            NativeDisplay = display;
            _window = WaylandEgl.wl_egl_window_create(surface, 1, 1);
            if (_window == 0) throw new InvalidOperationException("wl_egl_window_create failed.");
            (Width, Height) = (1, 1);
        }

        public nint NativeDisplay { get; }

        public nint NativeWindow => _window;

        public int Width { get; private set; }

        public int Height { get; private set; }

        public float CornerRadius => _cornerRadius();

        public void Resize(int width, int height)
        {
            WaylandEgl.wl_egl_window_resize(_window, width, height, 0, 0);
            (Width, Height) = (width, height);
        }

        /// <summary>Whether the frame being rendered may be shown (the window can be).</summary>
        public bool CanPresent => _presenting();

        /// <summary>Whether the frame rendered last was swapped into the window.</summary>
        public bool Swapped { get; set; }

        public bool TryAcquire() => _presenting();

        /// <summary>The view asked for the frame callback and set the buffer's geometry before the frame was drawn.</summary>
        public void Presenting() => Swapped = true;

        public void Dispose()
        {
            if (_window != 0) WaylandEgl.wl_egl_window_destroy(_window);
            _window = 0;
        }
    }
}
