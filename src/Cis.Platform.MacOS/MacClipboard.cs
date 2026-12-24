using System.Text;
using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>The clipboard as an <c>NSPasteboard</c>: the general pasteboard, or a private one in tests.</summary>
/// <remarks>
/// <para>
/// What is there is told from its types alone (<c>canReadItemWithDataConformingToTypes:</c>), never by reading data,
/// so <see cref="Formats"/> can be asked whenever a Paste command's state is worked out.
/// </para>
/// <para>
/// Images: PNG, JPEG, WebP, GIF and BMP are decoded by Cis's own decoders. Other bitmap formats the system reads (TIFF, which AppKit
/// writes for an <c>NSImage</c>, HEIC and the rest) are turned into PNG by <c>NSBitmapImageRep</c> first, off the UI
/// thread. An image put on the pasteboard is offered as PNG and as TIFF, which older apps read alone, both promised and
/// encoded on other threads (<see cref="MacPromisedImage"/>), so a large one doesn't hold the UI thread.
/// </para>
/// <para>
/// Files are the items' file URLs (<c>public.file-url</c>), file reference URLs resolved to paths, so several copied
/// files read as several items, as AppKit writes them (<c>writeObjects:</c> with <c>NSURL</c>s).
/// </para>
/// <para>
/// HTML (<c>public.html</c>) is read as UTF-8 unless a byte order mark says UTF-16, as browsers write it, and written as
/// UTF-8. RTF (<c>public.rtf</c>) is 8-bit text whose other characters are escapes, so each byte reads as one
/// character (Latin-1) and is written back so. A link is <c>public.url</c>, read only where the pasteboard has no file
/// URL (which also conforms to it). The app's own kinds are their type identifiers, as given. What another app put is
/// handed over as it is, never parsed here; each kind read is at most <see cref="ClipboardContent.MaxReadBytes"/>,
/// and a larger one reads as absent.
/// </para>
/// <para>
/// The readers take any pasteboard, so a drag's (<see cref="MacDragging"/>) is read the same way.
/// </para>
/// </remarks>
internal sealed class MacClipboard : IClipboard, IDisposable
{
    private const string PngType = MacPromisedImage.PngType;
    private const string JpegType = "public.jpeg";
    private const string WebPType = "org.webmproject.webp";
    private const string GifType = "com.compuserve.gif";
    private const string BmpType = "com.microsoft.bmp";
    private const string TextType = "public.utf8-plain-text";
    internal const string FileUrlType = "public.file-url";
    internal const string HtmlType = "public.html";
    internal const string RtfType = "public.rtf";
    internal const string UrlType = "public.url";

    /// <summary>
    /// The most image data read: eight bytes to each pixel the decoders take, sixteen-bit RGBA uncompressed, which no
    /// encoding of an image they take needs more than.
    /// </summary>
    private const long MaxImageBytes = 8L * ImageDecoder.DefaultMaxPixels;

    // NSBitmapImageFileType.png.
    private const nint PngFileType = 4;

    private nint _pasteboard;

    /// <param name="pasteboard">An <c>NSPasteboard</c>; retained.</param>
    public MacClipboard(nint pasteboard) => _pasteboard = ObjCRuntime.objc_retain(pasteboard);

    public static MacClipboard General()
    {
        Frameworks.EnsureAppKitLoaded();
        return new MacClipboard(Msg.Send(ObjCRuntime.GetClass("NSPasteboard"), Sel.Get("generalPasteboard")));
    }

    public ClipboardFormats Formats => FormatsOn(_pasteboard);

    /// <summary>The standard kinds on <paramref name="pasteboard"/>, from its types alone.</summary>
    internal static ClipboardFormats FormatsOn(nint pasteboard)
    {
        using var pool = AutoreleasePool.Push();
        var formats = ClipboardFormats.None;
        if (CanRead(pasteboard, Types(TextType))) formats |= ClipboardFormats.Text;
        if (CanRead(pasteboard, BitmapTypes())) formats |= ClipboardFormats.Image;
        var files = CanRead(pasteboard, Types(FileUrlType));
        if (files) formats |= ClipboardFormats.Files;
        // A file URL is a URL too: a link is one only where no file is.
        if (!files && CanRead(pasteboard, Types(UrlType))) formats |= ClipboardFormats.Url;
        if (Has(pasteboard, HtmlType)) formats |= ClipboardFormats.Html;
        if (Has(pasteboard, RtfType)) formats |= ClipboardFormats.Rtf;
        return formats;
    }

    /// <inheritdoc/>
    /// <remarks>The pasteboard server answers synchronously and quickly, so the task is already complete.</remarks>
    public Task<string?> GetTextAsync() => Task.FromResult(TextOn(_pasteboard));

