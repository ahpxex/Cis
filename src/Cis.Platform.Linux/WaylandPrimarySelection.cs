using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The primary selection (<see cref="IPlatform.PrimarySelection"/>): what the user last selected, which a middle click
/// pastes, through the seat's <c>zwp_primary_selection_device_v1</c>, where the compositor has the protocol
/// (<c>zwp_primary_selection_device_manager_v1</c>: GNOME, KDE and wlroots' compositors do).
/// </summary>
/// <remarks>See <see cref="WaylandSelection"/> for how it is read and set.</remarks>
internal sealed class WaylandPrimarySelection(WaylandConnection wayland) : WaylandSelection(wayland), ZwpPrimarySelectionSourceV1.IEvents
{
    private WaylandSeat? Seat => SeatWith(static seat => seat.PrimaryDevice != 0);

    protected override WaylandOffer? Offer => Seat?.PrimarySelection;

    protected override nint CreateSource()
    {
        if (Seat is null || Wayland.PrimarySelectionManager == 0) return 0;
        var source = ZwpPrimarySelectionDeviceManagerV1.CreateSource(Wayland.PrimarySelectionManager);
        ZwpPrimarySelectionSourceV1.Listen(source, this);
        return source;
    }

    protected override void OfferType(nint source, string type) => ZwpPrimarySelectionSourceV1.Offer(source, type);

    protected override void SetSelection(nint source)
    {
        if (Seat is { } seat) ZwpPrimarySelectionDeviceV1.SetSelection(seat.PrimaryDevice, source, seat.LatestSerial);
    }

    protected override void DestroySource(nint source) => ZwpPrimarySelectionSourceV1.Destroy(source);

    void ZwpPrimarySelectionSourceV1.IEvents.Send(nint proxy, string? mimeType, int fd) => OnSend(proxy, mimeType, fd);

    void ZwpPrimarySelectionSourceV1.IEvents.Cancelled(nint proxy) => OnCancelled(proxy);
}
