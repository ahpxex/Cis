using System.Text;
using Cis.Graphics;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// What another client (or the app itself) offers to be read: the clipboard's content, the primary selection's, or a
/// drag's. It lists the MIME types it has, and the content of each is read on request, through a pipe the offerer
/// writes (<see cref="ReadAsync"/>); the kinds of content read as the clipboard's are read here, the same for each.
/// </summary>
/// <remarks>
/// The offerer is another client, untrusted: each kind is read up to <see cref="ClipboardContent.MaxReadBytes"/>, and
/// one it sends more of, or stalls on, reads as absent.
/// </remarks>
internal abstract class WaylandOffer(WaylandConnection wayland, nint proxy)
{
    private readonly List<string> _types = [];

    /// <summary>The offer's proxy; 0 once destroyed.</summary>
    public nint Proxy { get; private set; } = proxy;

    /// <summary>The MIME types offered, in the offerer's order (its preferred first).</summary>
    public IReadOnlyList<string> Types => _types;

    /// <summary>The offerer has <paramref name="mimeType"/> (its <c>offer</c> event).</summary>
    protected void Offered(string? mimeType)
    {
        if (mimeType is { Length: > 0 } && !_types.Contains(mimeType)) _types.Add(mimeType);
    }

    /// <summary>Whether <paramref name="type"/> is offered.</summary>
    public bool Has(string type) => _types.Contains(type);

    /// <summary>The standard kinds of content the types offered hold.</summary>
    public ClipboardFormats Formats => ClipboardTypes.FormatsOf(_types);

    /// <summary>Asks the offerer to write the content of <paramref name="type"/> to <paramref name="fd"/>.</summary>
    protected abstract void Receive(nint proxy, string type, int fd);

    /// <summary>Destroys the offer's proxy.</summary>
    protected abstract void DestroyProxy(nint proxy);

    /// <summary>
    /// Reads the content of <paramref name="type"/>: null when it isn't offered, the offer is gone, or the offerer
    /// sends more than <see cref="ClipboardContent.MaxReadBytes"/> or stalls.
    /// </summary>
    public Task<byte[]?> ReadAsync(string type)
    {
        if (Proxy == 0 || !Has(type) || !WaylandTransfer.Pipe(out var readEnd, out var writeEnd)) return Task.FromResult<byte[]?>(null);
        Receive(Proxy, type, writeEnd);
        // The request carries the write end, which the compositor passes on: this side's copy closes now, so the read
        // ends when the offerer closes its own.
        _ = Libc.close(writeEnd);
        _ = WaylandClient.wl_display_flush(wayland.Display);
        return WaylandTransfer.ReadAsync(readEnd, ClipboardContent.MaxReadBytes);
    }

    /// <summary>The text offered, in the most faithful of the text types offered; null for none.</summary>
    public async Task<string?> ReadTextAsync()
    {
        foreach (var type in ClipboardTypes.TextTypes)
        {
            if (Has(type)) return await ReadTextAsync(type);
        }
        // A text type with another character set: read as the bytes say.
        foreach (var type in _types)
        {
            if (type.StartsWith("text/plain", StringComparison.OrdinalIgnoreCase)) return await ReadTextAsync(type);
        }
        return null;
    }