    internal static string? TextOn(nint pasteboard)
    {
        // As a string, which the pasteboard converts from the other plain-text types an older app may have put.
        using var pool = AutoreleasePool.Push();
        var text = Msg.Send(pasteboard, Sel.Get("stringForType:"), NSString.Create(TextType));
        return text == 0 || Msg.Send(text, Sel.Get("length")) > ClipboardContent.MaxReadBytes / 2 ? null : NSString.ToManaged(text);
    }

    public Task<string?> GetHtmlAsync() => Task.FromResult(HtmlOn(_pasteboard));

    internal static string? HtmlOn(nint pasteboard)
    {
        if (DataOn(pasteboard, HtmlType) is not { } bytes) return null;
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    public Task<string?> GetRtfAsync() => Task.FromResult(RtfOn(_pasteboard));

    internal static string? RtfOn(nint pasteboard) => DataOn(pasteboard, RtfType) is { } bytes ? Encoding.Latin1.GetString(bytes) : null;

    public Task<Uri?> GetUrlAsync() => Task.FromResult(UrlOn(_pasteboard));

    /// <summary>The link on <paramref name="pasteboard"/>: an absolute URL that isn't a file's, or null.</summary>
    internal static Uri? UrlOn(nint pasteboard)
    {
        if (FormatsOn(pasteboard).HasFlag(ClipboardFormats.Files)) return null;
        if (DataOn(pasteboard, UrlType) is not { } bytes) return null;
        return Uri.TryCreate(Encoding.UTF8.GetString(bytes).Trim(), UriKind.Absolute, out var url) && !url.IsFile ? url : null;
    }

    public bool HasData(string type)
    {
        ThrowIfNotDataType(type);
        return Has(_pasteboard, type);
    }

    public Task<byte[]?> GetDataAsync(string type)
    {
        ThrowIfNotDataType(type);
        return Task.FromResult(DataOn(_pasteboard, type));
    }

    internal static void ThrowIfNotDataType(string type)
    {
        if (!ClipboardContent.IsDataType(type)) throw new ArgumentException($"'{type}' isn't an app's own type of data (reverse-DNS, as com.example.app.kind).", nameof(type));
    }

    /// <summary>
    /// The bytes of <paramref name="type"/> on <paramref name="pasteboard"/> (the first item that has it), or null when
    /// none has, or they are more than <see cref="ClipboardContent.MaxReadBytes"/>.
    /// </summary>
    internal static byte[]? DataOn(nint pasteboard, string type)
    {
        using var pool = AutoreleasePool.Push();
        var data = Msg.Send(pasteboard, Sel.Get("dataForType:"), NSString.Create(type));
        if (data == 0 || Msg.Send(data, Sel.Get("length")) > ClipboardContent.MaxReadBytes) return null;
        return NSData.ToArray(data);
    }

    /// <summary>Whether an item on <paramref name="pasteboard"/> has data of exactly <paramref name="type"/>.</summary>
    internal static bool Has(nint pasteboard, string type)
    {
        using var pool = AutoreleasePool.Push();
        return Msg.Send(pasteboard, Sel.Get("availableTypeFromArray:"), Types(type)) != 0;
    }

    /// <summary>
    /// The app's own kinds on <paramref name="pasteboard"/>, as <see cref="ClipboardContent.IsDataType"/> tells them,
    /// for which <paramref name="include"/> says yes; in the order the pasteboard lists them.
    /// </summary>
    internal static string[] DataTypesOn(nint pasteboard, Func<string, bool> include)
    {
        using var pool = AutoreleasePool.Push();
        var types = Msg.Send(pasteboard, Sel.Get("types"));
        var count = types == 0 ? 0 : Msg.Send(types, Sel.Get("count"));
        var found = new List<string>();
        for (nint i = 0; i < count; i++)
        {
            var type = NSString.ToManaged(Msg.Send(types, Sel.Get("objectAtIndex:"), i));
            if (ClipboardContent.IsDataType(type) && include(type!) && !found.Contains(type!)) found.Add(type!);
        }
        return [.. found];
    }

    /// <summary>
    /// All <paramref name="pasteboard"/> holds, read at once (its image decoded here too): the standard kinds, and of the
    /// app's own those in <paramref name="dataTypes"/>. For a drop, whose pasteboard is the next drag's soon after.
    /// </summary>
    internal static ClipboardContent ContentOn(nint pasteboard, IReadOnlyList<string> dataTypes)
    {
        var formats = FormatsOn(pasteboard);
        var data = new Dictionary<string, byte[]>(dataTypes.Count);
        foreach (var type in dataTypes)
        {
            if (DataOn(pasteboard, type) is { } bytes) data[type] = bytes;
        }
        return new ClipboardContent
        {
            Text = formats.HasFlag(ClipboardFormats.Text) ? TextOn(pasteboard) : null,
            Image = formats.HasFlag(ClipboardFormats.Image) && ImageDataOn(pasteboard) is var (image, ours) ? Decode(image, ours) : null,
            Files = formats.HasFlag(ClipboardFormats.Files) ? [.. FilesOn(pasteboard).Select(file => file.Path!)] : [],
            Html = formats.HasFlag(ClipboardFormats.Html) ? HtmlOn(pasteboard) : null,
            Rtf = formats.HasFlag(ClipboardFormats.Rtf) ? RtfOn(pasteboard) : null,
            Url = formats.HasFlag(ClipboardFormats.Url) ? UrlOn(pasteboard) : null,
            Data = data,
        };
    }

    public Task<Bitmap?> GetImageAsync()
    {
        // The bytes are read here, on the UI thread; turning them into a bitmap, which can take a while for a large
        // screenshot, is done on another.
        if (ImageDataOn(_pasteboard) is not var (data, ours)) return Task.FromResult<Bitmap?>(null);
        return Task.Run(() => Decode(data, ours));
    }

    /// <summary>The image's bytes on <paramref name="pasteboard"/>, and whether Cis's own decoders read them.</summary>
    private static (byte[] Data, bool Ours)? ImageDataOn(nint pasteboard)
    {
        using var pool = AutoreleasePool.Push();
        var type = Msg.Send(pasteboard, Sel.Get("availableTypeFromArray:"), Types(PngType, JpegType, WebPType, GifType, BmpType));
        var ours = type != 0;
        if (type == 0) type = Msg.Send(pasteboard, Sel.Get("availableTypeFromArray:"), BitmapTypes());
        if (type == 0) return null;
        var bytes = Msg.Send(pasteboard, Sel.Get("dataForType:"), type);
        if (bytes == 0 || Msg.Send(bytes, Sel.Get("length")) > MaxImageBytes) return null;
        var data = NSData.ToArray(bytes);
        return data.Length == 0 ? null : (data, ours);
    }

    /// <summary>
    /// The image in <paramref name="data"/>: decoded by Cis's own decoders when <paramref name="ours"/>, otherwise turned
    /// into PNG by the system first. Null when it can't be read.
    /// </summary>
    internal static Bitmap? Decode(byte[] data, bool ours)
    {
        if (!ours)
        {
            using var pool = AutoreleasePool.Push();
            var rep = Msg.Send(ObjCRuntime.GetClass("NSBitmapImageRep"), Sel.Get("imageRepWithData:"), NSData.Create(data));
            if (rep == 0) return null;
            // The system reads the header first and decodes when asked for pixels: an image larger than the decoders
            // take is turned away before it is decoded.
            long width = Msg.Send(rep, Sel.Get("pixelsWide")), height = Msg.Send(rep, Sel.Get("pixelsHigh"));
            if (width <= 0 || height <= 0 || width * height > ImageDecoder.DefaultMaxPixels) return null;
            var png = Msg.Send(rep, Sel.Get("representationUsingType:properties:"), PngFileType,
                Msg.Send(ObjCRuntime.GetClass("NSDictionary"), Sel.Get("dictionary")));
            data = NSData.ToArray(png);
            if (data.Length == 0) return null;
        }
        return ImageDecoder.TryDecode(data, out var bitmap) ? bitmap : null;
    }

    public Task<IReadOnlyList<PickedFile>> GetFilesAsync() => Task.FromResult(FilesOn(_pasteboard));

    /// <summary>
    /// The files on <paramref name="pasteboard"/>: each item's file URL, in order (a file reference URL, as the Finder
    /// may write, resolved to the file's path). Read at once; a drag's pasteboard is the next drag's soon after.
    /// </summary>
    internal static IReadOnlyList<PickedFile> FilesOn(nint pasteboard)
    {
        using var pool = AutoreleasePool.Push();
        var files = new List<PickedFile>();
        var items = Msg.Send(pasteboard, Sel.Get("pasteboardItems"));
        var count = items == 0 ? 0 : Msg.Send(items, Sel.Get("count"));
        var fileUrlType = NSString.Create(FileUrlType);
        for (nint i = 0; i < count; i++)
        {
            var text = Msg.Send(Msg.Send(items, Sel.Get("objectAtIndex:"), i), Sel.Get("stringForType:"), fileUrlType);
            if (text == 0) continue;
            var url = Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("URLWithString:"), text);
            if (url != 0 && Msg.SendBool(url, Sel.Get("isFileURL"))) url = Msg.Send(url, Sel.Get("filePathURL"));
            if (MacFilePanel.PathOf(url) is { } path) files.Add(new PickedFile(path));
        }
        return files;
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
        using var pool = AutoreleasePool.Push();
        // Everything is made before the pasteboard is cleared, so a failure leaves what was there.
        var items = Items(content, out var image);
        Msg.Send(_pasteboard, Sel.Get("clearContents"));
        if (!Msg.SendBool(_pasteboard, Sel.Get("writeObjects:"), items))
        {
            image?.Abandon();
            throw new InvalidOperationException("The pasteboard refused the content.");
        }
    }

