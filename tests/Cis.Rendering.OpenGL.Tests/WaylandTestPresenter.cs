using System.Runtime.InteropServices;
using System.Text;
using Cis.Interop.Linux;
using Cis.Rendering.Gpu.Testing;

namespace Cis.Rendering.OpenGL.Tests;

/// <summary>
/// A window of the test compositor (<see cref="WaylandCompositor"/>) a renderer presents into: a connection of its own,
/// a <c>wl_surface</c> with no role (never mapped, which the renderer doesn't need) and the <c>wl_egl_window</c> on it.
/// Each frame's framebuffer is read back as it is presented, before the swap, so the tests see what the window was given.
/// </summary>
/// <remarks>
/// The few libwayland-client calls this needs are bound here, privately: the platform's own bindings
/// (<c>Cis.Interop.Linux</c>'s Wayland classes) belong to the Linux backend, which the renderer doesn't depend on.
/// Requests go through <c>wl_proxy_marshal_array_flags</c> with the interfaces libwayland-client exports, as the
/// protocol headers' inline functions do.
/// </remarks>
internal sealed unsafe partial class WaylandTestPresenter : IGLPresenter, ITestDisplay
{
    private const string Client = "libwayland-client.so.0";
    private const uint MarshalDestroy = 1;
    private const uint DisplayGetRegistry = 1;
    private const uint RegistryBind = 0;
    private const uint CompositorCreateSurface = 0;
    private const uint SurfaceDestroy = 0;

    private nint _display;
    private nint _registry;
    private nint _compositor;
    private nint _surface;
    private nint _window;
    private nint* _listener;
    private Global* _global;
    private byte[]? _shown;

    /// <summary>Connects to the compositor at <paramref name="socket"/> and makes a 1 x 1 window there.</summary>
    public WaylandTestPresenter(string socket)
    {
        var bytes = Encoding.UTF8.GetBytes(socket + "\0");
        fixed (byte* name = bytes) _display = DisplayConnect(name);
        if (_display == 0) throw new InvalidOperationException($"Couldn't connect to the Wayland compositor at {socket}.");
        try
        {
            var arguments = stackalloc Argument[4];
            arguments[0] = default;
            _registry = MarshalArrayFlags(_display, DisplayGetRegistry, Interface("wl_registry_interface"), ProxyGetVersion(_display), 0, arguments);
            _listener = (nint*)NativeMemory.Alloc(2, (nuint)sizeof(nint));
            _listener[0] = (nint)(delegate* unmanaged<void*, nint, uint, byte*, uint, void>)&OnGlobal;
            _listener[1] = (nint)(delegate* unmanaged<void*, nint, uint, void>)&OnGlobalRemove;
            _global = (Global*)NativeMemory.AllocZeroed((nuint)sizeof(Global));
            if (ProxyAddListener(_registry, (nint)_listener, _global) != 0) throw new InvalidOperationException("wl_registry already had a listener.");
            if (DisplayRoundtrip(_display) < 0) throw new InvalidOperationException($"The compositor ended the connection ({DisplayGetError(_display)}).");
            if (_global->Name == 0) throw new InvalidOperationException("The compositor offers no wl_compositor.");

            var compositor = Interface("wl_compositor_interface");
            var version = Math.Min(_global->Version, 4u);
            arguments[0].Unsigned = _global->Name;
            arguments[1].Pointer = *(nint*)compositor;
            arguments[2].Unsigned = version;
            arguments[3] = default;
            _compositor = MarshalArrayFlags(_registry, RegistryBind, compositor, version, 0, arguments);
            arguments[0] = default;
            _surface = MarshalArrayFlags(_compositor, CompositorCreateSurface, Interface("wl_surface_interface"), version, 0, arguments);
            if (_compositor == 0 || _surface == 0) throw new InvalidOperationException("Couldn't make a wl_surface.");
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

    public nint NativeDisplay => _display;

    public nint NativeWindow => _window;

    public int Width { get; private set; }

    public int Height { get; private set; }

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
        if (_surface != 0) _ = MarshalArrayFlags(_surface, SurfaceDestroy, 0, ProxyGetVersion(_surface), MarshalDestroy, null);
        _surface = 0;
        if (_compositor != 0) ProxyDestroy(_compositor);
        _compositor = 0;
        if (_registry != 0) ProxyDestroy(_registry);
        _registry = 0;
        if (_display != 0) DisplayDisconnect(_display);
        _display = 0;
        if (_listener is not null) NativeMemory.Free(_listener);
        _listener = null;
        if (_global is not null) NativeMemory.Free(_global);
        _global = null;
    }

    // ---- libwayland-client ---------------------------------------------------------------------------------------

    /// <summary>What the registry listener found: the compositor global's name and version.</summary>
    private struct Global
    {
        public uint Name;
        public uint Version;
    }

    /// <summary><c>union wl_argument</c>.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 8)]
    private struct Argument
    {
        [FieldOffset(0)] public uint Unsigned;
        [FieldOffset(0)] public nint Pointer;
    }

    private static readonly Lazy<nint> s_library = new(() => NativeLibrary.Load(Client));

    /// <summary>The <c>wl_interface</c> libwayland-client exports as <paramref name="symbol"/>.</summary>
    private static nint Interface(string symbol) => NativeLibrary.GetExport(s_library.Value, symbol);

    [UnmanagedCallersOnly]
    private static void OnGlobal(void* data, nint registry, uint name, byte* interfaceName, uint version)
    {
        try
        {
            if (Marshal.PtrToStringUTF8((nint)interfaceName) != "wl_compositor") return;
            var global = (Global*)data;
            global->Name = name;
            global->Version = version;
        }
        catch (Exception e)
        {
            // Nothing may unwind into libwayland; the test finds no compositor and says so.
            Console.Error.WriteLine(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnGlobalRemove(void* data, nint registry, uint name)
    {
    }

    [LibraryImport(Client, EntryPoint = "wl_display_connect")]
    private static partial nint DisplayConnect(byte* name);

    [LibraryImport(Client, EntryPoint = "wl_display_disconnect")]
    private static partial void DisplayDisconnect(nint display);

    [LibraryImport(Client, EntryPoint = "wl_display_roundtrip")]
    private static partial int DisplayRoundtrip(nint display);

    [LibraryImport(Client, EntryPoint = "wl_display_get_error")]
    private static partial int DisplayGetError(nint display);

    [LibraryImport(Client, EntryPoint = "wl_proxy_marshal_array_flags")]
    private static partial nint MarshalArrayFlags(nint proxy, uint opcode, nint @interface, uint version, uint flags, Argument* arguments);

    [LibraryImport(Client, EntryPoint = "wl_proxy_add_listener")]
    private static partial int ProxyAddListener(nint proxy, nint implementation, void* data);

    [LibraryImport(Client, EntryPoint = "wl_proxy_get_version")]
    private static partial uint ProxyGetVersion(nint proxy);

    [LibraryImport(Client, EntryPoint = "wl_proxy_destroy")]
    private static partial void ProxyDestroy(nint proxy);
}
