using System.Text;
using Cis.Graphics;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The clipboard: the seat's selection (<c>wl_data_device</c>). Reading asks the offering client for one of its types
/// and reads the pipe off the UI thread; copying offers a data source, whose bytes are made and written when a client
/// asks for one of its types.
/// </summary>
/// <remarks>
/// <para>
/// Compositors tell the selection only to the client with the keyboard, and take a new one only with the serial of a
/// recent input event the client had (a key, a press): the app reads and sets the clipboard as the user works in it, as
/// on every system. Without a seat, or before the compositor told a selection, the clipboard is empty; a copy without a
/// seat to set it on is dropped.
/// </para>
/// <para>
/// While the app's own copy is the selection the content is answered from memory: the app pasting its own copy never
/// goes through a pipe to itself.
/// </para>
/// </remarks>
internal sealed class WaylandClipboard(WaylandConnection wayland) : IClipboard, WlDataSource.IEvents
{
    private nint _source;
    private ClipboardContent? _owned;
    private List<(string Type, Lazy<byte[]?> Bytes)> _offers = [];

    private WaylandDataOffer? Selection => wayland.ClipboardSeat?.Selection;

    /// <summary>Whether the clipboard holds the app's own copy: until another client's copy replaces it (the compositor cancels the app's source).</summary>
    internal bool HoldsOwnCopy => _owned is not null;

    public ClipboardFormats Formats =>
        _owned?.Formats ?? (Selection is { } offer ? ClipboardTypes.FormatsOf(offer.Types) : ClipboardFormats.None);

    public async Task<string?> GetTextAsync()
    {
        if (_owned is { } owned) return owned.Text;
        if (Selection is not { } offer) return null;
        foreach (var type in ClipboardTypes.TextTypes)
        {
            if (offer.Has(type)) return await ReadTextAsync(offer, type);
        }
        // A text type with another character set: read as the bytes say.
        foreach (var type in offer.Types)
        {
            if (type.StartsWith("text/plain", StringComparison.OrdinalIgnoreCase)) return await ReadTextAsync(offer, type);
        }
        return null;
    }

    public async Task<Bitmap?> GetImageAsync()
    {
        if (_owned is { } owned) return owned.Image;
        if (Selection is not { } offer) return null;
        foreach (var type in (ReadOnlySpan<string>)[ClipboardTypes.Png, ClipboardTypes.Jpeg])
        {
            if (!offer.Has(type)) continue;
            if (await offer.ReadAsync(type) is not { } bytes) return null;
            return await Task.Run(() =>
            {
                try
                {
                    return ImageDecoder.Decode(bytes);
                }
                catch (InvalidDataException)
                {
                    return null;
                }
            });
        }
        return null;
    }

    public async Task<IReadOnlyList<PickedFile>> GetFilesAsync()
    {
        if (_owned is { } owned) return [.. owned.Files.Select(path => new PickedFile(path))];
        if (Selection is not { } offer || !offer.Has(ClipboardTypes.UriList)) return [];
        if (await ReadTextAsync(offer, ClipboardTypes.UriList) is not { } list) return [];
        return [.. ClipboardTypes.FilesOf(list).Select(path => new PickedFile(path))];
    }

    public async Task<string?> GetHtmlAsync()
    {
        if (_owned is { } owned) return owned.Html;
        return Selection is { } offer && offer.Has(ClipboardTypes.Html) ? await ReadTextAsync(offer, ClipboardTypes.Html) : null;
    }

    public async Task<string?> GetRtfAsync()
    {
        if (_owned is { } owned) return owned.Rtf;
        if (Selection is not { } offer) return null;
        var type = offer.Has(ClipboardTypes.Rtf) ? ClipboardTypes.Rtf : offer.Has(ClipboardTypes.ApplicationRtf) ? ClipboardTypes.ApplicationRtf : null;
        return type is null || await offer.ReadAsync(type) is not { } bytes ? null : Encoding.Latin1.GetString(bytes);
    }

    public async Task<Uri?> GetUrlAsync()
    {
        if (_owned is { } owned) return owned.Url;
        if (Selection is not { } offer) return null;
        if (offer.Has(ClipboardTypes.MozUrl) && await ReadTextAsync(offer, ClipboardTypes.MozUrl) is { } moz
            && Link(moz.Split('\n')[0].Trim()) is { } url)
        {
            return url;
        }
        if (!offer.Has(ClipboardTypes.UriList) || await ReadTextAsync(offer, ClipboardTypes.UriList) is not { } list) return null;
        foreach (var uri in ClipboardTypes.UrisOf(list))
        {
            if (!uri.IsFile) return uri;
        }
        return null;

        static Uri? Link(string text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) && !uri.IsFile ? uri : null;
    }

    public bool HasData(string type)
    {
        CheckDataType(type);
        if (_owned is { } owned) return owned.Data.ContainsKey(type);
        return Selection?.Has(ClipboardTypes.OfData(type)) ?? false;
    }

    public async Task<byte[]?> GetDataAsync(string type)
    {
        CheckDataType(type);
        if (_owned is { } owned) return owned.Data.TryGetValue(type, out var bytes) ? bytes : null;
        return Selection is { } offer ? await offer.ReadAsync(ClipboardTypes.OfData(type)) : null;
    }

    private static void CheckDataType(string type)
    {
        if (!ClipboardContent.IsDataType(type)) throw new ArgumentException($"'{type}' isn't an app's own type of data: name it in reverse-DNS, as com.example.app.kind.", nameof(type));
    }

    private static async Task<string?> ReadTextAsync(WaylandDataOffer offer, string type) =>
        await offer.ReadAsync(type) is { } bytes ? ClipboardTypes.Decode(bytes, type) : null;

    public void SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Set(new ClipboardContent { Text = text });
    }

    public void Set(ClipboardContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        content.Validate();
        if (wayland.ClipboardSeat is not { DataDevice: not 0 } seat) return;
        var source = WlDataDeviceManager.CreateDataSource(wayland.DataDeviceManager);
        WlDataSource.Listen(source, this);
        var offers = ClipboardTypes.Offers(content);
        foreach (var (type, _) in offers) WlDataSource.Offer(source, type);
        WlDataDevice.SetSelection(seat.DataDevice, source, seat.LatestSerial);
        // Sent now, not when the event loop next waits: a client asking for the clipboard meanwhile, or setting it
        // (which makes this request older than its own to the compositor), would otherwise see the copy before.
        _ = WaylandClient.wl_display_flush(wayland.Display);
        DestroySource();
        (_source, _owned, _offers) = (source, content, offers);
    }

    void WlDataSource.IEvents.Send(nint proxy, string? mimeType, int fd)
    {
        if (proxy == _source)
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

    void WlDataSource.IEvents.Cancelled(nint proxy)
    {
        // Another client's copy took the selection (or the compositor refused this one): the content is theirs now.
        if (proxy == _source)
        {
            DestroySource();
            return;
        }
        WlDataSource.Destroy(proxy);
    }

    private void DestroySource()
    {
        if (_source != 0) WlDataSource.Destroy(_source);
        _source = 0;
        _owned = null;
        _offers = [];
    }

    /// <summary>The connection is closing: the app's copy goes with it.</summary>
    public void Dispose() => DestroySource();
}
