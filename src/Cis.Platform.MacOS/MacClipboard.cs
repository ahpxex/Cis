using System.IO.Compression;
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
/// Images: PNG and JPEG are decoded by Cis's own decoders. Other bitmap formats the system reads (TIFF, which AppKit
/// writes for an <c>NSImage</c>, HEIC and the rest) are turned into PNG by <c>NSBitmapImageRep</c> first, off the UI
/// thread. An image put on the pasteboard is offered as PNG and as TIFF, which older apps read alone.
/// </para>
/// <para>
/// Files are the items' file URLs (<c>public.file-url</c>), file reference URLs resolved to paths, so several copied
/// files read as several items, as AppKit writes them (<c>writeObjects:</c> with <c>NSURL</c>s).
/// </para>
/// </remarks>
internal sealed class MacClipboard : IClipboard, IDisposable
{
    private const string PngType = "public.png";
    private const string JpegType = "public.jpeg";
    private const string TiffType = "public.tiff";
    private const string TextType = "public.utf8-plain-text";
    internal const string FileUrlType = "public.file-url";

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

    public ClipboardFormats Formats
    {
        get
        {
            using var pool = AutoreleasePool.Push();
            var formats = ClipboardFormats.None;
            if (CanRead(Types(TextType))) formats |= ClipboardFormats.Text;
            if (CanRead(BitmapTypes())) formats |= ClipboardFormats.Image;
            if (CanRead(Types(FileUrlType))) formats |= ClipboardFormats.Files;
            return formats;
        }
    }

    /// <inheritdoc/>
    /// <remarks>The pasteboard server answers synchronously and quickly, so the task is already complete.</remarks>
    public Task<string?> GetTextAsync()
    {
        using var pool = AutoreleasePool.Push();
        var text = Msg.Send(_pasteboard, Sel.Get("stringForType:"), NSString.Create(TextType));
        return Task.FromResult(text == 0 ? null : NSString.ToManaged(text));
    }

    public Task<Bitmap?> GetImageAsync()
    {
        // The bytes are read here, on the UI thread; turning them into a bitmap, which can take a while for a large
        // screenshot, is done on another.
        byte[] data;
        bool ours;
        using (AutoreleasePool.Push())
        {
            var type = Msg.Send(_pasteboard, Sel.Get("availableTypeFromArray:"), Types(PngType, JpegType));
            ours = type != 0;
            if (type == 0) type = Msg.Send(_pasteboard, Sel.Get("availableTypeFromArray:"), BitmapTypes());
            if (type == 0) return Task.FromResult<Bitmap?>(null);
            var bytes = Msg.Send(_pasteboard, Sel.Get("dataForType:"), type);
            if (bytes == 0 || Msg.Send(bytes, Sel.Get("length")) > MaxImageBytes) return Task.FromResult<Bitmap?>(null);
            data = NSData.ToArray(bytes);
        }
        if (data.Length == 0) return Task.FromResult<Bitmap?>(null);
        return Task.Run(() => Decode(data, ours));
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
        var items = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        var first = NewItem(items);
        if (content.Text is { } text) SetString(first, text, TextType);
        if (content.Image is { } image)
        {
            SetData(first, NSData.Create(PngEncoder.Encode(image, CompressionLevel.Fastest)), PngType);
            SetData(first, Images.CreateTiff(image), TiffType);
        }
        // A file to an item, as AppKit writes NSURLs; the first shares the item with the text and the image.
        for (var i = 0; i < content.Files.Count; i++)
        {
            var url = Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("fileURLWithPath:"), NSString.Create(content.Files[i]));
            SetString(i == 0 ? first : NewItem(items), NSString.ToManaged(Msg.Send(url, Sel.Get("absoluteString"))), FileUrlType);
        }
        Msg.Send(_pasteboard, Sel.Get("clearContents"));
        if (!Msg.SendBool(_pasteboard, Sel.Get("writeObjects:"), items))
            throw new InvalidOperationException("The pasteboard refused the content.");
    }

    /// <summary>A new pasteboard item, added to <paramref name="items"/> (which keeps it).</summary>
    private static nint NewItem(nint items)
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

    private static void SetData(nint item, nint data, string type)
    {
        if (!Msg.SendBool(item, Sel.Get("setData:forType:"), data, NSString.Create(type)))
            throw new InvalidOperationException($"The pasteboard item refused the {type}.");
    }

    /// <summary>Whether an item has data of one of <paramref name="types"/> (an <c>NSArray</c>), from its types alone.</summary>
    private bool CanRead(nint types) => Msg.SendBool(_pasteboard, Sel.Get("canReadItemWithDataConformingToTypes:"), types);

    /// <summary>The bitmap formats the system reads, as type identifiers (TIFF, PNG, JPEG, HEIC, …).</summary>
    private static nint BitmapTypes() => Msg.Send(ObjCRuntime.GetClass("NSBitmapImageRep"), Sel.Get("imageTypes"));

    /// <summary>An autoreleased <c>NSArray</c> of type identifiers.</summary>
    private static nint Types(params ReadOnlySpan<string> types)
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
