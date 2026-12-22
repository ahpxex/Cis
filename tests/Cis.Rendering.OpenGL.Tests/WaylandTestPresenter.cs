using Cis.Interop.Linux;
using Cis.Rendering.Gpu.Testing;

namespace Cis.Rendering.OpenGL.Tests;

/// <summary>
/// A window of the test compositor (<see cref="WaylandCompositor"/>) a renderer presents into: a <c>wl_surface</c> with
/// no role (never mapped, which the renderer doesn't need) and the <c>wl_egl_window</c> on it, on a connection of its
/// own or one shared with other windows, as the platform's windows share the app's. Each frame's framebuffer is read
/// back as it is presented, before the swap, so the tests see what the window was given.
/// </summary>
internal sealed unsafe class WaylandTestPresenter : IGLPresenter, ITestDisplay
{
    private readonly WaylandTestConnection _connection;
    private readonly bool _ownsConnection;
    private nint _surface;
    private nint _window;
    private byte[]? _shown;

    /// <summary>Connects to the compositor at <paramref name="socket"/> and makes a 1 x 1 window there.</summary>
    public WaylandTestPresenter(string socket)
        : this(new WaylandTestConnection(socket), ownsConnection: true)
    {
    }

    /// <summary>Makes a 1 x 1 window on <paramref name="connection"/>, which it disconnects when disposed if it <paramref name="ownsConnection"/>.</summary>
    public WaylandTestPresenter(WaylandTestConnection connection, bool ownsConnection = false)
    {
        _connection = connection;
        _ownsConnection = ownsConnection;
        try
        {
            _surface = connection.CreateSurface();
            _window = WaylandEgl.wl_egl_window_create(_surface, 1, 1);
            if (_window == 0) throw new InvalidOperationException("wl_egl_window_create failed.");
            (Width, Height) = (1, 1);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public nint NativeDisplay => _connection.Display;

    public nint NativeWindow => _window;

    public int Width { get; private set; }

    public int Height { get; private set; }

    public float CornerRadius { get; set; }

    public bool Available { get; set; } = true;

    public int Presented { get; private set; }

    /// <summary>How many times the renderer resized the window.</summary>
    public int Resizes { get; private set; }

    public void Resize(int width, int height)
    {
        Assert.True(width > 0 && height > 0, $"The window was resized to {width} x {height}.");
        WaylandEgl.wl_egl_window_resize(_window, width, height, 0, 0);
        (Width, Height) = (width, height);
        Resizes++;
    }

    public bool TryAcquire() => Available;

    /// <summary>Reads the framebuffer about to be swapped, its rows bottom first as GL keeps them, into top-first rows.</summary>
    public void Presenting()
    {
        int width = Width, height = Height, row = width * 4;
        // The window surface is bound, and EGL took the buffer it draws into at the window's size.
        var display = Egl.eglGetCurrentDisplay();
        var surface = Egl.eglGetCurrentSurface(Egl.EGL_DRAW);
        int surfaceWidth = 0, surfaceHeight = 0;
        Assert.True(Egl.eglQuerySurface(display, surface, Egl.EGL_WIDTH, &surfaceWidth) != 0 && Egl.eglQuerySurface(display, surface, Egl.EGL_HEIGHT, &surfaceHeight) != 0,
            "The window surface isn't bound when the frame is presented.");
        Assert.Equal((width, height), (surfaceWidth, surfaceHeight));
        var bottomFirst = new byte[row * height];
        GL.glBindFramebuffer(GL.GL_READ_FRAMEBUFFER, 0);
        GL.glReadBuffer(GL.GL_BACK);
        fixed (byte* pixels = bottomFirst) GL.glReadPixels(0, 0, width, height, GL.GL_BGRA, GL.GL_UNSIGNED_BYTE, pixels);
        var shown = new byte[bottomFirst.Length];
        for (var y = 0; y < height; y++) bottomFirst.AsSpan((height - 1 - y) * row, row).CopyTo(shown.AsSpan(y * row));
        _shown = shown;
        Presented++;
    }

    public byte[] Read(int width, int height)
    {
        Assert.Equal((Width, Height), (width, height));
        return _shown ?? throw new InvalidOperationException("Nothing was presented.");
    }

    /// <summary>Disposed by the renderer that owns it, after its window surface; again by the test, which does nothing.</summary>
    public void Dispose()
    {
        if (_window != 0) WaylandEgl.wl_egl_window_destroy(_window);
        _window = 0;
        if (_surface != 0) _connection.DestroySurface(_surface);
        _surface = 0;
        if (_ownsConnection) _connection.Dispose();
    }
}
