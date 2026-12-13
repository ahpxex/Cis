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
}

/// <summary>
/// What a copy puts on the clipboard (<see cref="IClipboard.Set"/>): any of text, an image and files, offered together
/// so that each app pasting takes the kind it understands (a picture's description as text beside the picture, say).
/// </summary>
public sealed record ClipboardContent
{
    /// <summary>Text, or null for none.</summary>
    public string? Text { get; init; }

    /// <summary>An image, or null for none. Offered as PNG (and, on macOS, TIFF for apps that read only that).</summary>
    public Bitmap? Image { get; init; }

    /// <summary>Files, by their full paths; empty for none.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>The kinds this content offers.</summary>
    public ClipboardFormats Formats =>
        (Text is null ? 0 : ClipboardFormats.Text) | (Image is null ? 0 : ClipboardFormats.Image) | (Files.Count == 0 ? 0 : ClipboardFormats.Files);

    /// <summary>Checks the content can be put on a clipboard: something to put, and files named by full paths.</summary>
    /// <exception cref="ArgumentException">It holds nothing, or a file's path isn't a full one.</exception>
    public void Validate()
    {
        if (Formats == ClipboardFormats.None) throw new ArgumentException("The content holds nothing to put on the clipboard.");
        foreach (var file in Files)
        {
            if (string.IsNullOrEmpty(file) || !System.IO.Path.IsPathFullyQualified(file))
                throw new ArgumentException($"A file on the clipboard is named by its full path, not '{file}'.");
        }
    }
}