    /// <summary>The image offered (PNG, else JPEG), decoded off the UI thread; null for none or one that doesn't decode.</summary>
    public async Task<Bitmap?> ReadImageAsync()
    {
        foreach (var type in (ReadOnlySpan<string>)[ClipboardTypes.Png, ClipboardTypes.Jpeg])
        {
            if (!Has(type)) continue;
            if (await ReadAsync(type) is not { } bytes) return null;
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

    /// <summary>The local paths of the files offered (a URI list's <c>file://</c> URIs); empty for none.</summary>
    public async Task<List<string>> ReadFilesAsync() =>
        Has(ClipboardTypes.UriList) && await ReadTextAsync(ClipboardTypes.UriList) is { } list ? ClipboardTypes.FilesOf(list) : [];

    public async Task<string?> ReadHtmlAsync() => Has(ClipboardTypes.Html) ? await ReadTextAsync(ClipboardTypes.Html) : null;

    /// <summary>Rich text, as RTF's 7-bit characters; null for none.</summary>
    public async Task<string?> ReadRtfAsync()
    {
        var type = Has(ClipboardTypes.Rtf) ? ClipboardTypes.Rtf : Has(ClipboardTypes.ApplicationRtf) ? ClipboardTypes.ApplicationRtf : null;
        return type is null || await ReadAsync(type) is not { } bytes ? null : Encoding.Latin1.GetString(bytes);
    }

    /// <summary>The URL offered that isn't a file's: Firefox's with its title, else the first such in a URI list; null for none.</summary>
    public async Task<Uri?> ReadUrlAsync()
    {
        if (Has(ClipboardTypes.MozUrl) && await ReadTextAsync(ClipboardTypes.MozUrl) is { } moz && ClipboardTypes.LinkOf(moz) is { } url) return url;
        return Has(ClipboardTypes.UriList) && await ReadTextAsync(ClipboardTypes.UriList) is { } list ? ClipboardTypes.LinkIn(list) : null;
    }

    /// <summary>The bytes of the app's own kind of data <paramref name="type"/>; null for none.</summary>
    public Task<byte[]?> ReadDataAsync(string type) => ReadAsync(ClipboardTypes.OfData(type));

    /// <summary>
    /// Everything offered, each kind read as its own getter reads it (a URI list once, for both its files and its
    /// link), and of the app's own kinds those in <paramref name="dataTypes"/>: what a drop hands over.
    /// </summary>
    public async Task<ClipboardContent> ReadContentAsync(IReadOnlyList<string> dataTypes)
    {
        var formats = Formats;
        var text = (formats & ClipboardFormats.Text) != 0 ? ReadTextAsync() : Task.FromResult<string?>(null);
        var image = (formats & ClipboardFormats.Image) != 0 ? ReadImageAsync() : Task.FromResult<Bitmap?>(null);
        var html = (formats & ClipboardFormats.Html) != 0 ? ReadHtmlAsync() : Task.FromResult<string?>(null);
        var rtf = (formats & ClipboardFormats.Rtf) != 0 ? ReadRtfAsync() : Task.FromResult<string?>(null);
        var list = Has(ClipboardTypes.UriList) ? ReadTextAsync(ClipboardTypes.UriList) : Task.FromResult<string?>(null);
        var moz = Has(ClipboardTypes.MozUrl) ? ReadTextAsync(ClipboardTypes.MozUrl) : Task.FromResult<string?>(null);
        var data = new (string Type, Task<byte[]?> Bytes)[dataTypes.Count];
        for (var i = 0; i < data.Length; i++) data[i] = (dataTypes[i], ReadDataAsync(dataTypes[i]));

        var uris = await list;
        var url = await moz is { } mozUrl ? ClipboardTypes.LinkOf(mozUrl) : null;
        url ??= uris is null ? null : ClipboardTypes.LinkIn(uris);
        var bytes = new Dictionary<string, byte[]>();
        foreach (var (type, read) in data)
        {
            // Data holds at least one byte (ClipboardContent.Data): an empty one is none.
            if (await read is { Length: > 0 } each) bytes[type] = each;
        }
        return new ClipboardContent
        {
            Text = await text,
            Image = await image,
            Html = await html,
            Rtf = await rtf,
            Files = uris is null ? [] : ClipboardTypes.FilesOf(uris),
            Url = url,
            Data = bytes,
        };
    }

    private async Task<string?> ReadTextAsync(string type) => await ReadAsync(type) is { } bytes ? ClipboardTypes.Decode(bytes, type) : null;

    /// <summary>Destroys the offer; nothing more is read from it.</summary>
    public void Destroy()
    {
        if (Proxy == 0) return;
        DestroyProxy(Proxy);
        Proxy = 0;
    }
}
