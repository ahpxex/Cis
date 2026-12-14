using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Testing;

/// <summary>
/// An <c>NSDraggingSession</c> standing in for AppKit's: a real one moves with the user's mouse and drops where the
/// pointer is, which a test must not do on the user's screen, so the drag the app started is given this one
/// (<see cref="MacDragSession.Began"/>) and the view's source methods are called with it. It counts what was asked of it.
/// </summary>
internal sealed unsafe class FakeDraggingSession
{
    private static readonly Lazy<ObjCClass> s_class = new(() => new ObjCClassBuilder("CisTestDraggingSession", "NSObject")
        .AddMethod("setAnimatesToStartingPositionsOnCancelOrFail:", (nint)(delegate* unmanaged<nint, nint, byte, void>)&SetAnimates, "v@:B")
        .AddMethod("enumerateDraggingItemsWithOptions:forView:classes:searchOptions:usingBlock:",
            (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint, void>)&Enumerate, "v@:q@@@@?")
        .Register());

    /// <summary>Whether a drag no one takes slides back.</summary>
    public bool Animates { get; private set; }

    /// <summary>How many times the drag's items were gone through, as setting its image does.</summary>
    public int Enumerated { get; private set; }

    /// <summary>A new object (+1 reference) answering for this one; <see cref="Forget"/> it when done.</summary>
    public nint Create() => s_class.Value.CreateInstance(this);

    public static void Forget(nint session)
    {
        s_class.Value.ClearPeer(session);
        ObjCRuntime.objc_release(session);
    }

    private static FakeDraggingSession? Peer(nint self) => s_class.Value.GetPeer<FakeDraggingSession>(self);

    [UnmanagedCallersOnly]
    private static void SetAnimates(nint self, nint cmd, byte animates)
    {
        if (Peer(self) is { } peer) peer.Animates = animates != 0;
    }

    [UnmanagedCallersOnly]
    private static void Enumerate(nint self, nint cmd, nint options, nint view, nint classes, nint search, nint block)
    {
        if (Peer(self) is { } peer) peer.Enumerated++;
    }
}
