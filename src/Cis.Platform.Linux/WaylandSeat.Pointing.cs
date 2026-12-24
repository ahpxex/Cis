using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// What points at the app's windows and presses on them, each followed by the window's <see cref="PointerTracker"/>:
/// the seat's pointer and its tablets' tools.
/// </summary>
/// <remarks>
/// <para>
/// A window's tracker follows one pointer at a time, as on macOS and Windows: a tablet's tool in proximity over the
/// window is its pointer. As the tool comes, the mouse there leaves (so the pen enters as a pointer of its own, and
/// what the mouse hovered is left); while the tool stays, the seat's pointer isn't delivered to the window (wlroots
/// moves its cursor with the tool and sends the pointer's motion as it does, an echo of the tool's); once the tool
/// goes, the mouse enters again where it is.
/// </para>
/// <para>
/// A press may be the window's frame's (its title bar, its edges: <see cref="LinuxView.TakePress"/>), which then has
/// its release too; one of the primary button may start a drag, as may a move while it is held. A press stops a
/// scroll's momentum where it is, as a finger on a moving list does. Each device shows its own pointer shape: by name
/// where the compositor has <c>cursor-shape-v1</c>, else as an image of the user's theme at the window's scale, on a
/// surface of its own (the protocol lets a surface be one tool's cursor only).
/// </para>
/// </remarks>
internal sealed partial class WaylandSeat
{
    /// <summary>A device that points: where it is, on which window, its presses and its shape.</summary>
    private sealed class Pointing(PointerType type, bool isTool)
    {
        /// <summary>What the window's tracker is told the device is (a tablet's mouse-shaped tool is a mouse).</summary>
        public PointerType Type = type;

        /// <summary>Whether it is a tablet's tool, whose cursor is set on the tool; else the seat's pointer.</summary>
        public readonly bool IsTool = isTool;

        /// <summary>The <c>wl_pointer</c> or the <c>zwp_tablet_tool_v2</c>, which cursors are set on; 0 while there is none.</summary>
        public nint Proxy;

        public LinuxView? View;
        public Point Position;

        /// <summary>The serial of the device's coming onto the window, which a cursor is set with.</summary>
        public uint EnterSerial;

        /// <summary>The buttons whose presses the window's frame took: their releases are its too.</summary>
        public PointerButtons FramePresses;

        /// <summary>The serial of the primary button's latest press, which a drag from a move while it is held starts with.</summary>
        public uint PrimarySerial;

        /// <summary>The device's <c>wp_cursor_shape_device_v1</c>; 0 where the compositor has no cursor-shape-v1.</summary>
        public nint ShapeDevice;

        /// <summary>The shape last shown since the device came onto a window, and (from the theme) the scale it was shown at.</summary>
        public WpCursorShapeDeviceV1.Shape? ShownShape;

        public int ShownScale;

        /// <summary>The cursor without a shape last shown since then, an app's image or none at all; null while a shape shows.</summary>
        public PointerCursor? ShownCursor;

        /// <summary>The surface images show on: an app's, and the theme's where the compositor has no cursor-shape-v1.</summary>
        public nint CursorSurface;

        /// <summary>The buffer of the app's image last put on <see cref="CursorSurface"/>, the device's to destroy; 0 for none.</summary>
        public nint ImageBuffer;

        /// <summary>Shows the pointer again when next asked, whatever shows now: it came onto a window, or the theme changed.</summary>
        public void ForgetShown()
        {
            ShownShape = null;
            ShownCursor = null;
        }

        /// <summary>Destroys what images showed on, as the device goes.</summary>
        public void ReleaseImages()
        {
            if (CursorSurface != 0) WlSurface.Destroy(CursorSurface);
            CursorSurface = 0;
            if (ImageBuffer != 0) WlBuffer.Destroy(ImageBuffer);
            ImageBuffer = 0;
        }
    }

    /// <summary>Whether <paramref name="view"/>'s tracker follows <paramref name="device"/>: a tool always, the seat's pointer while no tool is over the window.</summary>
    private bool Follows(Pointing device, LinuxView view)
    {
        if (device.IsTool) return true;
        foreach (var tool in _tools)
        {
            if (tool.Pointing.View == view) return false;
        }
        return true;
    }

