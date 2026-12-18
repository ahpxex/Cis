using Cis.Graphics;

namespace Cis.Platform;

/// <summary>The kinds of content on the clipboard (<see cref="IClipboard.Formats"/>).</summary>
[Flags]
public enum ClipboardFormats : byte
{
    None = 0,

    /// <summary>Text (<see cref="IClipboard.GetTextAsync"/>).</summary>
    Text = 1 << 0,

    /// <summary>An image in a format the system reads (<see cref="IClipboard.GetImageAsync"/>).</summary>
    Image = 1 << 1,

    /// <summary>Files (<see cref="IClipboard.GetFilesAsync"/>).</summary>
    Files = 1 << 2,

    /// <summary>HTML (<see cref="IClipboard.GetHtmlAsync"/>).</summary>
    Html = 1 << 3,

    /// <summary>Rich text, as RTF (<see cref="IClipboard.GetRtfAsync"/>).</summary>
    Rtf = 1 << 4,

    /// <summary>A URL that isn't a file's (<see cref="IClipboard.GetUrlAsync"/>).</summary>
    Url = 1 << 5,
}

/// <summary>
/// What a copy puts on the clipboard (<see cref="IClipboard.Set"/>), or a drag carries (<see cref="DragStart.Content"/>,
/// <see cref="DragEvent.Content"/>): any of text, an image, files, HTML, rich text, a URL and the app's own kinds of
/// data, offered together so that each app pasting takes the kind it understands (a picture's description as text
/// beside the picture, a formatted text's plain words beside its HTML, say).
/// </summary>
/// <remarks>
/// What another app wrote is untrusted: HTML and RTF come as it wrote them, never parsed by the platform, and each
/// kind is read up to <see cref="MaxReadBytes"/>; larger ones read as absent.
/// </remarks>
public sealed record ClipboardContent
{
    /// <summary>The most bytes of one kind read from the clipboard or a drop (an image's, its encoded file's).</summary>
    public const int MaxReadBytes = 64 << 20;

    /// <summary>Text, or null for none.</summary>
    public string? Text { get; init; }

    /// <summary>An image, or null for none. Offered as PNG (and, on macOS, TIFF for apps that read only that).</summary>
    public Bitmap? Image { get; init; }

    /// <summary>Files, by their full paths; empty for none.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>
    /// HTML, a fragment or a whole document, or null for none: offered beside <see cref="Text"/>, which apps that don't
    /// read HTML paste instead.
    /// </summary>
    public string? Html { get; init; }

    /// <summary>Rich text as RTF (a string of its 7-bit characters), or null for none; offered beside <see cref="Text"/> too.</summary>
    public string? Rtf { get; init; }

    /// <summary>An absolute URL that isn't a file's (files are <see cref="Files"/>), or null for none.</summary>
    public Uri? Url { get; init; }

    /// <summary>
    /// The app's own kinds of data, each its bytes by its type identifier (<see cref="IsDataType"/>: reverse-DNS, as
    /// <c>com.example.todo.reminder</c>): what only apps that know the type read, beside the kinds others do. Empty for
    /// none. Each holds at least one byte: Windows' clipboard takes no empty block, so an empty one couldn't be told
    /// from none there.
    /// </summary>
    public IReadOnlyDictionary<string, byte[]> Data { get; init; } = s_emptyData;

    private static readonly IReadOnlyDictionary<string, byte[]> s_emptyData = new Dictionary<string, byte[]>();

    /// <summary>The standard kinds this content offers (its <see cref="Data"/> aside).</summary>
    public ClipboardFormats Formats =>
        (Text is null ? 0 : ClipboardFormats.Text) | (Image is null ? 0 : ClipboardFormats.Image) | (Files.Count == 0 ? 0 : ClipboardFormats.Files)
        | (Html is null ? 0 : ClipboardFormats.Html) | (Rtf is null ? 0 : ClipboardFormats.Rtf) | (Url is null ? 0 : ClipboardFormats.Url);

    /// <summary>Whether the content holds nothing at all.</summary>
    public bool IsEmpty => Formats == ClipboardFormats.None && Data.Count == 0;

    /// <summary>
    /// Whether <paramref name="type"/> names an app's own kind of data: reverse-DNS, at least two parts of ASCII letters,
    /// digits and hyphens joined by dots, not one of the system's (<c>public.</c>, <c>com.apple.</c>, <c>dyn.</c>).
    /// </summary>
    public static bool IsDataType(string? type)
    {
        if (string.IsNullOrEmpty(type) || type.Length > 255) return false;
        if (type.StartsWith("public.", StringComparison.Ordinal) || type.StartsWith("com.apple.", StringComparison.Ordinal)
            || type.StartsWith("dyn.", StringComparison.Ordinal))
        {
            return false;
        }
        var parts = 0;
        foreach (var part in type.Split('.'))
        {
            if (part.Length == 0) return false;
            foreach (var c in part)
            {
                if (!char.IsAsciiLetterOrDigit(c) && c != '-') return false;
            }
            parts++;
        }
        return parts >= 2;
    }

    /// <summary>
    /// Checks the content can be put on a clipboard or carried by a drag: something to put, files named by full paths,
    /// a URL that is absolute and not a file's, the app's own kinds named as <see cref="IsDataType"/> says, each holding
    /// some bytes.
    /// </summary>
    /// <exception cref="ArgumentException">It holds nothing, or one of its parts isn't as said.</exception>
    public void Validate()
    {
        if (IsEmpty) throw new ArgumentException("The content holds nothing to put on the clipboard.");
        foreach (var file in Files)
        {
            if (string.IsNullOrEmpty(file) || !System.IO.Path.IsPathFullyQualified(file))
                throw new ArgumentException($"A file on the clipboard is named by its full path, not '{file}'.");
        }
        if (Url is { } url && (!url.IsAbsoluteUri || url.IsFile))
            throw new ArgumentException($"The URL is an absolute one that isn't a file's (files go in Files), not '{url}'.");
        foreach (var (type, bytes) in Data)
        {
            if (!IsDataType(type)) throw new ArgumentException($"'{type}' isn't an app's own type of data: name it in reverse-DNS, as com.example.app.kind.");
            ArgumentNullException.ThrowIfNull(bytes, $"Data[{type}]");
            if (bytes.Length == 0) throw new ArgumentException($"The app's own data '{type}' holds no bytes: put at least one (an empty block is no data on Windows' clipboard).");
        }
    }
}
