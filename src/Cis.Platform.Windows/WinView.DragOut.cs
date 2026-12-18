using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>Drags the app starts from the window (<see cref="StartDrag"/>), to other apps and to its own windows.</summary>
/// <remarks>
/// <c>DoDragDrop</c> runs the drag in a loop of its own until it is dropped, so it can't run inside the handler's
/// pointer event: <see cref="StartDrag"/> makes the session, and once the event has been handled the press is let go
/// (the handler hears <see cref="PointerEventKind.Cancel"/>), the window gives up the mouse, and the drag runs. Its
/// loop runs the thread's messages, so the app's windows go on drawing and its posted work runs; a drop on one of them
/// comes to it as any drag does, its local object and all its kinds seen.
/// </remarks>
internal sealed partial class WinView
{
    // Where the primary button's press or move being handled is, while a drag may start from it.
    private Point? _dragFrom;
    // The drag started from the event being handled, which runs once it has been.
    private WinDragSession? _startedDrag;

    /// <inheritdoc/>
    public bool SupportsDragOut => true;

    /// <inheritdoc/>
    public IDragSession StartDrag(DragStart drag)
    {
        ArgumentNullException.ThrowIfNull(drag);
        drag.Validate();
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_dragFrom is not { } from) throw new InvalidOperationException("A drag starts while the primary button, pressed on the view, is held: from its press or a move.");
        if (WinDragSession.Current is not null || _startedDrag is not null) throw new InvalidOperationException("A drag is under way already.");
        _startedDrag = new WinDragSession(_platform.Dispatcher, drag, Scale, from);
        return _startedDrag;
    }

    /// <summary>
    /// Has the primary button's press or move at <paramref name="position"/>, about to go to the handler, be one a drag
    /// may start from, until <see cref="EndDragFrom"/>.
    /// </summary>
    private void BeginDragFrom(Point position) => _dragFrom = position;

    /// <summary>
    /// The press or move has been handled (<paramref name="handled"/>; false when the handler threw): runs a drag it
    /// started, or gives it up.
    /// </summary>
    private void EndDragFrom(TimeSpan time, bool handled)
    {
        _dragFrom = null;
        if (_startedDrag is not { } drag) return;
        _startedDrag = null;
        if (!handled || _closed || _platform.Failed)
        {
            drag.Abandon();
            return;
        }
        _pointer.Cancel(time);
        // The drag's loop takes the mouse; the press let go, losing it here cancels nothing more.
        if (GetCapture() == Handle) _ = ReleaseCapture();
        drag.Run(_platform);
    }
}