    private void PointingEntered(Pointing device, LinuxView? view, uint serial, Point position, KeyModifiers modifiers, TimeSpan time)
    {
        device.EnterSerial = serial;
        device.View = view;
        device.Position = position;
        device.FramePresses = PointerButtons.None;
        device.ForgetShown();
        if (view is null) return;
        // Each device shows its own shape, whichever the window follows.
        ApplyCursor(device, view);
        if (!Usable(view) || !Follows(device, view)) return;
        // A tool coming over the window takes over from the mouse there: the mouse leaves first.
        if (device.IsTool && _mouse.View == view && !OtherToolOn(device, view))
        {
            view.Pointer.Exited(_mouse.Position, modifiers, time);
            if (view.IsClosed) return;
        }
        view.Pointer.Entered(position, modifiers, time, device.Type);
    }

    /// <summary>Whether a tool other than <paramref name="device"/> is over <paramref name="view"/>.</summary>
    private bool OtherToolOn(Pointing device, LinuxView view)
    {
        foreach (var tool in _tools)
        {
            if (tool.Pointing != device && tool.Pointing.View == view) return true;
        }
        return false;
    }

    private void PointingLeft(Pointing device, KeyModifiers modifiers, TimeSpan time)
    {
        var view = device.View;
        device.View = null;
        if (view is null || !Usable(view) || !Follows(device, view)) return;
        view.Pointer.Exited(device.Position, modifiers, time);
        // The last tool going gives the window back to the mouse, where it is now.
        if (device.IsTool && _mouse.View == view && Follows(_mouse, view) && !view.IsClosed)
        {
            view.Pointer.Entered(_mouse.Position, modifiers, time, _mouse.Type);
        }
    }

    private void PointingMoved(Pointing device, Point position, KeyModifiers modifiers, float pressure, TimeSpan time)
    {
        device.Position = position;
        if (device.View is not { } view || !Usable(view) || !Follows(device, view)) return;
        view.OnFramePointerMoved(position);
        if (view.IsClosed) return;
        ApplyCursor(device, view);
        if (TakesInput(view)) view.MovedFromSeat(this, device.PrimarySerial, position, device.Type, modifiers, pressure, time);
    }

    private void PointingPressed(Pointing device, uint serial, PointerButtons button, KeyModifiers modifiers, float pressure, TimeSpan time)
    {
        if (device.View is not { } view || !TakesInput(view)) return;
        view.StopMomentum();
        if (view.IsClosed) return;
        var count = _presses.Press(button, device.Position, time, s_doubleClickTime, DoubleClickDistance);
        // The window's own frame (its title bar, its edges) may take the press, and then its release.
        if (view.TakePress(this, serial, button, device.Position, count))
        {
            device.FramePresses |= button;
            return;
        }
        if (view.IsClosed) return;
        // A drag starts from the primary button's press (the compositor's implicit grab) or a move while it is held.
        if (button == PointerButtons.Primary) device.PrimarySerial = serial;
        view.PressedFromSeat(this, serial, button, device.Position, device.Type, modifiers, pressure, time, count);
    }

    private void PointingReleased(Pointing device, PointerButtons button, KeyModifiers modifiers, TimeSpan time)
    {
        if (device.View is not { } view || !TakesInput(view)) return;
        if ((device.FramePresses & button) != 0)
        {
            device.FramePresses &= ~button;
            view.EndFramePress();
            return;
        }
        view.Pointer.Released(button, device.Position, device.Type, modifiers, time, _presses.Count);
    }

    /// <summary>The device's buttons were taken away (a tool left for another window with them held): they are cancelled.</summary>
    private void PointingCancelled(Pointing device, TimeSpan time)
    {
        if (device.View is not { } view || !Usable(view)) return;
        if (device.FramePresses != PointerButtons.None)
        {
            device.FramePresses = PointerButtons.None;
            view.EndFramePress();
        }
        view.Pointer.Cancel(time);
    }

