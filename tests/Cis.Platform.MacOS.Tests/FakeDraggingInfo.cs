using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Testing;

/// <summary>
/// An <c>NSDraggingInfo</c> standing in for AppKit's during a drag: where it is in the window, its pasteboard and the
/// source's operation mask, as the test sets them. A real drag can't be synthesized through <c>sendEvent:</c>; the view's
/// dragging methods are called with this instead. Shared by the unit tests and the window tests.
/// </summary>
internal sealed unsafe class FakeDraggingInfo
{
    private static readonly Lazy<ObjCClass> s_class = new(() => new ObjCClassBuilder("CisTestDraggingInfo", "NSObject")
        .AddMethod("draggingLocation", (nint)(delegate* unmanaged<nint, nint, CGPoint>)&DraggingLocation, TypeEncodings.CGPoint + "@:")
        .AddMethod("draggingPasteboard", (nint)(delegate* unmanaged<nint, nint, nint>)&DraggingPasteboard, "@@:")
        .AddMethod("draggingSourceOperationMask", (nint)(delegate* unmanaged<nint, nint, nuint>)&DraggingSourceOperationMask, "Q@:")
        .AddMethod("draggingSequenceNumber", (nint)(delegate* unmanaged<nint, nint, nint>)&DraggingSequenceNumber, "q@:")
        .Register());

    /// <summary>Where the drag is, in the window's coordinates (y up from the bottom of its content, as AppKit's are).</summary>
    public CGPoint Location { get; set; }

    /// <summary>The drag's pasteboard (not retained: the test keeps it).</summary>
    public nint Pasteboard { get; set; }

    /// <summary>The source's <c>NSDragOperation</c> mask.</summary>
    public nuint Mask { get; set; } = MacDragging.OperationCopy | MacDragging.OperationLink | MacDragging.OperationGeneric | MacDragging.OperationMove;

    /// <summary>The drag's number, which AppKit keeps as long as the drag lasts: a new one is a new drag.</summary>
    public nint Sequence { get; set; } = 1;

    /// <summary>A new object (+1 reference) answering for this one; release it and <see cref="Forget"/> it when done.</summary>
    public nint Create() => s_class.Value.CreateInstance(this);

    public static void Forget(nint info)
    {
        s_class.Value.ClearPeer(info);
        ObjCRuntime.objc_release(info);
    }

    private static FakeDraggingInfo? Peer(nint self) => s_class.Value.GetPeer<FakeDraggingInfo>(self);

    [UnmanagedCallersOnly]
    private static CGPoint DraggingLocation(nint self, nint cmd) => Peer(self)?.Location ?? default;

    [UnmanagedCallersOnly]
    private static nint DraggingPasteboard(nint self, nint cmd) => Peer(self)?.Pasteboard ?? 0;

    [UnmanagedCallersOnly]
    private static nuint DraggingSourceOperationMask(nint self, nint cmd) => Peer(self)?.Mask ?? 0;

    [UnmanagedCallersOnly]
    private static nint DraggingSequenceNumber(nint self, nint cmd) => Peer(self)?.Sequence ?? 0;
}
