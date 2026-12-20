using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>The clipboard: the seat's selection (<c>wl_data_device</c>).</summary>
/// <remarks>See <see cref="WaylandSelection"/> for how it is read and set.</remarks>
internal sealed class WaylandClipboard(WaylandConnection wayland) : WaylandSelection(wayland), WlDataSource.IEvents
{
    private WaylandSeat? Seat => Wayland.ClipboardSeat;

    protected override WaylandOffer? Offer => Seat?.Selection;

    protected override nint CreateSource()
    {
        if (Seat is not { DataDevice: not 0 }) return 0;
        var source = WlDataDeviceManager.CreateDataSource(Wayland.DataDeviceManager);
        WlDataSource.Listen(source, this);
        return source;
    }

    protected override void OfferType(nint source, string type) => WlDataSource.Offer(source, type);

    protected override void SetSelection(nint source)
    {
        if (Seat is { DataDevice: not 0 } seat) WlDataDevice.SetSelection(seat.DataDevice, source, seat.LatestSerial);
    }

    protected override void DestroySource(nint source) => WlDataSource.Destroy(source);

    void WlDataSource.IEvents.Send(nint proxy, string? mimeType, int fd) => OnSend(proxy, mimeType, fd);

    void WlDataSource.IEvents.Cancelled(nint proxy) => OnCancelled(proxy);
}
