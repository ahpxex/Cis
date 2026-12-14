using Cis.Graphics;

namespace Cis.Platform;

/// <summary>The system clipboard. Members must be called on the UI thread.</summary>
/// <remarks>
/// What another app put there is untrusted: an image is decoded within the decoders' limits, and the files are paths
/// the app chooses whether to read. Copying files in a file manager offers their names as text, and often their icons
/// as an image, besides the files themselves: an app that takes more than one kind tries <see cref="ClipboardFormats.Files"/>
/// first, then <see cref="ClipboardFormats.Image"/>, then <see cref="ClipboardFormats.Text"/>.
/// </remarks>
public interface IClipboard
{
    /// <summary>
    /// The kinds of content the clipboard holds, from the types it offers, without reading any of it: cheap enough to
    /// say whether a Paste command has anything to take.
    /// </summary>
    ClipboardFormats Formats { get; }

    /// <summary>
    /// Reads the clipboard's text, or null when it holds none. Asynchronous because on some platforms the content
    /// comes from another process on request (Wayland, X11), which must never block the UI thread.
    /// </summary>
    Task<string?> GetTextAsync();

    /// <summary>
    /// Reads the clipboard's image, decoded off the UI thread and completing on it; null when it holds none, or one
    /// that can't be read (larger than the decoders take, or damaged). Whatever format the copying app wrote (PNG,
    /// JPEG, TIFF and others the system reads) comes back as a bitmap.
    /// </summary>
    Task<Bitmap?> GetImageAsync();

    /// <summary>The files on the clipboard (copied in a file manager), in order; empty when it holds none.</summary>
    Task<IReadOnlyList<PickedFile>> GetFilesAsync();

    /// <summary>The clipboard's HTML as the copying app wrote it (untrusted: not parsed), or null when it holds none.</summary>
    Task<string?> GetHtmlAsync();

    /// <summary>The clipboard's rich text as RTF, as the copying app wrote it (untrusted: not parsed), or null when it holds none.</summary>
    Task<string?> GetRtfAsync();

    /// <summary>The clipboard's URL (absolute, not a file's), or null when it holds none or one that isn't.</summary>
    Task<Uri?> GetUrlAsync();

    /// <summary>Whether the clipboard holds data of the app's own <paramref name="type"/>, from its types alone.</summary>
    /// <exception cref="ArgumentException">The type isn't an app's own (<see cref="ClipboardContent.IsDataType"/>).</exception>
    bool HasData(string type);

    /// <summary>The clipboard's data of the app's own <paramref name="type"/>, or null when it holds none.</summary>
    /// <exception cref="ArgumentException">The type isn't an app's own (<see cref="ClipboardContent.IsDataType"/>).</exception>
    Task<byte[]?> GetDataAsync(string type);

    /// <summary>Replaces the clipboard's content with <paramref name="text"/>: <see cref="Set"/> with text alone.</summary>
    void SetText(string text);

    /// <summary>
    /// Replaces the clipboard's content with <paramref name="content"/>, all of its parts as one copy, so that each app
    /// pasting takes the kind it understands.
    /// </summary>
    void Set(ClipboardContent content);
}
