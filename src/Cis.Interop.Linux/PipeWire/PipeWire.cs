using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Cis.Interop.Linux;

/// <summary>
/// PipeWire's client library (<c>libpipewire-0.3.so.0</c>), what <see cref="PipeWireNodes"/> needs of it: a connection
/// on a descriptor, read by a thread of the library's, and the objects its registry announces.
/// </summary>
/// <remarks>
/// <para>
/// GStreamer's PipeWire plugin links the same library, so where the plugin is installed it is too; <see cref="IsAvailable"/>
/// says whether, before anything else here is called.
/// </para>
/// <para>
/// The calls on the core, the registry and a node are inline functions in PipeWire's headers: each object starts with
/// a <c>spa_interface</c>, its type's method table and what to call the methods on, which is part of the library's ABI.
/// They are called through it here in the same way (<see cref="CoreMethods"/>, <see cref="RegistryMethods"/>,
/// <see cref="NodeMethods"/>). The same goes for events: a table of functions, its layout fixed by its version.
/// </para>
/// </remarks>
internal static unsafe partial class PipeWire
{
    internal const string Library = "libpipewire-0.3.so.0";

    /// <summary><c>PW_ID_CORE</c>: the core's own id; an error on it is the connection's.</summary>
    public const uint IdCore = 0;

    /// <summary><c>PW_VERSION_REGISTRY</c>, <c>PW_VERSION_NODE</c>: the interfaces' versions.</summary>
    public const uint VersionInterface = 3;

    private static readonly Lazy<bool> s_available = new(() =>
    {
        if (!NativeLibrary.TryLoad(Library, out _)) return false;
        // Counted by the library: GStreamer's plugin calls it as well.
        pw_init(null, null);
        return true;
    });

    /// <summary>Whether the library is installed; loads and initializes it, once. Any thread.</summary>
    public static bool IsAvailable => s_available.Value;

    [LibraryImport(Library)]
    private static partial void pw_init(int* argc, byte*** argv);

    [LibraryImport(Library)]
    public static partial nint pw_thread_loop_new(byte* name, nint properties);

    [LibraryImport(Library)]
    public static partial void pw_thread_loop_destroy(nint loop);

    [LibraryImport(Library)]
    public static partial nint pw_thread_loop_get_loop(nint loop);

    [LibraryImport(Library)]
    public static partial int pw_thread_loop_start(nint loop);

    /// <summary>Stops the loop's thread and waits for it: no event comes after this. Not on that thread.</summary>
    [LibraryImport(Library)]
    public static partial void pw_thread_loop_stop(nint loop);

    [LibraryImport(Library)]
    private static partial nint pw_context_new(nint loop, nint properties, nuint userDataSize);

    /// <summary>Properties written as text, the caller's until they are given away.</summary>
    [LibraryImport(Library)]
    private static partial nint pw_properties_new_string(byte* text);

    /// <summary>A context on <paramref name="loop"/>, which may be destroyed at any time; 0 where it can't be made.</summary>
    /// <remarks>
    /// Up to PipeWire 1.0 a context starts its data thread as it is made, and ends it by a flag it sets from the thread
    /// that destroys the context as long as the data thread hasn't entered its loop. One that enters it in that moment
    /// has read the flag already, waits for events that never come, and is waited for without end. A thread that is
    /// cancelled, which <c>loop.cancel</c> asks for, ends wherever it is.
    /// </remarks>
    public static nint NewContext(nint loop)
    {
        fixed (byte* properties = "loop.cancel = true"u8) return pw_context_new(loop, pw_properties_new_string(properties), 0);
    }

    [LibraryImport(Library)]
    public static partial void pw_context_destroy(nint context);

    /// <summary>A core on the connection <paramref name="fd"/>, which is PipeWire's to close from now, whether or not this fails (null).</summary>
    [LibraryImport(Library)]
    public static partial Interface* pw_context_connect_fd(nint context, int fd, nint properties, nuint userDataSize);

    /// <summary>Ends the connection and destroys what was made on it.</summary>
    [LibraryImport(Library)]
    public static partial int pw_core_disconnect(Interface* core);

    /// <summary>Connects to the daemon the library finds (its configuration and the process's variables say which); null where it can't.</summary>
    [LibraryImport(Library)]
    public static partial Interface* pw_context_connect(nint context, nint properties, nuint userDataSize);

    /// <summary>The core's connection, taken from it (the caller's now), or a negative error; the core is only to be disconnected after.</summary>
    [LibraryImport(Library)]
    public static partial int pw_core_steal_fd(Interface* core);

