using Cis.Graphics;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// A selection of the seat's, as an <see cref="IClipboard"/>: the clipboard (<see cref="WaylandClipboard"/>) or the
/// primary selection (<see cref="WaylandPrimarySelection"/>), which differ only in the protocol objects they go through.
/// Reading asks the offering client for one of its types and reads the pipe off the UI thread
/// (<see cref="WaylandOffer"/>); setting offers a source, whose bytes are made and written when a client asks for one of
/// its types.
/// </summary>
/// <remarks>
/// <para>
/// Compositors tell a selection only to the client with the keyboard, and take a new one only with the serial of a
/// recent input event the client had (a key, a press): the app reads and sets it as the user works in it, as on every
/// system. Without a seat, or before the compositor told a selection, it is empty; one set without a seat to set it on
/// is dropped.
/// </para>
/// <para>
/// While the app's own content is the selection it is answered from memory: the app pasting what it set never goes
/// through a pipe to itself.
/// </para>
/// </remarks>
internal abstract class WaylandSelection(WaylandConnection wayland) : IClipboard
{
    private nint _source;
    private ClipboardContent? _owned;
    private List<(string Type, Lazy<byte[]?> Bytes)> _offers = [];

    protected WaylandConnection Wayland => wayland;

    /// <summary>What the selection holds, as the compositor last told the seat it is set through; null for nothing.</summary>
    protected abstract WaylandOffer? Offer { get; }

    /// <summary>
    /// Makes a source the selection is set to, listening to its events (which come to <see cref="OnSend"/> and
    /// <see cref="OnCancelled"/>); 0 where there is no seat to set it on.
    /// </summary>
    protected abstract nint CreateSource();

    protected abstract void OfferType(nint source, string type);

    /// <summary>Makes <paramref name="source"/> the selection, with the serial of the seat's latest input.</summary>
    protected abstract void SetSelection(nint source);

    protected abstract void DestroySource(nint source);

    /// <summary>Whether the selection holds the app's own copy: until another client's copy replaces it (the compositor cancels the app's source).</summary>
    internal bool HoldsOwnCopy => _owned is not null;

    public ClipboardFormats Formats => _owned?.Formats ?? Offer?.Formats ?? ClipboardFormats.None;

    public async Task<string?> GetTextAsync() => _owned is { } owned ? owned.Text : Offer is { } offer ? await offer.ReadTextAsync() : null;

    public async Task<Bitmap?> GetImageAsync() => _owned is { } owned ? owned.Image : Offer is { } offer ? await offer.ReadImageAsync() : null;

    public async Task<IReadOnlyList<PickedFile>> GetFilesAsync()
    {
        var paths = _owned is { } owned ? owned.Files : Offer is { } offer ? await offer.ReadFilesAsync() : [];
        return [.. paths.Select(path => new PickedFile(path))];
    }

    public async Task<string?> GetHtmlAsync() => _owned is { } owned ? owned.Html : Offer is { } offer ? await offer.ReadHtmlAsync() : null;

    public async Task<string?> GetRtfAsync() => _owned is { } owned ? owned.Rtf : Offer is { } offer ? await offer.ReadRtfAsync() : null;

    public async Task<Uri?> GetUrlAsync() => _owned is { } owned ? owned.Url : Offer is { } offer ? await offer.ReadUrlAsync() : null;

    public bool HasData(string type)
    {
        CheckDataType(type);
        if (_owned is { } owned) return owned.Data.ContainsKey(type);
        return Offer?.Has(ClipboardTypes.OfData(type)) ?? false;
    }

    public async Task<byte[]?> GetDataAsync(string type)
    {
        CheckDataType(type);
        if (_owned is { } owned) return owned.Data.TryGetValue(type, out var bytes) ? bytes : null;
        return Offer is { } offer ? await offer.ReadDataAsync(type) : null;
    }

    private static void CheckDataType(string type)
    {
        if (!ClipboardContent.IsDataType(type)) throw new ArgumentException($"'{type}' isn't an app's own type of data: name it in reverse-DNS, as com.example.app.kind.", nameof(type));
    }

    public void SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Set(new ClipboardContent { Text = text });
    }

    public void Set(ClipboardContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        content.Validate();
        var source = CreateSource();
        if (source == 0) return;
        var offers = ClipboardTypes.Offers(content);
        foreach (var (type, _) in offers) OfferType(source, type);
        SetSelection(source);
        // Sent now, not when the event loop next waits: a client asking for the selection meanwhile, or setting it
        // (which makes this request older than its own to the compositor), would otherwise see what was before.
        _ = WaylandClient.wl_display_flush(wayland.Display);
        Release();
        (_source, _owned, _offers) = (source, content, offers);
    }

    /// <summary>A client asks for the content of <paramref name="mimeType"/>: written to <paramref name="fd"/> off the UI thread.</summary>
    protected void OnSend(nint source, string? mimeType, int fd)
    {
        if (source == _source)
        {
            foreach (var (type, bytes) in _offers)
            {
                if (type != mimeType) continue;
                WaylandTransfer.WriteAndClose(fd, bytes);
                return;
            }
        }
        _ = Libc.close(fd);
    }

    /// <summary>Another client's content took the selection (or the compositor refused this one): the content is theirs now.</summary>
    protected void OnCancelled(nint source)
    {
        if (source == _source)
        {
            Release();
            return;
        }
        DestroySource(source);
    }

    private void Release()
    {
        if (_source != 0) DestroySource(_source);
        _source = 0;
        _owned = null;
        _offers = [];
    }

    /// <summary>
    /// The seat the selection is read and set through: the one with the keyboard on one of the app's windows, else the
    /// first that <paramref name="has"/> what it takes.
    /// </summary>
    protected WaylandSeat? SeatWith(Func<WaylandSeat, bool> has)
    {
        WaylandSeat? first = null;
        foreach (var seat in wayland.Seats)
        {
            if (!has(seat)) continue;
            if (seat.HasKeyboard) return seat;
            first ??= seat;
        }
        return first;
    }

    /// <summary>The connection is closing: the app's content goes with it.</summary>
    public void Dispose() => Release();
}
