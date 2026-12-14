using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>
/// Defines a new Objective-C class at runtime whose methods are implemented by
/// <c>[UnmanagedCallersOnly]</c> C# functions. Each instance can carry a GC handle to a managed peer.
/// </summary>
internal sealed class ObjCClassBuilder
{
    /// <summary>Name of the ivar holding the managed peer's <see cref="GCHandle"/>.</summary>
    public const string PeerIvarName = "_cisPeer";

    private readonly nint _class;
    private bool _registered;

    public ObjCClassBuilder(string name, string superclassName)
    {
        Name = name;
        var super = ObjCRuntime.GetClass(superclassName);
        _class = ObjCRuntime.objc_allocateClassPair(super, name, 0);
        if (_class == 0) throw new InvalidOperationException($"Objective-C class '{name}' already exists.");
        if (ObjCRuntime.class_addIvar(_class, PeerIvarName, (nuint)nint.Size, (byte)Math.Log2(nint.Size), "^v") == 0)
            throw new InvalidOperationException($"Could not add the peer ivar to '{name}'.");
        SuperClass = super;
    }

    public string Name { get; }
    public nint SuperClass { get; }

    /// <summary>Adds (or overrides) a method. <paramref name="types"/> is its Objective-C type encoding.</summary>
    public ObjCClassBuilder AddMethod(string selector, nint implementation, string types)
    {
        if (_registered) throw new InvalidOperationException("The class is already registered.");
        if (ObjCRuntime.class_addMethod(_class, Sel.Get(selector), implementation, types) == 0)
            throw new InvalidOperationException($"Could not add method '{selector}' to '{Name}'.");
        return this;
    }

    /// <summary>
    /// Declares conformance to <paramref name="protocolName"/> where the runtime knows the protocol: a framework's
    /// protocol that nothing in a loaded image refers to isn't registered, and messaging needs no declaration.
    /// </summary>
    /// <returns>Whether the protocol was known (and added).</returns>
    public bool TryAddProtocol(string protocolName)
    {
        if (_registered) throw new InvalidOperationException("The class is already registered.");
        var protocol = ObjCRuntime.objc_getProtocol(protocolName);
        if (protocol == 0) return false;
        ObjCRuntime.class_addProtocol(_class, protocol);
        return true;
    }

    public ObjCClassBuilder AddProtocol(string protocolName)
    {
        var protocol = ObjCRuntime.objc_getProtocol(protocolName);
        if (protocol == 0) throw new InvalidOperationException($"Objective-C protocol '{protocolName}' is not available.");
        ObjCRuntime.class_addProtocol(_class, protocol);
        return this;
    }

    /// <summary>
    /// Adopts a protocol when the runtime has it, and otherwise goes without. A protocol exists at run time only in an
    /// image that names it in its code (<c>@protocol(...)</c> or a class adopting it); one that nothing loaded names
    /// can't be what a framework checks a delegate against, so adopting it would only be a label.
    /// </summary>
    public ObjCClassBuilder AddProtocolIfPresent(string protocolName)
    {
        var protocol = ObjCRuntime.objc_getProtocol(protocolName);
        if (protocol != 0) ObjCRuntime.class_addProtocol(_class, protocol);
        return this;
    }

    public ObjCClass Register()
    {
        ObjCRuntime.objc_registerClassPair(_class);
        _registered = true;
        var ivar = ObjCRuntime.class_getInstanceVariable(_class, PeerIvarName);
        return new ObjCClass(_class, SuperClass, ObjCRuntime.ivar_getOffset(ivar));
    }
}

/// <summary>A class created by <see cref="ObjCClassBuilder"/>, with access to its instances' managed peers.</summary>
internal sealed unsafe class ObjCClass(nint handle, nint superClass, nint peerOffset)
{
    public nint Handle { get; } = handle;
    public nint SuperClass { get; } = superClass;

    /// <summary>Allocates and <c>init</c>s an instance (+1 retained) linked to <paramref name="peer"/>.</summary>
    public nint CreateInstance(object peer, string initSelector = "init")
    {
        var obj = Msg.Send(Msg.Send(Handle, Sel.Get("alloc")), Sel.Get(initSelector));
        SetPeer(obj, peer);
        return obj;
    }

    /// <summary>Links <paramref name="obj"/> to <paramref name="peer"/> through a normal (strong) GC handle.</summary>
    public void SetPeer(nint obj, object peer)
    {
        var slot = (nint*)(obj + peerOffset);
        if (*slot != 0) GCHandle.FromIntPtr(*slot).Free();
        *slot = GCHandle.ToIntPtr(GCHandle.Alloc(peer));
    }

    /// <summary>Breaks the link (frees the GC handle). Callbacks arriving afterwards see no peer.</summary>
    public void ClearPeer(nint obj)
    {
        var slot = (nint*)(obj + peerOffset);
        if (*slot != 0)
        {
            GCHandle.FromIntPtr(*slot).Free();
            *slot = 0;
        }
    }

    public T? GetPeer<T>(nint obj) where T : class
    {
        var h = *(nint*)(obj + peerOffset);
        return h == 0 ? null : GCHandle.FromIntPtr(h).Target as T;
    }
}
