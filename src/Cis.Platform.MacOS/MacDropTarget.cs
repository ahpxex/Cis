namespace Cis.Platform.MacOS;

/// <summary>
/// A view AppKit asks of a drag over it (<c>NSDraggingDestination</c>): a window's content, or a status item. What the
/// drag carries is worked out once as it comes, and read when it is dropped.
/// </summary>
/// <param name="platform">The platform, for the app's own types of data.</param>
/// <param name="view">The <c>NSView</c>, whose coordinates the events are in (flipped: y down).</param>
/// <param name="handler">Asked what a drop would do, and told of it and of the drag leaving.</param>
internal sealed class MacDropTarget(MacPlatform platform, nint view, Func<DragEvent, DropEffects> handler)
{
    /// <summary>Where the drag was last: one that leaves may come with no dragging info.</summary>
    private Point _at;

    /// <summary>The drag over the view (its <c>draggingSequenceNumber</c>) and what it carries, worked out as it came.</summary>
    private nint _sequence;
    private MacDragging.Kinds? _kinds;

    private MacDragging.Kinds KindsOf(nint info)
    {
        var sequence = MacDragging.Sequence(info);
        if (_kinds is not { } kinds || sequence != _sequence)
        {
            kinds = MacDragging.KindsOn(MacDragging.Pasteboard(info), platform.DataTypes, MacDragSession.Current);
            _sequence = sequence;
            _kinds = kinds;
        }
        return kinds;
    }

    /// <summary><c>draggingEntered:</c> and <c>draggingUpdated:</c>: what a drop where the drag is would do.</summary>
    public nuint Over(nint info)
    {
        var e = MacDragging.Event(DragEventKind.Over, info, view, KindsOf(info));
        _at = e.Position;
        return MacDragging.Operation(handler(e), MacDragging.SourceMask(info));
    }

    /// <summary><c>draggingExited:</c>: the drag left the view, or was given up over it.</summary>
    public void Exited(nint info) =>
        _ = handler(info != 0
            ? MacDragging.Event(DragEventKind.Leave, info, view, KindsOf(info))
            : new DragEvent(DragEventKind.Leave, _at, DropEffects.None, KeyModifiers.None));

    /// <summary><c>performDragOperation:</c>: what the drag carries, read now; whether the handler took it.</summary>
    public bool Drop(nint info)
    {
        var kinds = KindsOf(info);
        // A drag of this app's hands over what it started with, as it is; another's is read from its pasteboard.
        var content = kinds.Local is { } local
            ? local.Start.Content ?? new ClipboardContent()
            : MacClipboard.ContentOn(MacDragging.Pasteboard(info), kinds.DataTypes);
        if (content.IsEmpty && kinds.Local is null)
        {
            // Nothing to hand over after all (a URL that isn't a file's, data larger than is read): the drag is gone.
            _ = handler(new DragEvent(DragEventKind.Leave, _at, DropEffects.None, KeyModifiers.None, kinds.Formats, kinds.DataTypes));
            return false;
        }
        var e = MacDragging.Event(DragEventKind.Drop, info, view, kinds, content);
        return MacDragging.Operation(handler(e), MacDragging.SourceMask(info)) != MacDragging.OperationNone;
    }
}