    /// <summary>
    /// A connection to the user's PipeWire that nothing was sent on yet, for a client of its own; null where PipeWire
    /// isn't installed or running. Any thread.
    /// </summary>
    public static SafeFileHandle? Connect()
    {
        if (!IsAvailable) return null;
        // Its loop never runs: the client that connects, only to hand the connection over, never gets to say anything.
        var loop = pw_thread_loop_new(null, 0);
        if (loop == 0) return null;
        var context = NewContext(pw_thread_loop_get_loop(loop));
        try
        {
            if (context == 0) return null;
            var core = pw_context_connect(context, 0, 0);
            if (core is null) return null;
            var fd = pw_core_steal_fd(core);
            _ = pw_core_disconnect(core);
            return fd < 0 ? null : new SafeFileHandle(fd, ownsHandle: true);
        }
        finally
        {
            if (context != 0) pw_context_destroy(context);
            pw_thread_loop_destroy(loop);
        }
    }

    /// <summary>Lets go of a client's side of an object, its listeners included.</summary>
    [LibraryImport(Library)]
    public static partial void pw_proxy_destroy(Interface* proxy);

    /// <summary><c>struct spa_interface</c>, what a core, a registry or a node starts with.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Interface
    {
        public byte* Type;
        public uint Version;
        /// <summary>The method table of the object's type.</summary>
        public void* Methods;
        /// <summary>What its methods are called on.</summary>
        public void* Object;
    }

    /// <summary><c>struct spa_hook</c>, a listener's place in an object's list: the listener's memory, zero to begin with, which must stay where it is until the object is destroyed.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Hook
    {
        public void* Next;
        public void* Previous;
        public void* Functions;
        public void* Data;
        public void* Removed;
        public void* Private;
    }

    /// <summary><c>struct pw_core_methods</c>, as far as it is used.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct CoreMethods
    {
        public uint Version;
        public delegate* unmanaged<void*, Hook*, CoreEvents*, void*, int> AddListener;
        public void* Hello;
        /// <summary>Asks for a <see cref="CoreEvents.Done"/> once all sent before is answered; its sequence number.</summary>
        public delegate* unmanaged<void*, uint, int, int> Sync;
        public void* Pong;
        public void* Error;
        public delegate* unmanaged<void*, uint, nuint, Interface*> GetRegistry;
    }

    /// <summary><c>struct pw_registry_methods</c>, as far as it is used.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RegistryMethods
    {
        public uint Version;
        public delegate* unmanaged<void*, Hook*, RegistryEvents*, void*, int> AddListener;
        public delegate* unmanaged<void*, uint, byte*, uint, nuint, Interface*> Bind;
    }

    /// <summary><c>struct pw_node_methods</c>, as far as it is used.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NodeMethods
    {
        public uint Version;
        public delegate* unmanaged<void*, Hook*, NodeEvents*, void*, int> AddListener;
    }

    /// <summary><c>struct pw_core_events</c>, version 0.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct CoreEvents
    {
        public uint Version;
        public void* Info;
        public delegate* unmanaged<void*, uint, int, void> Done;
        public void* Ping;
        public delegate* unmanaged<void*, uint, int, int, byte*, void> Error;
        public void* RemoveId;
        public void* BoundId;
        public void* AddMemory;
        public void* RemoveMemory;
    }

    /// <summary><c>struct pw_registry_events</c>, version 0.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RegistryEvents
    {
        public uint Version;
        public delegate* unmanaged<void*, uint, uint, byte*, uint, Dictionary*, void> Global;
        public delegate* unmanaged<void*, uint, void> GlobalRemove;
    }

    /// <summary><c>struct pw_node_events</c>, version 0.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NodeEvents
    {
        public uint Version;
        public delegate* unmanaged<void*, NodeInfo*, void> Info;
        public void* Parameter;
    }

    /// <summary><c>struct pw_node_info</c>, as far as it is used.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NodeInfo
    {
        public uint Id;
        public uint MaxInputPorts;
        public uint MaxOutputPorts;
        public ulong ChangeMask;
        public uint InputPorts;
        public uint OutputPorts;
        public int State;
        public byte* Error;
        public Dictionary* Properties;
    }

    /// <summary><c>struct spa_dict</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Dictionary
    {
        public uint Flags;
        public uint Count;
        public DictionaryItem* Items;
    }

    /// <summary><c>struct spa_dict_item</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct DictionaryItem
    {
        public byte* Key;
        public byte* Value;
    }
}
