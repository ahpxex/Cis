using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

/// <summary>
/// The functions of <c>libwayland-client.so.0</c> the backend calls: the connection, its event queues and reading, and
/// the two generic proxy calls every request and event goes through (<see cref="wl_proxy_marshal_array_flags"/>,
/// <see cref="wl_proxy_add_dispatcher"/>), so no variadic function and no listener table per interface is needed.
/// </summary>
internal static unsafe partial class WaylandClient
{
    private const string Library = "libwayland-client.so.0";

    /// <summary><c>WL_MARSHAL_FLAG_DESTROY</c>: the request destroys the proxy it is sent on.</summary>
    public const uint MarshalFlagDestroy = 1;

    [LibraryImport(Library)]
    public static partial nint wl_display_connect(byte* name);

    [LibraryImport(Library)]
    public static partial void wl_display_disconnect(nint display);

    [LibraryImport(Library)]
    public static partial int wl_display_get_fd(nint display);

    [LibraryImport(Library)]
    public static partial int wl_display_dispatch_pending(nint display);

    [LibraryImport(Library)]
    public static partial int wl_display_dispatch_queue(nint display, nint queue);

    [LibraryImport(Library)]
    public static partial int wl_display_dispatch_queue_pending(nint display, nint queue);

    [LibraryImport(Library)]
    public static partial int wl_display_prepare_read(nint display);

    [LibraryImport(Library)]
    public static partial int wl_display_prepare_read_queue(nint display, nint queue);

    [LibraryImport(Library)]
    public static partial int wl_display_read_events(nint display);

    [LibraryImport(Library)]
    public static partial void wl_display_cancel_read(nint display);

    [LibraryImport(Library)]
    public static partial int wl_display_flush(nint display);

    [LibraryImport(Library)]
    public static partial int wl_display_roundtrip(nint display);

    [LibraryImport(Library)]
    public static partial int wl_display_roundtrip_queue(nint display, nint queue);

    [LibraryImport(Library)]
    public static partial int wl_display_get_error(nint display);

    [LibraryImport(Library)]
    public static partial uint wl_display_get_protocol_error(nint display, WlInterface** iface, uint* id);

    [LibraryImport(Library)]
    public static partial nint wl_display_create_queue(nint display);

    [LibraryImport(Library)]
    public static partial void wl_event_queue_destroy(nint queue);

    [LibraryImport(Library)]
    public static partial nint wl_proxy_marshal_array_flags(nint proxy, uint opcode, WlInterface* iface, uint version, uint flags, WlArgument* args);

    [LibraryImport(Library)]
    public static partial int wl_proxy_add_dispatcher(
        nint proxy,
        delegate* unmanaged<nint, nint, uint, nint, WlArgument*, int> dispatcher,
        nint dispatcherData,
        nint data);

    [LibraryImport(Library)]
    public static partial nint wl_proxy_get_listener(nint proxy);

    [LibraryImport(Library)]
    public static partial uint wl_proxy_get_version(nint proxy);

    [LibraryImport(Library)]
    public static partial uint wl_proxy_get_id(nint proxy);

    [LibraryImport(Library)]
    public static partial byte* wl_proxy_get_class(nint proxy);

    [LibraryImport(Library)]
    public static partial void wl_proxy_destroy(nint proxy);

    [LibraryImport(Library)]
    public static partial void wl_proxy_set_queue(nint proxy, nint queue);

    [LibraryImport(Library)]
    public static partial nint wl_proxy_create_wrapper(nint proxy);

    [LibraryImport(Library)]
    public static partial void wl_proxy_wrapper_destroy(nint wrapper);
}

/// <summary><c>union wl_argument</c>: one argument of a request or event, as libwayland passes it.</summary>
[StructLayout(LayoutKind.Explicit, Size = 8)]
internal unsafe struct WlArgument
{
    /// <summary><c>i</c>: a signed integer, also a fixed-point number (<c>f</c>, 24.8) and a file descriptor (<c>h</c>).</summary>
    [FieldOffset(0)] public int I;

    /// <summary><c>u</c>: an unsigned integer, also an enum's value and an untyped new id's number.</summary>
    [FieldOffset(0)] public uint U;

    /// <summary><c>s</c>: a NUL-terminated UTF-8 string, maybe null.</summary>
    [FieldOffset(0)] public byte* S;

    /// <summary><c>o</c>: an object (a proxy), maybe null; for a new id in an event, the proxy libwayland made for it.</summary>
    [FieldOffset(0)] public nint O;

    /// <summary><c>a</c>: an array of bytes.</summary>
    [FieldOffset(0)] public WlArray* A;

    /// <summary>The 24.8 fixed-point number <paramref name="value"/> is nearest to (<c>wl_fixed_from_double</c>).</summary>
    public static int ToFixed(double value) => (int)Math.Round(value * 256.0);

    /// <summary>A 24.8 fixed-point number's value (<c>wl_fixed_to_double</c>).</summary>
    public static double FromFixed(int value) => value / 256.0;
}

/// <summary><c>struct wl_array</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WlArray
{
    public nuint Size;
    public nuint Alloc;
    public byte* Data;

    /// <summary>The array's bytes; empty for a null array.</summary>
    public static ReadOnlySpan<byte> Bytes(WlArray* array) =>
        array is null || array->Data is null ? default : new ReadOnlySpan<byte>(array->Data, checked((int)array->Size));
}

/// <summary><c>struct wl_message</c>: a request or event's name, signature and the interfaces of its object arguments.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WlMessage
{
    public byte* Name;
    public byte* Signature;
    public WlInterface** Types;
}

/// <summary><c>struct wl_interface</c>: an interface's name, version and messages.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WlInterface
{
    public byte* Name;
    public int Version;
    public int MethodCount;
    public WlMessage* Methods;
    public int EventCount;
    public WlMessage* Events;
}
