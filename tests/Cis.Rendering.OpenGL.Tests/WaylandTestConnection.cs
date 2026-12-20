using System.Runtime.InteropServices;
using System.Text;

namespace Cis.Rendering.OpenGL.Tests;

/// <summary>
/// A connection to the test compositor (<see cref="WaylandCompositor"/>) with its <c>wl_compositor</c> bound, which
/// makes the windows' surfaces.
/// </summary>
/// <remarks>
/// The few libwayland-client calls this needs are bound here, privately: the platform's own bindings
/// (<c>Cis.Interop.Linux</c>'s Wayland classes) belong to the Linux backend, which the renderer doesn't depend on.
/// Requests go through <c>wl_proxy_marshal_array_flags</c> with the interfaces libwayland-client exports, as the
/// protocol headers' inline functions do. Used from one thread at a time.
/// </remarks>
internal sealed unsafe partial class WaylandTestConnection : IDisposable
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
    private nint* _listener;
    private Global* _global;

    /// <summary>Connects to the compositor at <paramref name="socket"/>.</summary>
    public WaylandTestConnection(string socket)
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
            if (_compositor == 0) throw new InvalidOperationException("Couldn't bind wl_compositor.");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>The <c>wl_display*</c>.</summary>
    public nint Display => _display;

    /// <summary>A new <c>wl_surface</c> with no role.</summary>
    public nint CreateSurface()
    {
        var arguments = stackalloc Argument[1];
        arguments[0] = default;
        var surface = MarshalArrayFlags(_compositor, CompositorCreateSurface, Interface("wl_surface_interface"), ProxyGetVersion(_compositor), 0, arguments);
        if (surface == 0) throw new InvalidOperationException("Couldn't make a wl_surface.");
        return surface;
    }

    /// <summary>Destroys a surface made by <see cref="CreateSurface"/>.</summary>
    public void DestroySurface(nint surface)
    {
        ObjectDisposedException.ThrowIf(_display == 0, this);
        _ = MarshalArrayFlags(surface, SurfaceDestroy, 0, ProxyGetVersion(surface), MarshalDestroy, null);
    }

    /// <summary>Sends what is queued and waits for the compositor to have handled it.</summary>
    public void Roundtrip()
    {
        if (DisplayRoundtrip(_display) < 0) throw new InvalidOperationException($"The compositor ended the connection ({DisplayGetError(_display)}).");
    }

    public void Dispose()
    {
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
