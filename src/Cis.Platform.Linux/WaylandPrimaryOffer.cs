using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>What the primary selection holds, as another client (or the app itself) offers it (<c>zwp_primary_selection_offer_v1</c>).</summary>
internal sealed class WaylandPrimaryOffer : WaylandOffer, ZwpPrimarySelectionOfferV1.IEvents
{
    public WaylandPrimaryOffer(WaylandConnection wayland, nint proxy)
        : base(wayland, proxy)
    {
        ZwpPrimarySelectionOfferV1.Listen(proxy, this);
    }

    void ZwpPrimarySelectionOfferV1.IEvents.Offer(nint proxy, string? mimeType) => Offered(mimeType);

    protected override void Receive(nint proxy, string type, int fd) => ZwpPrimarySelectionOfferV1.Receive(proxy, type, fd);

    protected override void DestroyProxy(nint proxy) => ZwpPrimarySelectionOfferV1.Destroy(proxy);
}
