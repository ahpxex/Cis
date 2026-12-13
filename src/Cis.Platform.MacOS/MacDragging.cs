using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// Files dragged onto a view, as AppKit hands them over (an <c>NSDraggingInfo</c>): the platform's drag events, and
/// the operation each answer is to AppKit.
/// </summary>
/// <remarks>
/// The view is registered for file URLs alone (<see cref="DraggedTypes"/>), so AppKit brings it only drags that carry
/// files on disk: not files an app promises to write once dropped, nor dragged text or images.
/// </remarks>
internal static class MacDragging
{
    // NSDragOperation.
    public const nuint OperationNone = 0;
    public const nuint OperationCopy = 1;
    public const nuint OperationLink = 2;
    public const nuint OperationGeneric = 4;
    public const nuint OperationMove = 16;

    /// <summary>The types a view takes dragged onto it, an autoreleased <c>NSArray</c>: file URLs.</summary>
    public static nint DraggedTypes() =>
        Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObject:"), NSString.Create(MacClipboard.FileUrlType));

    /// <summary>What a source's operation mask (as the user's modifier keys narrowed it) lets a drop do.</summary>
    public static DropEffects Allowed(nuint mask)
    {
        var allowed = DropEffects.None;
        if ((mask & OperationCopy) != 0) allowed |= DropEffects.Copy;
        if ((mask & OperationLink) != 0) allowed |= DropEffects.Link;
        // A generic drop is the destination's own choice; for files the Finder makes it a move.
        if ((mask & (OperationGeneric | OperationMove)) != 0) allowed |= DropEffects.Move;
        return allowed;
    }

    /// <summary>
    /// The operation an answer is to AppKit, one the source's <paramref name="mask"/> has: none for an answer it doesn't
    /// allow (or that names more than one).
    /// </summary>
    public static nuint Operation(DropEffects effect, nuint mask)
    {
        var operation = effect switch
        {
            DropEffects.Copy => OperationCopy,
            DropEffects.Link => OperationLink,
            DropEffects.Move => (mask & OperationMove) != 0 ? OperationMove : OperationGeneric,
            _ => OperationNone,
        };
        return (operation & mask) != 0 ? operation : OperationNone;
    }

    /// <summary>The source's operation mask.</summary>
    public static nuint SourceMask(nint info) => (nuint)Msg.Send(info, Sel.Get("draggingSourceOperationMask"));

    /// <summary>
    /// The drag <paramref name="info"/> describes as an event of <paramref name="kind"/> over <paramref name="view"/>
    /// (a flipped view: y down from its top-left), with the modifier keys held now.
    /// </summary>
    public static DragEvent Event(DragEventKind kind, nint info, nint view, IReadOnlyList<PickedFile>? files = null)
    {
        var inWindow = Msg.SendPoint(info, Sel.Get("draggingLocation"));
        var inView = Msg.SendPoint(view, Sel.Get("convertPoint:fromView:"), inWindow, 0);
        var modifiers = EventTranslation.Modifiers(Msg.Send(ObjCRuntime.GetClass("NSEvent"), Sel.Get("modifierFlags")));
        return new DragEvent(kind, new Point((float)inView.X, (float)inView.Y), Allowed(SourceMask(info)), modifiers, files);
    }

    /// <summary>The files a drop carries: those on its pasteboard, read as the clipboard reads them.</summary>
    public static IReadOnlyList<PickedFile> Files(nint info) => MacClipboard.FilesOn(Msg.Send(info, Sel.Get("draggingPasteboard")));
}