    /// <summary>
    /// <paramref name="content"/> as pasteboard items, an autoreleased <c>NSMutableArray</c> of <c>NSPasteboardItem</c>s:
    /// the first has every kind but files after the first, each of which has an item of its own, as AppKit writes
    /// <c>NSURL</c>s.
    /// </summary>
    /// <param name="content">What to write.</param>
    /// <param name="image">
    /// The image's promise (<see cref="MacPromisedImage"/>), if it has one: the pasteboard ends it once the items are
    /// written; the caller abandons it if they never are.
    /// </param>
    internal static nint Items(ClipboardContent content, out MacPromisedImage? image)
    {
        var items = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        var first = NewItem(items);
        image = null;
        try
        {
            if (content.Text is { } text) SetString(first, text, TextType);
            // Promised, encoded on other threads: a large image would hold the UI thread for tens of milliseconds.
            if (content.Image is { } bitmap) image = MacPromisedImage.Promise(first, bitmap);
            AddKinds(items, first, content);
        }
        catch
        {
            image?.Abandon();
            image = null;
            throw;
        }
        return items;
    }

    private static void AddKinds(nint items, nint first, ClipboardContent content)
    {
        if (content.Html is { } html) SetData(first, NSData.Create(Encoding.UTF8.GetBytes(html)), HtmlType);
        if (content.Rtf is { } rtf) SetData(first, NSData.Create(Encoding.Latin1.GetBytes(rtf)), RtfType);
        if (content.Url is { } url) SetString(first, url.AbsoluteUri, UrlType);
        foreach (var (type, bytes) in content.Data) SetData(first, NSData.Create(bytes), type);
        for (var i = 0; i < content.Files.Count; i++)
        {
            var file = Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("fileURLWithPath:"), NSString.Create(content.Files[i]));
            SetString(i == 0 ? first : NewItem(items), NSString.ToManaged(Msg.Send(file, Sel.Get("absoluteString"))), FileUrlType);
        }
    }

    /// <summary>A new pasteboard item, added to <paramref name="items"/> (which keeps it).</summary>
    internal static nint NewItem(nint items)
    {
        var item = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSPasteboardItem"), Sel.Get("alloc")), Sel.Get("init"));
        Msg.SendVoid(items, Sel.Get("addObject:"), item);
        ObjCRuntime.objc_release(item);
        return item;
    }

    private static void SetString(nint item, string value, string type)
    {
        if (!Msg.SendBool(item, Sel.Get("setString:forType:"), NSString.Create(value), NSString.Create(type)))
            throw new InvalidOperationException($"The pasteboard item refused the {type}.");
    }

    internal static void SetData(nint item, nint data, string type)
    {
        if (!Msg.SendBool(item, Sel.Get("setData:forType:"), data, NSString.Create(type)))
            throw new InvalidOperationException($"The pasteboard item refused the {type}.");
    }

    /// <summary>Whether an item has data of one of <paramref name="types"/> (an <c>NSArray</c>), from its types alone.</summary>
    private static bool CanRead(nint pasteboard, nint types) => Msg.SendBool(pasteboard, Sel.Get("canReadItemWithDataConformingToTypes:"), types);

    /// <summary>The bitmap formats the system reads, as type identifiers (TIFF, PNG, JPEG, HEIC, …).</summary>
    internal static nint BitmapTypes() => Msg.Send(ObjCRuntime.GetClass("NSBitmapImageRep"), Sel.Get("imageTypes"));

    /// <summary>An autoreleased <c>NSArray</c> of type identifiers.</summary>
    internal static nint Types(params ReadOnlySpan<string> types)
    {
        var array = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        foreach (var type in types) Msg.SendVoid(array, Sel.Get("addObject:"), NSString.Create(type));
        return array;
    }

    public void Dispose()
    {
        if (_pasteboard != 0) ObjCRuntime.objc_release(_pasteboard);
        _pasteboard = 0;
    }
}
