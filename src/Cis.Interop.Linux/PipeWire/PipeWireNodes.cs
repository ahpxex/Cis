using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Cis.Interop.Linux;

/// <summary>A node PipeWire has: its id there, and the properties the registry and the node itself tell.</summary>
internal sealed record PipeWireNode(uint Id, IReadOnlyDictionary<string, string> Properties)
{
    /// <summary>The value of the property <paramref name="name"/>; null where the node doesn't say.</summary>
    public string? this[string name] => Properties.GetValueOrDefault(name);
}

/// <summary>
/// The nodes of one kind on a PipeWire connection given as a descriptor (the desktop portal's), followed as they come
/// and go for as long as the connection is open.
/// </summary>
/// <remarks>
/// <para>
/// GStreamer's own device provider can't be used on the portal's connection. The session manager sets what a sandboxed
/// app may do there after the portal handed the connection over, whereupon PipeWire announces every object a second
/// time, with nothing removed in between; the provider (<c>gstpipewiredeviceprovider.c</c>, the same in 1.4 and 1.6)
/// binds the default metadata again and links the same listener into a second list, and the process crashes as the
/// metadata's next event walks it. Here an object announced again is the one that is known.
/// </para>
/// <para>
/// The events come on a thread of PipeWire's; what they tell is read from any thread.
/// </para>
/// </remarks>
internal sealed unsafe class PipeWireNodes : IDisposable
{
    private const string NodeType = "PipeWire:Interface:Node";

    // The event tables, which PipeWire reads for as long as an object with a listener lives: the process's.
    private static readonly PipeWire.CoreEvents* s_coreEvents = CreateCoreEvents();
    private static readonly PipeWire.RegistryEvents* s_registryEvents = CreateRegistryEvents();
    private static readonly PipeWire.NodeEvents* s_nodeEvents = CreateNodeEvents();

    private readonly Predicate<PipeWireNode> _wanted;
    private readonly Action<Exception> _failed;
    private readonly Action<PipeWireNode?>? _gone;
    private readonly Lock _gate = new();
    // Under the gate, changed only on PipeWire's thread: in the order they came.
    private readonly List<Bound> _nodes = [];
    private readonly ManualResetEventSlim _listed = new();
    private readonly ManualResetEventSlim _any = new();
    private GCHandle _self;
    private nint _loop;
    private nint _context;
    private PipeWire.Interface* _core;
    private PipeWire.Interface* _registry;
    private PipeWire.Hook* _coreHook;
    private PipeWire.Hook* _registryHook;
    // PipeWire's thread's: the sync waited for, and how many came back.
    private int _sync;
    private int _synced;
    private volatile bool _closed;

    private PipeWireNodes(Predicate<PipeWireNode> wanted, Action<Exception> failed, Action<PipeWireNode?>? gone)
    {
        _wanted = wanted;
        _failed = failed;
        _gone = gone;
    }

    /// <summary>Whether the connection ended (PipeWire stopped, or was restarted): its nodes are gone, whatever comes after it.</summary>
    public bool IsClosed => _closed;

    /// <summary>The nodes there are now, in the order PipeWire announced them. Any thread.</summary>
    public IReadOnlyList<PipeWireNode> Nodes
    {
        get
        {
            lock (_gate) return _closed ? [] : [.. _nodes.Select(static bound => bound.Node)];
        }
    }

