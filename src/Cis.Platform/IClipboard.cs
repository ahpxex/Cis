namespace Cis.Platform;

/// <summary>The system clipboard. Members must be called on the UI thread.</summary>
public interface IClipboard
{
    /// <summary>
    /// Reads the clipboard's text, or null when it holds none. Asynchronous because on some platforms the content
    /// comes from another process on request (Wayland, X11), which must never block the UI thread.
    /// </summary>
    Task<string?> GetTextAsync();

    /// <summary>Replaces the clipboard's content with <paramref name="text"/>.</summary>
    void SetText(string text);
}
