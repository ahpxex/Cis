using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>The seat's primary selection device (<c>zwp_primary_selection_device_v1</c>), where the compositor has one.</summary>
internal sealed partial class WaylandSeat : ZwpPrimarySelectionDeviceV1.IEvents
{
    private nint _primaryDevice;
    // The offers the device introduced, until it says which is the selection.
    private readonly List<WaylandPrimaryOffer> _newPrimaryOffers = [];
    private WaylandPrimaryOffer? _primarySelection;

    /// <summary>The seat's primary selection device; 0 where the compositor has none.</summary>
    public nint PrimaryDevice => _primaryDevice;

    /// <summary>What the primary selection holds, as the compositor last told the app (it tells the client with the keyboard).</summary>
    public WaylandPrimaryOffer? PrimarySelection => _primarySelection;

    private void BindPrimaryDevice()
    {
        if (_primaryDevice != 0 || _wayland.PrimarySelectionManager == 0) return;
        _primaryDevice = ZwpPrimarySelectionDeviceManagerV1.GetDevice(_wayland.PrimarySelectionManager, _seat);
        ZwpPrimarySelectionDeviceV1.Listen(_primaryDevice, this);
    }

    void ZwpPrimarySelectionDeviceV1.IEvents.DataOffer(nint proxy, nint offer) => _newPrimaryOffers.Add(new WaylandPrimaryOffer(_wayland, offer));

    void ZwpPrimarySelectionDeviceV1.IEvents.Selection(nint proxy, nint id)
    {
        _primarySelection?.Destroy();
        _primarySelection = null;
        for (var i = _newPrimaryOffers.Count - 1; i >= 0; i--)
        {
            if (_newPrimaryOffers[i].Proxy != id) continue;
            _primarySelection = _newPrimaryOffers[i];
            _newPrimaryOffers.RemoveAt(i);
        }
    }

    private void ReleasePrimaryDevice()
    {
        _primarySelection?.Destroy();
        _primarySelection = null;
        foreach (var offer in _newPrimaryOffers) offer.Destroy();
        _newPrimaryOffers.Clear();
        if (_primaryDevice != 0) ZwpPrimarySelectionDeviceV1.Destroy(_primaryDevice);
        _primaryDevice = 0;
    }
}