    /// <summary>
    /// Shows the pointer of where <paramref name="device"/> is on <paramref name="view"/>: a resize shape over the edges
    /// of a window that draws its own frame, else what the window asked for. Sent only when it changes.
    /// </summary>
    private void ApplyCursor(Pointing device, LinuxView view)
    {
        if (device.Proxy == 0) return;
        var locked = device == _mouse && IsLockedFor(view);
        var frame = locked ? null : LinuxView.ResizeShape(view.ResizeEdgeAt(device.Position));
        var cursor = locked ? PointerCursor.Hidden : frame is null ? view.Cursor : null;
        if (cursor is { Shape: CursorShape.Hidden })
        {
            if (device.ShownCursor == cursor) return;
            device.ShownShape = null;
            device.ShownCursor = cursor;
            ShowSurface(device, 0, 0, 0);
            return;
        }
        var scale = Math.Max(1, (int)MathF.Ceiling(view.Metrics.Scale));
        if (cursor is { Shape: CursorShape.Image })
        {
            if (device.ShownCursor == cursor && device.ShownScale == scale) return;
            ShowImage(device, cursor, scale);
            return;
        }
        var shape = frame ?? ShapeOf(cursor!.Shape);
        if (device.ShapeDevice != 0)
        {
            if (shape == device.ShownShape) return;
            device.ShownShape = shape;
            device.ShownCursor = null;
            WpCursorShapeDeviceV1.SetShape(device.ShapeDevice, device.EnterSerial, shape);
            return;
        }
        if (shape == device.ShownShape && scale == device.ShownScale) return;
        // Without an image of the theme's, the compositor keeps the pointer it showed (its default, on entering).
        if (!_wayland.CursorTheme.TryGet(shape, scale, out var image)) return;
        device.ShownShape = shape;
        device.ShownCursor = null;
        device.ShownScale = scale;
        // A buffer scale must divide the buffer's size: an image the theme has no size of the scale's for shows unscaled.
        var bufferScale = image.Width % scale == 0 && image.Height % scale == 0 ? scale : 1;
        AttachCursor(device, image.Buffer, image.Width, image.Height, bufferScale);
        ShowSurface(device, device.CursorSurface, image.HotspotX / bufferScale, image.HotspotY / bufferScale);
    }

    /// <summary>
    /// Shows <paramref name="cursor"/>'s image at <paramref name="scale"/> pixels to a unit (whole: the compositor fits
    /// it to a fractional display), on the device's cursor surface.
    /// </summary>
    private void ShowImage(Pointing device, PointerCursor cursor, int scale)
    {
        var (pixels, hotX, hotY) = cursor.ForScale(scale);
        // A buffer's size is a whole number of its scale's pixels: the rest of the last unit stays clear.
        var width = (pixels.Width + scale - 1) / scale * scale;
        var height = (pixels.Height + scale - 1) / scale * scale;
        var buffer = WaylandImages.CreateBuffer(_wayland.Shm, pixels, width, height);
        if (buffer == 0) return;
        device.ShownShape = null;
        device.ShownCursor = cursor;
        device.ShownScale = scale;
        var old = device.ImageBuffer;
        AttachCursor(device, buffer, width, height, scale);
        device.ImageBuffer = buffer;
        ShowSurface(device, device.CursorSurface, hotX / scale, hotY / scale);
        // Replaced on the surface before it goes, so the compositor never shows a buffer that is gone.
        if (old != 0) WlBuffer.Destroy(old);
    }

    private void AttachCursor(Pointing device, nint buffer, int width, int height, int bufferScale)
    {
        if (device.CursorSurface == 0) device.CursorSurface = WlCompositor.CreateSurface(_wayland.Compositor);
        WlSurface.SetBufferScale(device.CursorSurface, bufferScale);
        WlSurface.Attach(device.CursorSurface, buffer, 0, 0);
        WlSurface.DamageBuffer(device.CursorSurface, 0, 0, width, height);
        WlSurface.Commit(device.CursorSurface);
    }

