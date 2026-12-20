using Cis.Interop.Linux;
using static Cis.Interop.Linux.WlDataDeviceManager;

namespace Cis.Platform.Linux;

/// <summary>
/// What another client (or the app itself) offers through the seat's data device: the clipboard's content, or a
/// drag's, which also says what its source lets a drop do (<see cref="SourceActions"/>) and what the compositor chose
/// of that and of what the app answered (<see cref="Action"/>).
/// </summary>
internal sealed class WaylandDataOffer : WaylandOffer, WlDataOffer.IEvents
{
    public WaylandDataOffer(WaylandConnection wayland, nint proxy)
        : base(wayland, proxy)
    {
        WlDataOffer.Listen(proxy, this);
    }

    /// <summary>
    /// What the drag's source lets a drop do (<c>source_actions</c>, version 3); before version 3, which has no
    /// actions, a copy, as compositors take it.
    /// </summary>
    public DndAction SourceActions { get; private set; } = DndAction.Copy;

    /// <summary>The action the compositor chose (<c>action</c>, version 3): one of the source's and the app's, or none.</summary>
    public DndAction Action { get; private set; }

    /// <summary>Whether the offer has a drag's actions (version 3): <c>set_actions</c> and <c>finish</c> are sent to it.</summary>
    public bool HasActions => Proxy != 0 && WaylandProxies.VersionOf(Proxy) >= WlDataOffer.SetActionsSince;

    void WlDataOffer.IEvents.Offer(nint proxy, string? mimeType) => Offered(mimeType);

    void WlDataOffer.IEvents.SourceActions(nint proxy, DndAction sourceActions) => SourceActions = sourceActions;

    void WlDataOffer.IEvents.Action(nint proxy, DndAction dndAction) => Action = dndAction;

    protected override void Receive(nint proxy, string type, int fd) => WlDataOffer.Receive(proxy, type, fd);

    protected override void DestroyProxy(nint proxy) => WlDataOffer.Destroy(proxy);
}
