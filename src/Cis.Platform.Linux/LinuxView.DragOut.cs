using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>Drags the app starts from the window (<see cref="StartDrag"/>), to other clients and to its own windows.</summary>
/// <remarks>
/// <para>
/// The compositor runs a drag from the press of the primary button it began with (its implicit grab, whose serial
/// <c>wl_data_device.start_drag</c> carries), so a drag starts only from that press or a move while the button is held:
/// <see cref="StartDrag"/> makes the session, and once the event has been handled the press is let go (the handler
/// hears <see cref="PointerEventKind.Cancel"/>) and the drag starts (<see cref="WaylandDragSession.Run"/>). The
/// compositor then has the pointer: the window hears it leave, and the button's release ends the drag, not the press.
/// A drop on one of the app's windows comes to it as any drag does, its local object and all its kinds seen
/// (<see cref="WaylandDropTarget"/>). Dragging out needs the drag-and-drop actions of <c>wl_data_device_manager</c>
/// version 3, which every current compositor has.
/// </para>
/// <para>
/// A drag started from automation's mouse (<see cref="IViewInput.SendMouse"/>) isn't the compositor's, which follows
/// the user's own pointer and button: it is an <see cref="InAppDrag"/>, which follows automation's mouse over the app's
/// windows, as a drag runs on the Headless platform.
/// </para>
/// </remarks>
internal sealed partial class LinuxView
{
    // The seat's press of the primary button, or a move while it is held, being handled, which a drag may start from:
    // the seat, its press's serial and where the pointer is.
    private (WaylandSeat Seat, uint Serial, Point At)? _dragFrom;
    // The drag started from the event being handled, which starts once it has been.
    private WaylandDragSession? _startedDrag;
    // Whether automation's press or move of the primary button is being handled, which a drag within the app may
    // start from, and the drag it started.
    private bool _inAppDragFrom;
    private InAppDrag? _startedInAppDrag;

    /// <inheritdoc/>
    public bool SupportsDragOut => _wayland.DataDeviceManager != 0 && _wayland.DataDeviceManagerVersion >= WlDataSource.SetActionsSince;

    /// <inheritdoc/>
    public IDragSession StartDrag(DragStart drag)
    {
        ArgumentNullException.ThrowIfNull(drag);
        drag.Validate();
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!SupportsDragOut) throw new InvalidOperationException("The compositor has no drag-and-drop actions (wl_data_device_manager version 3): nothing can be dragged out (SupportsDragOut).");
        if (_dragFrom is null && !_inAppDragFrom) throw new InvalidOperationException("A drag starts while the primary button, pressed on the view, is held: from its press or a move.");
        if (_platform.DragOut is not null || _startedDrag is not null || _startedInAppDrag is not null || _platform.InAppDrag is not null)
            throw new InvalidOperationException("A drag is under way already.");
        if (_dragFrom is { } from)
        {
            _startedDrag = new WaylandDragSession(_platform, drag, _metrics.Scale, from.At);
            return _startedDrag;
        }
        _startedInAppDrag = new InAppDrag(_platform.Dispatcher, drag, DragActions.Narrow);
        return _startedInAppDrag;
    }

    /// <summary>
    /// The <paramref name="button"/> of the seat's pointer or tablet tool (<paramref name="type"/>) went down at
    /// <paramref name="position"/>, the press <paramref name="serial"/>: a primary one may start a drag.
    /// </summary>
    internal void PressedFromSeat(WaylandSeat seat, uint serial, PointerButtons button, Point position, PointerType type, KeyModifiers modifiers,
        float pressure, TimeSpan time, int clickCount)
    {
        var dragFrom = button == PointerButtons.Primary;
        if (dragFrom) _dragFrom = (seat, serial, position);
        var handled = false;
        try
        {
            _pointer.Pressed(button, position, type, modifiers, pressure, time, clickCount);
            handled = true;
        }
        finally
        {
            if (dragFrom) EndDragFrom(time, handled);
        }
    }

    /// <summary>
    /// The seat's pointer or tablet tool (<paramref name="type"/>) moved to <paramref name="position"/>: with the primary
    /// button held (pressed as <paramref name="pressSerial"/>), a drag may start.
    /// </summary>
    internal void MovedFromSeat(WaylandSeat seat, uint pressSerial, Point position, PointerType type, KeyModifiers modifiers, float pressure, TimeSpan time)
    {
        var dragFrom = (_pointer.Buttons & PointerButtons.Primary) != 0;
        if (dragFrom) _dragFrom = (seat, pressSerial, position);
        var handled = false;
        try
        {
            _pointer.Moved(position, type, modifiers, pressure, time);
            handled = true;
        }
        finally
        {
            if (dragFrom) EndDragFrom(time, handled);
        }
    }

    /// <summary>
    /// The press or move has been handled (<paramref name="handled"/>; false when the handler threw): starts a drag it
    /// started, the press let go; or gives it up.
    /// </summary>
    private void EndDragFrom(TimeSpan time, bool handled)
    {
        var from = _dragFrom;
        _dragFrom = null;
        if (_startedDrag is not { } drag || from is not { } start) return;
        _startedDrag = null;
        if (!handled || _closed || _platform.Failed)
        {
            drag.Abandon();
            return;
        }
        _pointer.Cancel(time);
        drag.Run(start.Seat, start.Serial, this);
    }

    /// <summary>Has automation's press or move of the primary button, about to go to the handler, be one a drag within the app may start from, until <see cref="EndInAppDragFrom"/>.</summary>
    private void BeginInAppDragFrom() => _inAppDragFrom = true;

    /// <summary>
    /// Automation's press or move has been handled (<paramref name="handled"/>; false when the handler threw): a drag
    /// it started now follows automation's mouse, the press let go as for the compositor's drags; or it is given up.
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
        if (kind == PointerEventKind.Move) drag.MoveTo(_handler, position, modifiers);
        else if (kind == PointerEventKind.Up && button == PointerButtons.Primary) drag.Release(_handler, position, modifiers);
        if (drag.IsEnded) _platform.InAppDrag = null;
    }
}