    /// <summary>
    /// Follows the nodes <paramref name="wanted"/> holds for, asked with what the registry says of each, on
    /// <paramref name="socket"/>, a connection nothing was sent on yet that is PipeWire's from now.
    /// </summary>
    /// <param name="socket">The connection; closed when this fails.</param>
    /// <param name="wanted">Which nodes; called on PipeWire's thread.</param>
    /// <param name="failed">Told of an exception in an event, which can't cross into PipeWire, on its thread; must not throw.</param>
    /// <param name="gone">
    /// Told of a wanted node that went, and with null of the connection's end, on PipeWire's thread, which
    /// <see cref="Dispose"/> waits for: it must not wait for what may be disposing of this.
    /// </param>
    /// <exception cref="InvalidOperationException">PipeWire's library isn't installed, or can't use the connection.</exception>
    public static PipeWireNodes Open(SafeFileHandle socket, Predicate<PipeWireNode> wanted, Action<Exception> failed, Action<PipeWireNode?>? gone = null)
    {
        var nodes = new PipeWireNodes(wanted, failed, gone);
        try
        {
            if (!PipeWire.IsAvailable) throw new InvalidOperationException($"PipeWire isn't installed: {PipeWire.Library} can't be loaded.");
            nodes.Connect(socket);
            return nodes;
        }
        catch
        {
            socket.Dispose();
            nodes.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Waits until PipeWire told all nodes there are, and what each is: false where it didn't within
    /// <paramref name="patience"/>, or the connection ended.
    /// </summary>
    public bool WaitUntilListed(TimeSpan patience) => _listed.Wait(patience) && !_closed;

    /// <summary>Waits until a wanted node came and said what it is, false where none came within <paramref name="patience"/>.</summary>
    public bool WaitForAny(TimeSpan patience) => _any.Wait(patience);

    // Everything before the loop's thread starts, so no event comes while it is set up.
    private void Connect(SafeFileHandle socket)
    {
        fixed (byte* name = "Cis PipeWire"u8) _loop = Made(PipeWire.pw_thread_loop_new(name, 0));
        _context = Made(PipeWire.NewContext(PipeWire.pw_thread_loop_get_loop(_loop)));
        var fd = (int)socket.DangerousGetHandle();
        socket.SetHandleAsInvalid();
        _core = (PipeWire.Interface*)Made((nint)PipeWire.pw_context_connect_fd(_context, fd, 0, 0));
        _self = GCHandle.Alloc(this);
        var self = (void*)GCHandle.ToIntPtr(_self);
        var core = (PipeWire.CoreMethods*)_core->Methods;
        _coreHook = AllocateHook();
        _ = core->AddListener(_core->Object, _coreHook, s_coreEvents, self);
        _registry = (PipeWire.Interface*)Made((nint)core->GetRegistry(_core->Object, PipeWire.VersionInterface, 0));
        _registryHook = AllocateHook();
        _ = ((PipeWire.RegistryMethods*)_registry->Methods)->AddListener(_registry->Object, _registryHook, s_registryEvents, self);
        Sync();
        if (PipeWire.pw_thread_loop_start(_loop) < 0) throw new InvalidOperationException("PipeWire's thread can't be started.");

        static nint Made(nint made) => made != 0 ? made : throw new InvalidOperationException("PipeWire's library can't use the connection.");
    }

    private void Sync() => _sync = ((PipeWire.CoreMethods*)_core->Methods)->Sync(_core->Object, PipeWire.IdCore, 0);

    /// <summary>Ends the connection. Any thread but PipeWire's; nothing else may be called on it any more.</summary>
    public void Dispose()
    {
        // First its thread, so that nothing here is used while it is let go of.
        if (_loop != 0) PipeWire.pw_thread_loop_stop(_loop);
        foreach (var bound in _nodes) bound.Release();
        _nodes.Clear();
        if (_registry is not null) PipeWire.pw_proxy_destroy(_registry);
        if (_core is not null) _ = PipeWire.pw_core_disconnect(_core);
        if (_context != 0) PipeWire.pw_context_destroy(_context);
        if (_loop != 0) PipeWire.pw_thread_loop_destroy(_loop);
        NativeMemory.Free(_registryHook);
        NativeMemory.Free(_coreHook);
        if (_self.IsAllocated) _self.Free();
        _loop = _context = 0;
        _core = _registry = null;
        _coreHook = _registryHook = null;
        _listed.Dispose();
        _any.Dispose();
    }

    // ---- on PipeWire's thread ----

    private void Announced(uint id, string type, uint version, PipeWire.Dictionary* properties)
    {
        if (type != NodeType) return;
        var node = new PipeWireNode(id, Read(properties, into: null));
        var known = _nodes.Find(bound => bound.Node.Id == id);
        if (known is not null)
        {
            // The same node again (see the remarks), unless the id was given to another.
            if (known.Node["object.serial"] == node["object.serial"]) return;
            Removed(id);
        }
        if (!_wanted(node)) return;
        PipeWire.Interface* proxy;
        fixed (byte* name = "PipeWire:Interface:Node"u8)
        {
            proxy = ((PipeWire.RegistryMethods*)_registry->Methods)->Bind(_registry->Object, id, name, Math.Min(version, PipeWire.VersionInterface), 0);
        }
        var bound = new Bound(this, node, proxy);
        lock (_gate) _nodes.Add(bound);
    }

    private void Removed(uint id)
    {
        var index = _nodes.FindIndex(bound => bound.Node.Id == id);
        if (index < 0) return;
        var bound = _nodes[index];
        lock (_gate) _nodes.RemoveAt(index);
        bound.Release();
        _gone?.Invoke(bound.Node);
    }

    private void Synced(uint id, int sequence)
    {
        if (id != PipeWire.IdCore || sequence != _sync) return;
        // The registry's objects came before the first, and what the nodes bound for it say before the second.
        if (++_synced == 1) Sync();
        else _listed.Set();
    }

    private void Failed(uint id, int result)
    {
        if (id != PipeWire.IdCore || result != -Libc.EPIPE) return;
        Close();
    }

    // The connection is of no use any more: whoever waits for it needn't.
    private void Close()
    {
        if (_closed) return;
        _closed = true;
        _listed.Set();
        _any.Set();
        _gone?.Invoke(null);
    }

    private static Dictionary<string, string> Read(PipeWire.Dictionary* properties, IReadOnlyDictionary<string, string>? into)
    {
        var read = into is null ? new Dictionary<string, string>() : new Dictionary<string, string>(into);
        if (properties is null) return read;
        for (var i = 0u; i < properties->Count; i++)
        {
            var item = properties->Items[i];
            if (Marshal.PtrToStringUTF8((nint)item.Key) is { } key && Marshal.PtrToStringUTF8((nint)item.Value) is { } value) read[key] = value;
        }
        return read;
    }

    /// <summary>A node listened to: its proxy, and the listener's memory.</summary>
    private sealed class Bound
    {
        private readonly PipeWireNodes _owner;
        private readonly PipeWire.Interface* _proxy;
        private readonly PipeWire.Hook* _hook;
        private GCHandle _self;

        public Bound(PipeWireNodes owner, PipeWireNode node, PipeWire.Interface* proxy)
        {
            _owner = owner;
            Node = node;
            _proxy = proxy;
            // Not bound (no memory): the node is what the registry says of it.
            if (proxy is null) return;
            _self = GCHandle.Alloc(this);
            _hook = AllocateHook();
            _ = ((PipeWire.NodeMethods*)proxy->Methods)->AddListener(proxy->Object, _hook, s_nodeEvents, (void*)GCHandle.ToIntPtr(_self));
        }

        /// <summary>What the node is; replaced, under the owner's gate, as it tells more.</summary>
        public PipeWireNode Node { get; private set; }

        public PipeWireNodes Owner => _owner;

        public void Told(PipeWire.NodeInfo* info)
        {
            if (info->Properties is null) return;
            var node = Node with { Properties = Read(info->Properties, Node.Properties) };
            lock (_owner._gate) Node = node;
            _owner._any.Set();
        }

        // On PipeWire's thread, or once it stopped.
        public void Release()
        {
            if (_proxy is null) return;
            PipeWire.pw_proxy_destroy(_proxy);
            NativeMemory.Free(_hook);
            _self.Free();
        }
    }

    private static PipeWire.Hook* AllocateHook() => (PipeWire.Hook*)NativeMemory.AllocZeroed((nuint)sizeof(PipeWire.Hook));

    private static PipeWire.CoreEvents* CreateCoreEvents()
    {
        var events = (PipeWire.CoreEvents*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(PipeWireNodes), sizeof(PipeWire.CoreEvents));
        *events = new PipeWire.CoreEvents { Done = &OnDone, Error = &OnError };
        return events;
    }

    private static PipeWire.RegistryEvents* CreateRegistryEvents()
    {
        var events = (PipeWire.RegistryEvents*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(PipeWireNodes), sizeof(PipeWire.RegistryEvents));
        *events = new PipeWire.RegistryEvents { Global = &OnGlobal, GlobalRemove = &OnGlobalRemove };
        return events;
    }

    private static PipeWire.NodeEvents* CreateNodeEvents()
    {
        var events = (PipeWire.NodeEvents*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(PipeWireNodes), sizeof(PipeWire.NodeEvents));
        *events = new PipeWire.NodeEvents { Info = &OnNodeInfo };
        return events;
    }

    private static PipeWireNodes From(void* self) => (PipeWireNodes)GCHandle.FromIntPtr((nint)self).Target!;

    // No exception may cross into PipeWire: one that comes is reported, and nothing of the connection used any more.
    private void Fail(Exception exception)
    {
        Close();
        _failed(exception);
    }

    [UnmanagedCallersOnly]
    private static void OnDone(void* self, uint id, int sequence)
    {
        var nodes = From(self);
        try
        {
            nodes.Synced(id, sequence);
        }
        catch (Exception e)
        {
            nodes.Fail(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnError(void* self, uint id, int sequence, int result, byte* message)
    {
        var nodes = From(self);
        try
        {
            nodes.Failed(id, result);
        }
        catch (Exception e)
        {
            nodes.Fail(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnGlobal(void* self, uint id, uint permissions, byte* type, uint version, PipeWire.Dictionary* properties)
    {
        var nodes = From(self);
        try
        {
            nodes.Announced(id, Marshal.PtrToStringUTF8((nint)type) ?? "", version, properties);
        }
        catch (Exception e)
        {
            nodes.Fail(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnGlobalRemove(void* self, uint id)
    {
        var nodes = From(self);
        try
        {
            nodes.Removed(id);
        }
        catch (Exception e)
        {
            nodes.Fail(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnNodeInfo(void* self, PipeWire.NodeInfo* info)
    {
        var bound = (Bound)GCHandle.FromIntPtr((nint)self).Target!;
        try
        {
            bound.Told(info);
        }
        catch (Exception e)
        {
            bound.Owner.Fail(e);
        }
    }
}
