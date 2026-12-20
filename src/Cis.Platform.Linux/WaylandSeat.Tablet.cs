using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The seat's graphics tablets (<c>zwp_tablet_manager_v2</c>): each tool a pen (<see cref="TabletToolInput{TTarget}"/>)
/// that the window follows with the mouse, as on macOS and Windows.
/// </summary>
/// <remarks>
/// <para>
/// Bound, the tablet's tools come to the app as tools rather than as the pointer the compositor makes of them
/// otherwise. A tool's presses are the pointer's (<see cref="PointingPressed"/>): counted in a row with the mouse's,
/// taken by the window's frame on its title bar and edges, and a drag may start from the tip's. Whether the compositor
/// lets a tool's serial move the window or start a drag is its own: GNOME does, sway doesn't yet (it takes the
/// pointer's and touch's), and the press then does nothing. Each tool shows the window's pointer shape.
/// </para>
/// <para>
/// The tablets themselves are kept only so the compositor sends their tools' events (it sends a tool's only to a
/// client that has the tablet), and destroyed as they are removed; the pads' buttons, rings and strips aren't used,
/// and their objects are destroyed as they come.
/// </para>
/// </remarks>
internal sealed partial class WaylandSeat : ZwpTabletSeatV2.IEvents, ZwpTabletV2.IEvents
{
    private nint _tabletSeat;
    private readonly List<nint> _tablets = [];
    private readonly List<Tool> _tools = [];

    /// <summary>Makes the seat's tablet seat, once the compositor's tablet manager is bound.</summary>
    private void BindTablets()
    {
        if (_tabletSeat != 0 || _wayland.TabletManager == 0) return;
        _tabletSeat = ZwpTabletManagerV2.GetTabletSeat(_wayland.TabletManager, _seat);
        ZwpTabletSeatV2.Listen(_tabletSeat, this);
    }

    void ZwpTabletSeatV2.IEvents.TabletAdded(nint proxy, nint id)
    {
        _tablets.Add(id);
        ZwpTabletV2.Listen(id, this);
    }

    void ZwpTabletSeatV2.IEvents.ToolAdded(nint proxy, nint id) => _tools.Add(new Tool(this, id));

    // The pad's buttons, rings and strips aren't used.
    void ZwpTabletSeatV2.IEvents.PadAdded(nint proxy, nint id) => ZwpTabletPadV2.Destroy(id);

    void ZwpTabletV2.IEvents.Removed(nint proxy)
    {
        _tablets.Remove(proxy);
        ZwpTabletV2.Destroy(proxy);
    }

    private void ReleaseTablets()
    {
        foreach (var tool in _tools) tool.Destroy();
        _tools.Clear();
        foreach (var tablet in _tablets) ZwpTabletV2.Destroy(tablet);
        _tablets.Clear();
        if (_tabletSeat != 0) ZwpTabletSeatV2.Destroy(_tabletSeat);
        _tabletSeat = 0;
    }

    /// <summary>One tool of the seat's tablets: its events gathered into the pen's (<see cref="TabletToolInput{TTarget}"/>) and routed as the pointer's.</summary>
    private sealed class Tool : ZwpTabletToolV2.IEvents, IPenSink<LinuxView>
    {
        private readonly WaylandSeat _seat;
        private readonly TabletToolInput<LinuxView> _input;
        // The serial of the tool's latest coming into proximity, which its cursor is set with.
        private uint _proximitySerial;

        public Tool(WaylandSeat seat, nint proxy)
        {
            _seat = seat;
            _input = new TabletToolInput<LinuxView>(this);
            Pointing = new Pointing(PointerType.Pen, isTool: true) { Proxy = proxy };
            ZwpTabletToolV2.Listen(proxy, this);
            var shapes = seat._wayland.CursorShapeManager;
            if (shapes != 0) Pointing.ShapeDevice = WpCursorShapeManagerV1.GetTabletToolV2(shapes, proxy);
        }

        /// <summary>Where the tool is and on which window, its presses and its shape.</summary>
        public Pointing Pointing { get; }

        void ZwpTabletToolV2.IEvents.Type(nint proxy, ZwpTabletToolV2.Type toolType) => _input.Kind = toolType switch
        {
            ZwpTabletToolV2.Type.Eraser => TabletToolKind.Eraser,
            ZwpTabletToolV2.Type.Mouse or ZwpTabletToolV2.Type.Lens => TabletToolKind.Mouse,
            _ => TabletToolKind.Pen,
        };

