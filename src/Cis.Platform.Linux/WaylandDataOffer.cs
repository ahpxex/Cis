using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// What another client (or the app itself) offers through the seat's data device: the clipboard's content, or a drag's.
/// It lists the MIME types it has; the content of one is read on request (<see cref="ReadAsync"/>).
/// </summary>
internal sealed class WaylandDataOffer : WlDataOffer.IEvents
{
    private readonly WaylandConnection _wayland;
    private readonly List<string> _types = [];
    private nint _proxy;

    public WaylandDataOffer(WaylandConnection wayland, nint proxy)
    {
        _wayland = wayland;
        _proxy = proxy;
        WlDataOffer.Listen(proxy, this);
    }

    /// <summary>The <c>wl_data_offer</c>; 0 once destroyed.</summary>
    public nint Proxy => _proxy;

    /// <summary>The MIME types offered, in the offerer's order (its preferred first).</summary>
    public IReadOnlyList<string> Types => _types;

    void WlDataOffer.IEvents.Offer(nint proxy, string? mimeType)
    {
        if (mimeType is { Length: > 0 } && !_types.Contains(mimeType)) _types.Add(mimeType);
    }

    /// <summary>Whether <paramref name="type"/> is offered.</summary>
    public bool Has(string type) => _types.Contains(type);

    /// <summary>
    /// Reads the content of <paramref name="type"/>: null when it isn't offered, the offer is gone, or the offerer
    /// sends more than <see cref="ClipboardContent.MaxReadBytes"/> or stalls.
    /// </summary>
    public Task<byte[]?> ReadAsync(string type)
    {
        if (_proxy == 0 || !Has(type) || !WaylandTransfer.Pipe(out var readEnd, out var writeEnd)) return Task.FromResult<byte[]?>(null);
        WlDataOffer.Receive(_proxy, type, writeEnd);
        // The request carries the write end, which the compositor passes on: this side's copy closes now, so the read
        // ends when the offerer closes its own.
        _ = Libc.close(writeEnd);
        _ = WaylandClient.wl_display_flush(_wayland.Display);
        return WaylandTransfer.ReadAsync(readEnd, ClipboardContent.MaxReadBytes);
    }

    public void Destroy()
    {
        if (_proxy == 0) return;
        WlDataOffer.Destroy(_proxy);
        _proxy = 0;
    }
}
