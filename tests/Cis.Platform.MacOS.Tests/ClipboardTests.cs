using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The clipboard against AppKit itself, on a private pasteboard (never the user's): what AppKit writes, as other apps
/// do, reads as the kinds it is; what the clipboard writes, AppKit reads as other apps will.
/// </summary>
public sealed class ClipboardTests : IDisposable
{
    private readonly nint _pasteboard;
    private readonly MacClipboard _clipboard;

    public ClipboardTests()
    {
        Frameworks.EnsureAppKitLoaded();
        using (AutoreleasePool.Push())
        {
            _pasteboard = ObjCRuntime.objc_retain(Msg.Send(ObjCRuntime.GetClass("NSPasteboard"), Sel.Get("pasteboardWithUniqueName")));
        }
        _clipboard = new MacClipboard(_pasteboard);
    }

    /// <summary>Three opaque pixels of different colors over two rows, and one half covered.</summary>
    private static Bitmap Picture() => Bitmap.FromStraightRgba(2, 2, [255, 0, 0, 255, 0, 128, 255, 255, 10, 200, 30, 255, 255, 255, 255, 128]);

    [Fact]
    public async Task An_empty_clipboard_offers_nothing()
    {
        Assert.Equal(ClipboardFormats.None, _clipboard.Formats);
        Assert.Null(await _clipboard.GetTextAsync());
        Assert.Null(await _clipboard.GetImageAsync());
        Assert.Empty(await _clipboard.GetFilesAsync());
    }

    [Fact]
    public async Task An_image_AppKit_writes_as_TIFF_reads_as_its_pixels()
    {
        using (AutoreleasePool.Push())
        {
            // As AppKit puts an NSImage: TIFF alone.
            var rep = Msg.Send(ObjCRuntime.GetClass("NSBitmapImageRep"), Sel.Get("imageRepWithData:"), NSData.Create(PngEncoder.Encode(Picture())));
            Write(("public.tiff", Msg.Send(rep, Sel.Get("TIFFRepresentation"))));
        }
        Assert.Equal(ClipboardFormats.Image, _clipboard.Formats);
        var image = await _clipboard.GetImageAsync();
        Assert.NotNull(image);
        AssertSamePixels(Picture(), image);
    }

    [Fact]
    public async Task A_WebP_reads_as_its_pixels()
    {
        using (AutoreleasePool.Push())
        {
            // A lossless one of a single pixel.
            Write(("org.webmproject.webp", NSData.Create([
                0x52, 0x49, 0x46, 0x46, 0x1e, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50, 0x56, 0x50, 0x38, 0x4c, 0x11, 0x00, 0x00,
                0x00, 0x2f, 0x00, 0x00, 0x00, 0x10, 0x07, 0x50, 0xe4, 0x2a, 0xd4, 0xa3, 0x80, 0x81, 0x88, 0xe8, 0x7f, 0x00, 0x00])));
        }
        Assert.Equal(ClipboardFormats.Image, _clipboard.Formats);
        var image = await _clipboard.GetImageAsync();
        Assert.Equal((1, 1), (image!.Width, image.Height));
    }

    [Fact]
    public async Task An_image_that_cant_be_read_reads_as_none()
    {
        using (AutoreleasePool.Push())
        {
            Write(("public.png", NSData.Create("\x89PNG\r\n\x1a\nnot really"u8)));
        }
        Assert.Null(await _clipboard.GetImageAsync());
        using (AutoreleasePool.Push())
        {
            Write(("public.tiff", NSData.Create("II*\0broken"u8)));
        }
        Assert.Null(await _clipboard.GetImageAsync());
    }

    /// <summary>
    /// A TIFF of 30000×30000 pixels in 14 MB (every row a few PackBits runs): the system reads its header without
    /// decoding it (4 ms, no memory to speak of), and the clipboard turns it away there, before the 900 MB decode.
    /// </summary>
    [Fact]
    public async Task An_image_larger_than_the_decoders_take_reads_as_none()
    {
        const int Side = 30000;
        var tiff = LargeTiff(Side);
        using (AutoreleasePool.Push())
        {
            var data = NSData.Create(tiff);
            var rep = Msg.Send(ObjCRuntime.GetClass("NSBitmapImageRep"), Sel.Get("imageRepWithData:"), data);
            Assert.Equal((Side, Side), (Msg.Send(rep, Sel.Get("pixelsWide")), Msg.Send(rep, Sel.Get("pixelsHigh"))));
            Write(("public.tiff", data));
        }
        Assert.Equal(ClipboardFormats.Image, _clipboard.Formats);
        Assert.Null(await _clipboard.GetImageAsync());
    }

    /// <summary>A grayscale TIFF of <paramref name="side"/> squared black pixels, each row PackBits runs of up to 128.</summary>
    private static byte[] LargeTiff(int side)
    {
        var row = new List<byte>();
        for (var left = side; left > 0; left -= 128) row.AddRange([(byte)(1 - Math.Min(left, 128)), 0]);
        var strip = Enumerable.Repeat(row, side).SelectMany(bytes => bytes).ToArray();
        (ushort Tag, ushort Type, uint Value)[] entries =
        [
            (256, 4, (uint)side), (257, 4, (uint)side), (258, 3, 8), (259, 3, 32773), (262, 3, 1),
            (273, 4, 0), (277, 3, 1), (278, 4, (uint)side), (279, 4, (uint)strip.Length),
        ];
        var stripOffset = 8 + 2 + (entries.Length * 12) + 4;
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write("II*\0"u8);
        writer.Write(8u);
        writer.Write((ushort)entries.Length);
        foreach (var (tag, type, value) in entries)
        {
            writer.Write(tag);
            writer.Write(type);
            writer.Write(1u);
            writer.Write(tag == 273 ? (uint)stripOffset : value);
        }
        writer.Write(0u);
        writer.Write(strip);
        return output.ToArray();
    }

    [Fact]
    public async Task Files_AppKit_writes_as_URLs_read_in_order_and_the_Finders_other_kinds_are_offered_too()
    {
        var folder = Directory.CreateTempSubdirectory("cis-clipboard-").FullName;
        try
        {
            var first = System.IO.Path.Combine(folder, "a book.epub");
            var second = System.IO.Path.Combine(folder, "notes 中文.txt");
            File.WriteAllText(first, "");
            File.WriteAllText(second, "");
            using (AutoreleasePool.Push())
            {
                var urls = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
                foreach (var path in new[] { first, second })
                {
                    Msg.SendVoid(urls, Sel.Get("addObject:"), Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("fileURLWithPath:"), NSString.Create(path)));
                }
                Msg.Send(_pasteboard, Sel.Get("clearContents"));
                Assert.True(Msg.SendBool(_pasteboard, Sel.Get("writeObjects:"), urls));
            }
            Assert.Equal(ClipboardFormats.Files, _clipboard.Formats);
            Assert.Equal([first, second], (await _clipboard.GetFilesAsync()).Select(file => file.Path));

            // As the Finder copies a file: its URL, its name as text and its icon as an image, in one item.
            using (AutoreleasePool.Push())
            {
                var rep = Msg.Send(ObjCRuntime.GetClass("NSBitmapImageRep"), Sel.Get("imageRepWithData:"), NSData.Create(PngEncoder.Encode(Picture())));
                var url = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("fileURLWithPath:"), NSString.Create(first)), Sel.Get("absoluteString"));
                Write(("public.file-url", url), ("public.utf8-plain-text", NSString.Create("a book.epub")), ("public.tiff", Msg.Send(rep, Sel.Get("TIFFRepresentation"))));
            }
            Assert.Equal(ClipboardFormats.Files | ClipboardFormats.Text | ClipboardFormats.Image, _clipboard.Formats);
            Assert.Equal([first], (await _clipboard.GetFilesAsync()).Select(file => file.Path));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task What_the_clipboard_writes_AppKit_reads_as_text_an_image_and_files()
    {
        var files = new[] { "/tmp/a book.epub", "/tmp/notes 中文.txt" };
        _clipboard.Set(new ClipboardContent { Text = "A picture", Image = Picture(), Files = files });
        Assert.Equal(ClipboardFormats.Text | ClipboardFormats.Image | ClipboardFormats.Files, _clipboard.Formats);
        using (AutoreleasePool.Push())
        {
            Assert.Equal("A picture", NSString.ToManaged(Msg.Send(_pasteboard, Sel.Get("stringForType:"), NSString.Create("public.utf8-plain-text"))));
            var images = Msg.Send(_pasteboard, Sel.Get("readObjectsForClasses:options:"), Array(ObjCRuntime.GetClass("NSImage")), 0);
            Assert.Equal(1, Msg.Send(images, Sel.Get("count")));
            var size = Msg.SendSize(Msg.Send(images, Sel.Get("objectAtIndex:"), 0), Sel.Get("size"));
            Assert.Equal((2.0, 2.0), (size.Width, size.Height));
            // For apps that read TIFF alone, it is there too.
            Assert.NotEqual(0, Msg.Send(_pasteboard, Sel.Get("dataForType:"), NSString.Create("public.tiff")));

            var options = Msg.Send(ObjCRuntime.GetClass("NSDictionary"), Sel.Get("dictionaryWithObject:forKey:"),
                Msg.Send(ObjCRuntime.GetClass("NSNumber"), Sel.Get("numberWithBool:"), 1),
                Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSPasteboardURLReadingFileURLsOnlyKey"));
            var urls = Msg.Send(_pasteboard, Sel.Get("readObjectsForClasses:options:"), Array(ObjCRuntime.GetClass("NSURL")), options);
            var read = new List<string>();
            for (nint i = 0; i < Msg.Send(urls, Sel.Get("count")); i++)
            {
                read.Add(NSString.ToManaged(Msg.Send(Msg.Send(urls, Sel.Get("objectAtIndex:"), i), Sel.Get("path"))));
            }
            Assert.Equal(files, read);
        }
        // And read back, the image is the same pixels (the half-covered one as near as eight bits keep it).
        AssertSamePixels(Picture(), (await _clipboard.GetImageAsync())!);
        // An app that reads the TIFF alone gets them too, the half-covered one as well.
        using (AutoreleasePool.Push())
        {
            Write(("public.tiff", Msg.Send(_pasteboard, Sel.Get("dataForType:"), NSString.Create("public.tiff"))));
        }
        Assert.Equal(ClipboardFormats.Image, _clipboard.Formats);
        AssertSamePixels(Picture(), (await _clipboard.GetImageAsync())!);
        _clipboard.Set(new ClipboardContent { Text = "A picture", Image = Picture(), Files = files });
        Assert.Equal(files, (await _clipboard.GetFilesAsync()).Select(file => file.Path));

        // Text alone replaces all of it.
        _clipboard.SetText("just words");
        Assert.Equal(ClipboardFormats.Text, _clipboard.Formats);
        Assert.Empty(await _clipboard.GetFilesAsync());
    }

    [Fact]
    public async Task Html_rtf_a_link_and_the_apps_own_kinds_go_on_one_item_and_read_back_as_written()
    {
        _clipboard.Set(new ClipboardContent
        {
            Text = "Milk 中文",
            Html = "<p>Milk <b>中文</b></p>",
            Rtf = @"{\rtf1\ansi Milk \'e9}",
            Url = new Uri("https://example.com/milk?a=1"),
            Data = new Dictionary<string, byte[]> { ["com.example.todo.reminder"] = [1, 2, 3] },
        });
        Assert.Equal(ClipboardFormats.Text | ClipboardFormats.Html | ClipboardFormats.Rtf | ClipboardFormats.Url, _clipboard.Formats);
        Assert.Equal("<p>Milk <b>中文</b></p>", await _clipboard.GetHtmlAsync());
        Assert.Equal(@"{\rtf1\ansi Milk \'e9}", await _clipboard.GetRtfAsync());
        Assert.Equal(new Uri("https://example.com/milk?a=1"), await _clipboard.GetUrlAsync());
        Assert.True(_clipboard.HasData("com.example.todo.reminder"));
        Assert.False(_clipboard.HasData("com.example.todo.list"));
        Assert.Equal([1, 2, 3], await _clipboard.GetDataAsync("com.example.todo.reminder"));
        Assert.Throws<ArgumentException>(() => _clipboard.HasData("public.html"));
        using (AutoreleasePool.Push())
        {
            // Other apps read them as AppKit's own types: the HTML as UTF-8, the link as an NSURL.
            Assert.Equal(1, Msg.Send(Msg.Send(_pasteboard, Sel.Get("pasteboardItems")), Sel.Get("count")));
            var urls = Msg.Send(_pasteboard, Sel.Get("readObjectsForClasses:options:"), Array(ObjCRuntime.GetClass("NSURL")), 0);
            Assert.Equal("https://example.com/milk?a=1", NSString.ToManaged(Msg.Send(Msg.Send(urls, Sel.Get("objectAtIndex:"), 0), Sel.Get("absoluteString"))));
        }

        // HTML a browser wrote as UTF-16 with a byte order mark reads as its text.
        using (AutoreleasePool.Push())
        {
            Write(("public.html", NSData.Create([0xFF, 0xFE, .. System.Text.Encoding.Unicode.GetBytes("<i>hé</i>")])));
        }
        Assert.Equal(ClipboardFormats.Html, _clipboard.Formats);
        Assert.Equal("<i>hé</i>", await _clipboard.GetHtmlAsync());
        Assert.Null(await _clipboard.GetUrlAsync());

        // Files are URLs too, but not links; a link that isn't one reads as none.
        _clipboard.Set(new ClipboardContent { Files = ["/tmp/a book.epub"] });
        Assert.Equal(ClipboardFormats.Files, _clipboard.Formats);
        Assert.Null(await _clipboard.GetUrlAsync());
        using (AutoreleasePool.Push())
        {
            Write(("public.url", NSString.Create("not a link")));
        }
        Assert.Null(await _clipboard.GetUrlAsync());
    }

    [Fact]
    public void Content_with_nothing_or_a_relative_path_is_refused_and_leaves_the_clipboard_as_it_was()
    {
        _clipboard.SetText("kept");
        Assert.Throws<ArgumentException>(() => _clipboard.Set(new ClipboardContent()));
        Assert.Throws<ArgumentException>(() => _clipboard.Set(new ClipboardContent { Files = ["book.epub"] }));
        Assert.Equal(ClipboardFormats.Text, _clipboard.Formats);
    }

    private static void AssertSamePixels(Bitmap expected, Bitmap actual)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        var e = expected.Pixels;
        var a = actual.Pixels;
        for (var i = 0; i < e.Length; i++) Assert.True(Math.Abs(e[i] - a[i]) <= (e[(i & ~3) + 3] == 255 ? 0 : 2), $"Byte {i}: {e[i]} expected, {a[i]} read.");
    }

    /// <summary>Puts one item with these types and values (NSData, or NSString for a string type) on the pasteboard.</summary>
    private void Write(params (string Type, nint Value)[] parts)
    {
        var item = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSPasteboardItem"), Sel.Get("alloc")), Sel.Get("init"));
        foreach (var (type, value) in parts)
        {
            var isString = Msg.SendBool(value, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSString"));
            Assert.True(Msg.SendBool(item, Sel.Get(isString ? "setString:forType:" : "setData:forType:"), value, NSString.Create(type)));
        }
        var items = Array(item);
        ObjCRuntime.objc_release(item);
        Msg.Send(_pasteboard, Sel.Get("clearContents"));
        Assert.True(Msg.SendBool(_pasteboard, Sel.Get("writeObjects:"), items));
    }

    private static nint Array(nint value) => Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObject:"), value);

    public void Dispose()
    {
        _clipboard.Dispose();
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(_pasteboard, Sel.Get("releaseGlobally"));
        ObjCRuntime.objc_release(_pasteboard);
    }
}
