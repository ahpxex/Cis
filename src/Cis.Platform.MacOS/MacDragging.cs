using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// Drags onto a view, as AppKit hands them over (an <c>NSDraggingInfo</c>): the platform's drag events, and the
/// operation each answer is to AppKit.
/// </summary>
/// <remarks>
/// <para>
/// The view is registered (<see cref="DraggedTypes"/>) for the standard kinds the clipboard reads (text, HTML, RTF,
/// links, images, files on disk), the app's own kinds it registered, and the type that marks a drag this app started
/// (<see cref="LocalType"/>). Files an app promises to write once dropped (as Mail and Photos drag theirs) aren't
/// among them.
/// </para>
/// <para>
/// A drag's kinds are worked out once, as it comes over the view (<c>draggingSequenceNumber</c> tells a new drag),
/// not as each move does; what it carries is read only at the drop, from its pasteboard, as the clipboard reads one.
/// </para>
/// </remarks>
internal static class MacDragging
{
    // NSDragOperation.
    public const nuint OperationNone = 0;
    public const nuint OperationCopy = 1;
    public const nuint OperationLink = 2;
    public const nuint OperationGeneric = 4;
    public const nuint OperationMove = 16;

    /// <summary>
    /// The type marking a drag this app started: its data is the process and the drag's number, so a drag another
    /// process of a Cis app started isn't taken for one of this app's.
    /// </summary>
    public const string LocalType = "dev.cis.platform.local-drag";

    /// <summary>The types a view takes dragged onto it, an autoreleased <c>NSArray</c>: see the remarks.</summary>
    public static nint DraggedTypes(IEnumerable<string> registered)
    {
        var types = MacClipboard.Types("public.utf8-plain-text", MacClipboard.HtmlType, MacClipboard.RtfType, MacClipboard.UrlType,
            MacClipboard.FileUrlType, LocalType);
        Msg.SendVoid(types, Sel.Get("addObjectsFromArray:"), MacClipboard.BitmapTypes());
        foreach (var type in registered) Msg.SendVoid(types, Sel.Get("addObject:"), NSString.Create(type));
        return types;
    }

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
    /// What a drop may do of <paramref name="allowed"/> with <paramref name="modifiers"/> held, as AppKit narrows a
    /// source's mask: Control asks for a link, Option for a copy, Command for a move (AppKit's generic drop).
    /// </summary>
    public static DropEffects NarrowedByKeys(DropEffects allowed, KeyModifiers modifiers)
    {
        var asked = (modifiers & KeyModifiers.Control) != 0 ? DropEffects.Link
            : (modifiers & KeyModifiers.Alt) != 0 ? DropEffects.Copy
            : (modifiers & KeyModifiers.Meta) != 0 ? DropEffects.Move
            : allowed;
        return allowed & asked;
    }

    /// <summary>The operation mask a source offers for what it <paramref name="allows"/>.</summary>
    public static nuint Mask(DropEffects allows)
    {
        var mask = OperationNone;
        if (allows.HasFlag(DropEffects.Copy)) mask |= OperationCopy;
        if (allows.HasFlag(DropEffects.Link)) mask |= OperationLink;
        // The Finder moves a file on a generic operation, other apps on a move: both, as AppKit's own sources offer.
        if (allows.HasFlag(DropEffects.Move)) mask |= OperationGeneric | OperationMove;
        return mask;
    }

    /// <summary>What an operation the destination did is: none for one the source didn't offer (a delete, say).</summary>
    public static DropEffects Effect(nuint operation) =>
        (operation & OperationCopy) != 0 ? DropEffects.Copy
        : (operation & OperationLink) != 0 ? DropEffects.Link
        : (operation & (OperationGeneric | OperationMove)) != 0 ? DropEffects.Move
        : DropEffects.None;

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

    /// <summary>The number AppKit gives each drag, the same as long as it lasts.</summary>
    public static nint Sequence(nint info) => Msg.Send(info, Sel.Get("draggingSequenceNumber"));

    /// <summary>The drag's pasteboard.</summary>
    public static nint Pasteboard(nint info) => Msg.Send(info, Sel.Get("draggingPasteboard"));

    /// <summary>
    /// The drag <paramref name="info"/> describes as an event of <paramref name="kind"/> over <paramref name="view"/>
    /// (a flipped view: y down from its top-left), with the modifier keys held now.
    /// </summary>
    public static DragEvent Event(DragEventKind kind, nint info, nint view, in Kinds kinds, ClipboardContent? content = null)
    {
        var inWindow = Msg.SendPoint(info, Sel.Get("draggingLocation"));
        var inView = Msg.SendPoint(view, Sel.Get("convertPoint:fromView:"), inWindow, 0);
        var modifiers = EventTranslation.Modifiers(Msg.Send(ObjCRuntime.GetClass("NSEvent"), Sel.Get("modifierFlags")));
        var allowed = kinds.Local is { } local ? local.Start.AllowedWithin & Allowed(SourceMask(info)) : Allowed(SourceMask(info));
        return new DragEvent(kind, new Point((float)inView.X, (float)inView.Y), allowed, modifiers, kinds.Formats, kinds.DataTypes, content,
            kinds.Local?.Start.LocalData);
    }

    /// <summary>
    /// What a drag carries, worked out once as it comes over a view: its standard kinds, the app's own it may see, and
    /// the drag this app started that it is, if it is one.
    /// </summary>
    public readonly record struct Kinds(ClipboardFormats Formats, string[] DataTypes, MacDragSession? Local);

    /// <summary>
    /// The kinds the drag on <paramref name="pasteboard"/> carries: the app's own that are <paramref name="registered"/>,
    /// or all of them for a drag this app started (<paramref name="local"/>, the drag under way, when the pasteboard
    /// marks it as that one).
    /// </summary>
    public static Kinds KindsOn(nint pasteboard, IReadOnlySet<string> registered, MacDragSession? local)
    {
        var ours = local is not null && MacClipboard.DataOn(pasteboard, LocalType) is { } mark && mark.AsSpan().SequenceEqual(local.Mark);
        var mine = ours ? local : null;
        var types = MacClipboard.DataTypesOn(pasteboard, type => type != LocalType && (mine is not null || registered.Contains(type)));
        return new Kinds(MacClipboard.FormatsOn(pasteboard), types, mine);
    }
}