        void ZwpTabletToolV2.IEvents.Capability(nint proxy, ZwpTabletToolV2.Capability capability)
        {
            if (capability == ZwpTabletToolV2.Capability.Pressure) _input.HasPressure = true;
        }

        void ZwpTabletToolV2.IEvents.ProximityIn(nint proxy, uint serial, nint tablet, nint surface)
        {
            _seat.LatestSerial = serial;
            _proximitySerial = serial;
            _input.ProximityIn(serial, _seat.ViewOf(surface));
        }

        void ZwpTabletToolV2.IEvents.ProximityOut(nint proxy) => _input.ProximityOut();

        void ZwpTabletToolV2.IEvents.Down(nint proxy, uint serial)
        {
            _seat.LatestSerial = serial;
            _input.Down(serial);
        }

        void ZwpTabletToolV2.IEvents.Up(nint proxy) => _input.Up();

        void ZwpTabletToolV2.IEvents.Motion(nint proxy, double x, double y) => _input.Motion(new Point((float)x, (float)y));

        void ZwpTabletToolV2.IEvents.Pressure(nint proxy, uint pressure) => _input.Pressure(pressure);

        void ZwpTabletToolV2.IEvents.Button(nint proxy, uint serial, uint button, ZwpTabletToolV2.ButtonState state)
        {
            _seat.LatestSerial = serial;
            _input.Button(serial, button, state == ZwpTabletToolV2.ButtonState.Pressed);
        }

        void ZwpTabletToolV2.IEvents.Frame(nint proxy, uint time) => _input.Frame(LinuxClock.FromEventTime(time), _seat.Modifiers);

        void ZwpTabletToolV2.IEvents.Removed(nint proxy)
        {
            _input.Removed(LinuxClock.Now);
            _seat._tools.Remove(this);
            Destroy();
        }

        /// <summary><paramref name="view"/> is closing: the tool is followed on untold until it comes over another.</summary>
        public void Forget(LinuxView view)
        {
            _input.Forget(view);
            if (Pointing.View == view) Pointing.View = null;
        }

        public void Destroy()
        {
            if (Pointing.Proxy == 0) return;
            if (Pointing.ShapeDevice != 0) WpCursorShapeDeviceV1.Destroy(Pointing.ShapeDevice);
            ZwpTabletToolV2.Destroy(Pointing.Proxy);
            // After the tool, whose cursor it was.
            if (Pointing.CursorSurface != 0) WlSurface.Destroy(Pointing.CursorSurface);
            Pointing.ShapeDevice = Pointing.Proxy = Pointing.CursorSurface = 0;
            Pointing.View = null;
        }

        void IPenSink<LinuxView>.Entered(LinuxView target, PointerType type, Point position, KeyModifiers modifiers, TimeSpan time)
        {
            Pointing.Type = type;
            _seat.PointingEntered(Pointing, target, _proximitySerial, position, modifiers, time);
        }

        void IPenSink<LinuxView>.Exited(LinuxView target, Point position, KeyModifiers modifiers, TimeSpan time)
        {
            Pointing.Position = position;
            _seat.PointingLeft(Pointing, modifiers, time);
        }

        void IPenSink<LinuxView>.Pressed(LinuxView target, PointerType type, uint serial, PointerButtons button, Point position, KeyModifiers modifiers,
            float pressure, TimeSpan time)
        {
            Pointing.Position = position;
            _seat.PointingPressed(Pointing, serial, button, modifiers, pressure, time);
        }

        void IPenSink<LinuxView>.Released(LinuxView target, PointerType type, PointerButtons button, Point position, KeyModifiers modifiers, TimeSpan time)
        {
            Pointing.Position = position;
            _seat.PointingReleased(Pointing, button, modifiers, time);
        }

        void IPenSink<LinuxView>.Moved(LinuxView target, PointerType type, Point position, KeyModifiers modifiers, float pressure, TimeSpan time) =>
            _seat.PointingMoved(Pointing, position, modifiers, pressure, time);

        void IPenSink<LinuxView>.Cancelled(LinuxView target, TimeSpan time) => _seat.PointingCancelled(Pointing, time);
    }
}
