using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Cis.Interop.Linux;

/// <summary>Receives the events of a proxy, already told apart by opcode (each generated interface's dispatcher).</summary>
internal unsafe interface IWaylandDispatcher
{
    /// <summary>Handles event <paramref name="opcode"/> of <paramref name="proxy"/>, its arguments as libwayland passes them.</summary>
    void Dispatch(nint proxy, uint opcode, WlArgument* args);
}

/// <summary>
/// What the generated protocol bindings share: the interface tables they define in native memory, the one unmanaged
/// dispatcher every listened-to proxy's events go through, and what an unhandled event's resources need.
/// </summary>
/// <remarks>
/// <para>
/// A proxy is listened to with <see cref="Listen"/>: its dispatcher data is a GC handle to the managed
/// <see cref="IWaylandDispatcher"/>, freed when the proxy is destroyed through the bindings (a destructor request or
/// <see cref="Destroy"/>). Proxies made by others (EGL's) are never listened to here.
/// </para>
/// <para>
/// Events are dispatched while libwayland dispatches a queue, on the thread that called it. An exception a handler
/// throws can't cross back into libwayland: the dispatcher keeps the first one, and whoever dispatched rethrows it
/// with <see cref="ThrowIfDispatchFailed"/> once the call returns.
/// </para>
/// </remarks>
internal static unsafe class WaylandProxies
{
    [ThreadStatic] private static ExceptionDispatchInfo? s_failure;

    /// <summary>Makes <paramref name="dispatcher"/> receive the events of <paramref name="proxy"/>.</summary>
    public static void Listen(nint proxy, IWaylandDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        if (proxy == 0) throw new ArgumentException("No proxy to listen to.", nameof(proxy));
        var handle = GCHandle.Alloc(dispatcher);
        if (WaylandClient.wl_proxy_add_dispatcher(proxy, &Dispatch, GCHandle.ToIntPtr(handle), 0) != 0)
        {
            handle.Free();
            throw new InvalidOperationException("The proxy already has a listener.");
        }
    }

    /// <summary>
    /// Frees what <see cref="Listen"/> kept for <paramref name="proxy"/>, before the proxy is destroyed; nothing for one
    /// never listened to.
    /// </summary>
    public static void Forget(nint proxy)
    {
        if (proxy == 0) return;
        var data = WaylandClient.wl_proxy_get_listener(proxy);
        if (data != 0) GCHandle.FromIntPtr(data).Free();
    }

    /// <summary>Destroys a proxy client-side (<c>wl_proxy_destroy</c>), for interfaces without a destructor request.</summary>
    public static void Destroy(nint proxy)
    {
        if (proxy == 0) return;
        Forget(proxy);
        WaylandClient.wl_proxy_destroy(proxy);
    }

    /// <summary>Rethrows the first exception an event handler threw on this thread since the last call, if any.</summary>
    public static void ThrowIfDispatchFailed()
    {
        var failure = s_failure;
        if (failure is null) return;
        s_failure = null;
        failure.Throw();
    }

    [UnmanagedCallersOnly]
    private static int Dispatch(nint data, nint target, uint opcode, nint message, WlArgument* args)
    {
        try
        {
            var dispatcher = (IWaylandDispatcher)GCHandle.FromIntPtr(data).Target!;
            dispatcher.Dispatch(target, opcode, args);
        }
        catch (Exception e)
        {
            s_failure ??= ExceptionDispatchInfo.Capture(e);
        }
        return 0;
    }

    // ---- for the generated bindings ----------------------------------------------------------------------------

    /// <summary>A request or event of an interface being defined: its name, signature and argument interfaces.</summary>
    internal readonly record struct Message(string Name, string Signature, WlInterface*[] Types);

    /// <summary>Native memory for an interface's table, filled in later by <see cref="Define"/>.</summary>
    internal static WlInterface* Allocate() => (WlInterface*)NativeMemory.AllocZeroed((nuint)sizeof(WlInterface));

    /// <summary>Fills in an interface's table; it lives as long as the process, as libwayland's own do.</summary>
    internal static void Define(WlInterface* iface, string name, int version, ReadOnlySpan<Message> requests, ReadOnlySpan<Message> events)
    {
        iface->Name = Utf8(name);
        iface->Version = version;
        iface->MethodCount = requests.Length;
        iface->Methods = Messages(requests);
        iface->EventCount = events.Length;
        iface->Events = Messages(events);
    }

    private static WlMessage* Messages(ReadOnlySpan<Message> messages)
    {
        if (messages.IsEmpty) return null;
        var table = (WlMessage*)NativeMemory.AllocZeroed((nuint)(sizeof(WlMessage) * messages.Length));
        for (var i = 0; i < messages.Length; i++)
        {
            table[i].Name = Utf8(messages[i].Name);
            table[i].Signature = Utf8(messages[i].Signature);
            var types = messages[i].Types;
            var array = (WlInterface**)NativeMemory.AllocZeroed((nuint)(sizeof(nint) * Math.Max(types.Length, 1)));
            for (var t = 0; t < types.Length; t++) array[t] = types[t];
            table[i].Types = array;
        }
        return table;
    }

    private static byte* Utf8(string text)
    {
        var count = Encoding.UTF8.GetByteCount(text);
        var bytes = (byte*)NativeMemory.Alloc((nuint)count + 1);
        Encoding.UTF8.GetBytes(text, new Span<byte>(bytes, count));
        bytes[count] = 0;
        return bytes;
    }

    /// <summary>The NUL-terminated UTF-8 of <paramref name="text"/> in <paramref name="buffer"/>, or a new array when it is too small.</summary>
    internal static Span<byte> Utf8(string text, Span<byte> buffer)
    {
        var count = Encoding.UTF8.GetByteCount(text);
        var bytes = count < buffer.Length ? buffer[..(count + 1)] : new byte[count + 1];
        Encoding.UTF8.GetBytes(text, bytes);
        bytes[count] = 0;
        return bytes;
    }

    /// <summary>The string an event's <c>s</c> argument points to; null for a null one.</summary>
    internal static string? String(byte* utf8) => utf8 is null ? null : Marshal.PtrToStringUTF8((nint)utf8);

    /// <summary>What an event's handler that doesn't take a file descriptor does with it: closes it.</summary>
    internal static void CloseUnhandled(int fd)
    {
        if (fd >= 0) _ = Libc.close(fd);
    }

    /// <summary>What an event's handler that doesn't take a new object does with it: destroys it.</summary>
    internal static void DestroyUnhandled(nint proxy) => Destroy(proxy);

    /// <summary>The version of the object a request is sent on, for the objects it makes.</summary>
    internal static uint VersionOf(nint proxy) => WaylandClient.wl_proxy_get_version(proxy);
}
