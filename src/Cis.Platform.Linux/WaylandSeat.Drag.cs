using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>Drags over the app's windows, as the seat's data device tells them (<see cref="WaylandDropTarget"/>).</summary>
internal sealed partial class WaylandSeat
{
    private WaylandDropTarget? _dropTarget;

    private WaylandDropTarget DropTarget => _dropTarget ??= new WaylandDropTarget(_wayland, this);

    void WlDataDevice.IEvents.Enter(nint proxy, uint serial, nint surface, double x, double y, nint id) =>
        DropTarget.Enter(serial, surface, x, y, TakeOffer(id));

    void WlDataDevice.IEvents.Motion(nint proxy, uint time, double x, double y) => DropTarget.Motion(x, y);

    void WlDataDevice.IEvents.Leave(nint proxy) => DropTarget.Leave();

    void WlDataDevice.IEvents.Drop(nint proxy) => DropTarget.Drop();
}