    /// <summary>Has the device's pointer be <paramref name="surface"/>, its hotspot in the surface's units; no pointer at all for 0.</summary>
    private static void ShowSurface(Pointing device, nint surface, int hotspotX, int hotspotY)
    {
        if (device.IsTool) ZwpTabletToolV2.SetCursor(device.Proxy, device.EnterSerial, surface, hotspotX, hotspotY);
        else WlPointer.SetCursor(device.Proxy, device.EnterSerial, surface, hotspotX, hotspotY);
    }

    /// <summary>The compositor's shape for one of the framework's: they have the same set, CSS's.</summary>
    internal static WpCursorShapeDeviceV1.Shape ShapeOf(CursorShape shape) => shape switch
    {
        CursorShape.Text => WpCursorShapeDeviceV1.Shape.Text,
        CursorShape.VerticalText => WpCursorShapeDeviceV1.Shape.VerticalText,
        CursorShape.PointingHand => WpCursorShapeDeviceV1.Shape.Pointer,
        CursorShape.Help => WpCursorShapeDeviceV1.Shape.Help,
        CursorShape.ContextMenu => WpCursorShapeDeviceV1.Shape.ContextMenu,
        CursorShape.Progress => WpCursorShapeDeviceV1.Shape.Progress,
        CursorShape.Wait => WpCursorShapeDeviceV1.Shape.Wait,
        CursorShape.Crosshair => WpCursorShapeDeviceV1.Shape.Crosshair,
        CursorShape.Cell => WpCursorShapeDeviceV1.Shape.Cell,
        CursorShape.Alias => WpCursorShapeDeviceV1.Shape.Alias,
        CursorShape.Copy => WpCursorShapeDeviceV1.Shape.Copy,
        CursorShape.Move => WpCursorShapeDeviceV1.Shape.Move,
        CursorShape.NoDrop => WpCursorShapeDeviceV1.Shape.NoDrop,
        CursorShape.NotAllowed => WpCursorShapeDeviceV1.Shape.NotAllowed,
        CursorShape.Grab => WpCursorShapeDeviceV1.Shape.Grab,
        CursorShape.Grabbing => WpCursorShapeDeviceV1.Shape.Grabbing,
        CursorShape.AllScroll => WpCursorShapeDeviceV1.Shape.AllScroll,
        CursorShape.ZoomIn => WpCursorShapeDeviceV1.Shape.ZoomIn,
        CursorShape.ZoomOut => WpCursorShapeDeviceV1.Shape.ZoomOut,
        CursorShape.ResizeColumn => WpCursorShapeDeviceV1.Shape.ColResize,
        CursorShape.ResizeRow => WpCursorShapeDeviceV1.Shape.RowResize,
        CursorShape.ResizeLeftRight => WpCursorShapeDeviceV1.Shape.EwResize,
        CursorShape.ResizeUpDown => WpCursorShapeDeviceV1.Shape.NsResize,
        CursorShape.ResizeTopLeftBottomRight => WpCursorShapeDeviceV1.Shape.NwseResize,
        CursorShape.ResizeTopRightBottomLeft => WpCursorShapeDeviceV1.Shape.NeswResize,
        CursorShape.ResizeLeft => WpCursorShapeDeviceV1.Shape.WResize,
        CursorShape.ResizeRight => WpCursorShapeDeviceV1.Shape.EResize,
        CursorShape.ResizeTop => WpCursorShapeDeviceV1.Shape.NResize,
        CursorShape.ResizeBottom => WpCursorShapeDeviceV1.Shape.SResize,
        CursorShape.ResizeTopLeft => WpCursorShapeDeviceV1.Shape.NwResize,
        CursorShape.ResizeTopRight => WpCursorShapeDeviceV1.Shape.NeResize,
        CursorShape.ResizeBottomLeft => WpCursorShapeDeviceV1.Shape.SwResize,
        CursorShape.ResizeBottomRight => WpCursorShapeDeviceV1.Shape.SeResize,
        _ => WpCursorShapeDeviceV1.Shape.Default,
    };
}
