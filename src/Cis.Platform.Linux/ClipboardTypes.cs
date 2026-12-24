using System.Text;
using Cis.Graphics;

namespace Cis.Platform.Linux;

/// <summary>
/// The MIME types the kinds of clipboard content travel as between Wayland clients, as GTK, Qt and the browsers offer
/// and read them, and how their bytes are written and read.
/// </summary>
internal static class ClipboardTypes
{
    public const string Utf8Text = "text/plain;charset=utf-8";
    public const string PlainText = "text/plain";
    // X11's names, which clients bridged through Xwayland and older toolkits still offer and read.
    public const string Utf8String = "UTF8_STRING";
    public const string X11Text = "TEXT";
    public const string X11String = "STRING";
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string WebP = "image/webp";
    public const string Gif = "image/gif";
    public const string Bmp = "image/bmp";
    public const string UriList = "text/uri-list";
    // GNOME's file managers read and write copied files as this: "copy" then a URI a line.
    public const string GnomeCopiedFiles = "x-special/gnome-copied-files";
    public const string Html = "text/html";
    public const string Rtf = "text/rtf";
    public const string ApplicationRtf = "application/rtf";
    // Firefox's URL with its title, in UTF-16: "url\ntitle".
    public const string MozUrl = "text/x-moz-url";

    /// <summary>The MIME type an app's own kind of data (<see cref="ClipboardContent.IsDataType"/>) travels as.</summary>
    public static string OfData(string type) => DataPrefix + type;

    private const string DataPrefix = "application/x-";

    /// <summary>The app's own kind of data a MIME type is (<see cref="OfData"/>), or null when it is none.</summary>
    public static string? DataTypeOf(string mimeType) =>
        mimeType.StartsWith(DataPrefix, StringComparison.Ordinal) && mimeType[DataPrefix.Length..] is var type && ClipboardContent.IsDataType(type) ? type : null;

    /// <summary>The text types, the most faithful first.</summary>
    public static readonly string[] TextTypes = [Utf8Text, Utf8String, PlainText, X11Text, X11String];

    /// <summary>The image types read, the most faithful first (a browser offers a WebP as it is, and as a PNG).</summary>
    public static readonly string[] ImageTypes = [Png, WebP, Bmp, Jpeg, Gif];

    /// <summary>The kinds of content the types offered hold.</summary>
    public static ClipboardFormats FormatsOf(IReadOnlyList<string> types)
    {
        var formats = ClipboardFormats.None;
        foreach (var type in types)
        {
            formats |= type switch
            {
                Utf8Text or PlainText or Utf8String or X11Text or X11String => ClipboardFormats.Text,
                Png or Jpeg or WebP or Gif or Bmp => ClipboardFormats.Image,
                GnomeCopiedFiles => ClipboardFormats.Files,
                Html => ClipboardFormats.Html,
                Rtf or ApplicationRtf => ClipboardFormats.Rtf,
                MozUrl => ClipboardFormats.Url,
                _ when type.StartsWith("text/plain", StringComparison.OrdinalIgnoreCase) => ClipboardFormats.Text,
                _ => ClipboardFormats.None,
            };
        }
        // A URI list holds files or links: which, only its content says. Both are offered as possible.
        if (types.Contains(UriList)) formats |= ClipboardFormats.Files | ClipboardFormats.Url;
        return formats;
    }

    /// <summary>
    /// The types <paramref name="content"/> is offered as, each with its bytes, made on the first request (off the UI
    /// thread) and kept for the next.
    /// </summary>
    public static List<(string Type, Lazy<byte[]?> Bytes)> Offers(ClipboardContent content)
    {
        var offers = new List<(string, Lazy<byte[]?>)>();
        if (content.Files.Count > 0)
        {
            var uris = content.Files.Select(path => new Uri(path).AbsoluteUri).ToArray();
            offers.Add((UriList, new Lazy<byte[]?>(() => Encoding.UTF8.GetBytes(string.Join("\r\n", uris) + "\r\n"))));
            offers.Add((GnomeCopiedFiles, new Lazy<byte[]?>(() => Encoding.UTF8.GetBytes("copy\n" + string.Join("\n", uris)))));
        }
        else if (content.Url is { } url)
        {
            offers.Add((UriList, new Lazy<byte[]?>(() => Encoding.UTF8.GetBytes(url.AbsoluteUri + "\r\n"))));
        }
        if (content.Url is { } link) offers.Add((MozUrl, new Lazy<byte[]?>(() => Encoding.Unicode.GetBytes(link.AbsoluteUri + "\n" + (content.Text ?? link.AbsoluteUri)))));
        if (content.Image is { } image) offers.Add((Png, new Lazy<byte[]?>(() => PngEncoder.Encode(image))));
        if (content.Html is { } html) offers.Add((Html, new Lazy<byte[]?>(() => Encoding.UTF8.GetBytes(html))));
        if (content.Rtf is { } rtf)
        {
            var ascii = new Lazy<byte[]?>(() => Encoding.ASCII.GetBytes(rtf));
            offers.Add((Rtf, ascii));
            offers.Add((ApplicationRtf, ascii));
        }
        if (content.Text is { } text)
        {
            var utf8 = new Lazy<byte[]?>(() => Encoding.UTF8.GetBytes(text));
            foreach (var type in TextTypes) offers.Add((type, utf8));
        }
        foreach (var (type, data) in content.Data) offers.Add((OfData(type), new Lazy<byte[]?>(data)));
        return offers;
    }

    /// <summary>
    /// Text as another client wrote it: UTF-16 where it starts with a byte order mark (as Firefox writes HTML), else
    /// UTF-8 (a byte order mark skipped); X11's <c>STRING</c> is Latin-1, and Firefox's URL type UTF-16 (little-endian
    /// without a mark, as it and the app write it).
    /// </summary>
    public static string Decode(byte[] bytes, string type)
    {
        if (type == X11String) return Encoding.Latin1.GetString(bytes);
        if (bytes is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes is [0xEF, 0xBB, 0xBF, ..]) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (type == MozUrl) return Encoding.Unicode.GetString(bytes);
        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>The link of Firefox's URL type (<c>url\ntitle</c>): its first line, when it is an absolute URL that isn't a file's.</summary>
    public static Uri? LinkOf(string mozUrl) => Link(mozUrl.Split('\n')[0].Trim());

    /// <summary>The first URI of a URI list that isn't a file's; null for none.</summary>
    public static Uri? LinkIn(string list)
    {
        foreach (var uri in UrisOf(list))
        {
            if (!uri.IsFile) return uri;
        }
        return null;
    }

    private static Uri? Link(string text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) && !uri.IsFile ? uri : null;

    /// <summary>The URIs of a URI list (RFC 2483): a line each, comments left out.</summary>
    public static IEnumerable<Uri> UrisOf(string list)
    {
        foreach (var raw in list.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            if (Uri.TryCreate(line, UriKind.Absolute, out var uri)) yield return uri;
        }
    }

    /// <summary>The local paths of a URI list's files (<c>file://</c> URIs on this host).</summary>
    public static List<string> FilesOf(string list) =>
        [.. UrisOf(list).Where(uri => uri.IsFile && (uri.Host.Length == 0 || uri.Host == "localhost")).Select(uri => uri.LocalPath)];
}
