using Cis.Graphics;

namespace Cis.Platform.Headless;

/// <summary>
/// A clipboard held in memory: reads complete synchronously with what was last set, by the app (<see cref="Set"/>) or
/// by a test standing in for another app (the properties, each set on its own, as another app may offer one kind).
/// </summary>
public sealed class HeadlessClipboard : IClipboard
{
    public string? Text { get; set; }

    public Bitmap? Image { get; set; }

    /// <summary>The files on the clipboard, by full path.</summary>
    public IReadOnlyList<string> Files { get; set; } = [];

    public ClipboardFormats Formats => new ClipboardContent { Text = Text, Image = Image, Files = Files }.Formats;

    public Task<string?> GetTextAsync() => Task.FromResult(Text);

    public Task<Bitmap?> GetImageAsync() => Task.FromResult(Image);

    public Task<IReadOnlyList<PickedFile>> GetFilesAsync() =>
        Task.FromResult<IReadOnlyList<PickedFile>>([.. Files.Select(path => new PickedFile(path))]);

    public void SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Set(new ClipboardContent { Text = text });
    }

    public void Set(ClipboardContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        content.Validate();
        Text = content.Text;
        Image = content.Image;
        Files = [.. content.Files];
    }
}
