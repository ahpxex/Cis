using Cis.Graphics;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>The Windows clipboard: text so far (<c>CF_UNICODETEXT</c>); images, files and the app's own data come with roadmap 2.2's seventh step.</summary>
/// <remarks>
/// The clipboard is opened for each read or write and closed at once, as another app may be holding it: opening is
/// tried a few times over a few milliseconds before giving up. Writing needs an owner window, the platform's message
/// window, which the system asks if content is rendered late (it never is: everything is written at once).
/// </remarks>
internal sealed unsafe class WinClipboard(nint owner) : IClipboard
{
    public ClipboardFormats Formats => IsClipboardFormatAvailable(CF_UNICODETEXT) != 0 ? ClipboardFormats.Text : ClipboardFormats.None;

    public Task<string?> GetTextAsync() => Task.FromResult(ReadText());

    public Task<Bitmap?> GetImageAsync() => Task.FromResult<Bitmap?>(null);

    public Task<IReadOnlyList<PickedFile>> GetFilesAsync() => Task.FromResult<IReadOnlyList<PickedFile>>([]);

    public Task<string?> GetHtmlAsync() => Task.FromResult<string?>(null);

    public Task<string?> GetRtfAsync() => Task.FromResult<string?>(null);

    public Task<Uri?> GetUrlAsync() => Task.FromResult<Uri?>(null);

    public bool HasData(string type)
    {
        CheckType(type);
        return false;
    }

    public Task<byte[]?> GetDataAsync(string type)
    {
        CheckType(type);
        return Task.FromResult<byte[]?>(null);
    }

    private static void CheckType(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (!ClipboardContent.IsDataType(type)) throw new ArgumentException($"'{type}' isn't a kind of data an app names: reverse DNS, as 'com.example.note'.", nameof(type));
    }

    public void SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Set(new ClipboardContent { Text = text });
    }

    public void Set(ClipboardContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!Open()) throw new IOException("The clipboard is held by another app.");
        try
        {
            _ = EmptyClipboard();
            if (content.Text is { } text) WriteText(text);
        }
        finally
        {
            _ = CloseClipboard();
        }
    }

    private string? ReadText()
    {
        if (IsClipboardFormatAvailable(CF_UNICODETEXT) == 0 || !Open()) return null;
        try
        {
            var data = GetClipboardData(CF_UNICODETEXT);
            if (data == 0) return null;
            var chars = (char*)Kernel32.GlobalLock(data);
            if (chars == null) return null;
            try
            {
                // Up to the terminating null, within the block's size (another app may have left none).
                var length = (int)Math.Min(Kernel32.GlobalSize(data) / sizeof(char), int.MaxValue);
                var span = new ReadOnlySpan<char>(chars, length);
                var end = span.IndexOf('\0');
                return new string(end >= 0 ? span[..end] : span);
            }
            finally
            {
                _ = Kernel32.GlobalUnlock(data);
            }
        }
        finally
        {
            _ = CloseClipboard();
        }
    }

    private static void WriteText(string text)
    {
        var bytes = (nuint)((text.Length + 1) * sizeof(char));
        var memory = Kernel32.GlobalAlloc(Kernel32.GMEM_MOVEABLE, bytes);
        if (memory == 0) throw new IOException("The system had no memory for the clipboard's text.");
        var chars = (char*)Kernel32.GlobalLock(memory);
        text.AsSpan().CopyTo(new Span<char>(chars, text.Length));
        chars[text.Length] = '\0';
        _ = Kernel32.GlobalUnlock(memory);
        // The system owns the memory once it took it.
        if (SetClipboardData(CF_UNICODETEXT, memory) == 0) _ = Kernel32.GlobalFree(memory);
    }

    /// <summary>Opens the clipboard, trying again for a moment while another app holds it.</summary>
    private bool Open()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (OpenClipboard(owner) != 0) return true;
            Thread.Sleep(2);
        }
        return false;
    }
}
