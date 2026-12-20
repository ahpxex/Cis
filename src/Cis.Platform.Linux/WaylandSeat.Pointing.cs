using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// What points at the app's windows and presses on them, each followed by the window's <see cref="PointerTracker"/>:
/// the seat's pointer and its tablets' tools.
/// </summary>
/// <remarks>
/// A press may be the window's frame's (its title bar, its edges: <see cref="LinuxView.TakePress"/>), which then has
/// its release too; one of the primary button may start a drag, as may a move while it is held. A press stops a
/// scroll's momentum where it is, as a finger on a moving list does. Each device shows its own pointer shape: by name
/// where the compositor has <c>cursor-shape-v1</c>, else as an image of the user's theme at the window's scale, on a
/// surface of its own (the protocol lets a surface be one tool's cursor only).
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

        /// <summary>The surface the theme's images show on, where the compositor has no cursor-shape-v1.</summary>
        public nint CursorSurface;
    }

    private void PointingEntered(Pointing device, LinuxView? view, uint serial, Point position, KeyModifiers modifiers, TimeSpan time)
    {
        device.EnterSerial = serial;
        device.View = view;
        device.Position = position;
        device.FramePresses = PointerButtons.None;
        device.ShownShape = null;
        if (view is null) return;
        ApplyCursor(device, view);
        if (Usable(view)) view.Pointer.Entered(position, modifiers, time, device.Type);
    }

    private void PointingLeft(Pointing device, KeyModifiers modifiers, TimeSpan time)
    {
        var view = device.View;
        device.View = null;
        if (view is not null && Usable(view)) view.Pointer.Exited(device.Position, modifiers, time);
    }

    private void PointingMoved(Pointing device, Point position, KeyModifiers modifiers, float pressure, TimeSpan time)
    {
        device.Position = position;
        if (device.View is not { } view || !Usable(view)) return;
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

    /// <summary>
    /// Shows the shape of where <paramref name="device"/> is on <paramref name="view"/>: a resize shape over the edges
    /// of a window that draws its own frame, else the shape the window asked for. Sent only when it changes.
    /// </summary>
    private void ApplyCursor(Pointing device, LinuxView view)
    {
        if (device.Proxy == 0) return;
        var shape = LinuxView.ResizeShape(view.ResizeEdgeAt(device.Position)) ?? view.Cursor switch
        {
            PointerCursor.Text => WpCursorShapeDeviceV1.Shape.Text,
            PointerCursor.PointingHand => WpCursorShapeDeviceV1.Shape.Pointer,
            PointerCursor.ResizeLeftRight => WpCursorShapeDeviceV1.Shape.EwResize,
            PointerCursor.ResizeUpDown => WpCursorShapeDeviceV1.Shape.NsResize,
            _ => WpCursorShapeDeviceV1.Shape.Default,
        };
        if (device.ShapeDevice != 0)
        {
            if (shape == device.ShownShape) return;
            device.ShownShape = shape;
            WpCursorShapeDeviceV1.SetShape(device.ShapeDevice, device.EnterSerial, shape);
            return;
        }
        var scale = Math.Max(1, (int)MathF.Ceiling(view.Metrics.Scale));
        if (shape == device.ShownShape && scale == device.ShownScale) return;
        // Without an image of the theme's, the compositor keeps the pointer it showed (its default, on entering).
        if (!_wayland.CursorTheme.TryGet(shape, scale, out var image)) return;
        device.ShownShape = shape;
        device.ShownScale = scale;
        if (device.CursorSurface == 0) device.CursorSurface = WlCompositor.CreateSurface(_wayland.Compositor);
        // A buffer scale must divide the buffer's size: an image the theme has no size of the scale's for shows unscaled.
        var bufferScale = image.Width % scale == 0 && image.Height % scale == 0 ? scale : 1;
        WlSurface.SetBufferScale(device.CursorSurface, bufferScale);
        WlSurface.Attach(device.CursorSurface, image.Buffer, 0, 0);
        WlSurface.DamageBuffer(device.CursorSurface, 0, 0, image.Width, image.Height);
        WlSurface.Commit(device.CursorSurface);
        var (hotspotX, hotspotY) = (image.HotspotX / bufferScale, image.HotspotY / bufferScale);
        if (device.IsTool) ZwpTabletToolV2.SetCursor(device.Proxy, device.EnterSerial, device.CursorSurface, hotspotX, hotspotY);
        else WlPointer.SetCursor(device.Proxy, device.EnterSerial, device.CursorSurface, hotspotX, hotspotY);
    }
}
