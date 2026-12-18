using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>Drags the app starts from the window (<see cref="StartDrag"/>), to other apps and to its own windows.</summary>
/// <remarks>
/// <c>DoDragDrop</c> runs the drag in a loop of its own until it is dropped, so it can't run inside the handler's
/// pointer event: <see cref="StartDrag"/> makes the session, and once the event has been handled the press is let go
/// (the handler hears <see cref="PointerEventKind.Cancel"/>), the window gives up the mouse, and the drag runs. Its
/// loop runs the thread's messages, so the app's windows go on drawing and its posted work runs; a drop on one of them
/// comes to it as any drag does, its local object and all its kinds seen.
/// <para>
/// A drag started from automation's mouse (<see cref="IViewInput.SendMouse"/>) isn't OLE's, which follows the user's
/// own mouse and button and would drop at once wherever the user's pointer is: it is an <see cref="InAppDrag"/>,
/// which follows automation's mouse over the app's windows, as a drag runs on the Headless platform.
/// </para>
/// </remarks>
internal sealed partial class WinView
{
    // Where the primary button's press or move being handled is, while a drag may start from it.
    private Point? _dragFrom;
    // The drag started from the event being handled, which runs once it has been.
    private WinDragSession? _startedDrag;
    // Whether automation's press or move of the primary button is being handled, which a drag within the app may
    // start from, and the drag it started.
    private bool _inAppDragFrom;
    private InAppDrag? _startedInAppDrag;

    /// <inheritdoc/>
    public bool SupportsDragOut => true;

    /// <inheritdoc/>
    public IDragSession StartDrag(DragStart drag)
    {
        ArgumentNullException.ThrowIfNull(drag);
        drag.Validate();
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_dragFrom is null && !_inAppDragFrom) throw new InvalidOperationException("A drag starts while the primary button, pressed on the view, is held: from its press or a move.");
        if (WinDragSession.Current is not null || _startedDrag is not null || _startedInAppDrag is not null || _platform.InAppDrag is not null)
            throw new InvalidOperationException("A drag is under way already.");
        if (_dragFrom is { } from)
        {
            _startedDrag = new WinDragSession(_platform.Dispatcher, drag, Scale, from);
            return _startedDrag;
        }
        _startedInAppDrag = new InAppDrag(_platform.Dispatcher, drag, NarrowedByKeys);
        return _startedInAppDrag;
    }

    /// <summary>What a drop may do of <paramref name="allowed"/> with <paramref name="modifiers"/> held, as Windows' convention has it (<see cref="Allowed"/>).</summary>
    private static DropEffects NarrowedByKeys(DropEffects allowed, KeyModifiers modifiers)
    {
        var keyState = ((modifiers & KeyModifiers.Control) != 0 ? MK_CONTROL : 0) | ((modifiers & KeyModifiers.Shift) != 0 ? MK_SHIFT : 0)
            | ((modifiers & KeyModifiers.Alt) != 0 ? Cis.Interop.Windows.Ole32.MK_ALT : 0);
        return Allowed(WinDragSession.Mask(allowed), keyState);
    }

    /// <summary>Has automation's press or move of the primary button, about to go to the handler, be one a drag within the app may start from, until <see cref="EndInAppDragFrom"/>.</summary>
    private void BeginInAppDragFrom() => _inAppDragFrom = true;

    /// <summary>
    /// Automation's press or move has been handled (<paramref name="handled"/>; false when the handler threw): a drag
    /// it started now follows automation's mouse, the press let go as for the system's drags; or it is given up.
    /// </summary>
    private void EndInAppDragFrom(TimeSpan time, bool handled)
    {
        _inAppDragFrom = false;
        if (_startedInAppDrag is not { } drag) return;
        _startedInAppDrag = null;
        if (!handled || _closed || _platform.Failed)
        {
            drag.Cancel();
            return;
        }
        _pointer.Cancel(time);
        _platform.InAppDrag = drag;
    }

    /// <summary>
    /// Automation's mouse, while a drag within the app follows it: a move takes it over the window, a release of the
    /// primary button drops it here; a press does nothing (the drag has the mouse).
    /// </summary>
    private void FollowInAppDrag(InAppDrag drag, PointerEventKind kind, Point position, PointerButtons button, KeyModifiers modifiers)
    {
        _lastPointer = position;
        if (kind == PointerEventKind.Move) drag.MoveTo(_handler, position, modifiers);
        else if (kind == PointerEventKind.Up && button == PointerButtons.Primary) drag.Release(_handler, position, modifiers);
        if (drag.IsEnded) _platform.InAppDrag = null;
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
