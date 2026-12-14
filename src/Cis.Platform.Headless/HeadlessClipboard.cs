using Cis.Graphics;

namespace Cis.Platform.Headless;

/// <summary>
/// The clipboard, in memory: what was put there, as one <see cref="Content"/>. A test sets it as another app's copy
/// would (<see cref="Content"/>, or a kind at a time), and reads what the app copied; reads complete at once.
/// </summary>
public sealed class HeadlessClipboard : IClipboard
{
    private static readonly ClipboardContent s_empty = new();

    /// <summary>All the clipboard holds, as one copy put it there; empty (<see cref="ClipboardContent.IsEmpty"/>) for nothing.</summary>
    public ClipboardContent Content { get; set; } = s_empty;

    public string? Text
    {
        get => Content.Text;
        set => Content = Content with { Text = value };
    }

    public Bitmap? Image
    {
        get => Content.Image;
        set => Content = Content with { Image = value };
    }

    /// <summary>The files on the clipboard, by full path.</summary>
    public IReadOnlyList<string> Files
    {
        get => Content.Files;
        set => Content = Content with { Files = value };
    }

    public ClipboardFormats Formats => Content.Formats;

    public Task<string?> GetTextAsync() => Task.FromResult(Content.Text);

    public Task<Bitmap?> GetImageAsync() => Task.FromResult(Content.Image);

    public Task<IReadOnlyList<PickedFile>> GetFilesAsync() =>
        Task.FromResult<IReadOnlyList<PickedFile>>([.. Content.Files.Select(path => new PickedFile(path))]);

    public Task<string?> GetHtmlAsync() => Task.FromResult(Content.Html);

    public Task<string?> GetRtfAsync() => Task.FromResult(Content.Rtf);

    public Task<Uri?> GetUrlAsync() => Task.FromResult(Content.Url);

    public bool HasData(string type)
    {
        ThrowIfNotDataType(type);
        return Content.Data.ContainsKey(type);
    }

    public Task<byte[]?> GetDataAsync(string type)
    {
        ThrowIfNotDataType(type);
        // Each read gets bytes of its own, as from a real clipboard.
        return Task.FromResult(Content.Data.TryGetValue(type, out var bytes) ? bytes.ToArray() : null);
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
        Content = content with { Files = [.. content.Files], Data = content.Data.ToDictionary(p => p.Key, p => p.Value.ToArray()) };
    }

    internal static void ThrowIfNotDataType(string type)
    {
        if (!ClipboardContent.IsDataType(type)) throw new ArgumentException($"'{type}' isn't an app's own type of data (reverse-DNS, as com.example.app.kind).", nameof(type));
    }
}
