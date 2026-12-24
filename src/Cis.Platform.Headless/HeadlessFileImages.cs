using Cis.Graphics;
using Path = System.IO.Path;

namespace Cis.Platform.Headless;

/// <summary>
/// The pictures files are shown by (<see cref="IPlatform.FileImages"/>), the same on every machine: an icon is a page, or
/// a folder, of a color of its own for each extension, unless the test gives one (<see cref="SetIcon"/>); a thumbnail is
/// the test's (<see cref="SetThumbnail"/>), else the picture in the file where Cis reads it. The preview panel shows
/// nothing and is what <see cref="Previewed"/> says.
/// </summary>
public sealed class HeadlessFileImages : IFileImages
{
    private readonly HeadlessPlatform _platform;
    private readonly Dictionary<string, Bitmap> _icons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Bitmap?> _thumbnails = new(StringComparer.Ordinal);

    internal HeadlessFileImages(HeadlessPlatform platform) => _platform = platform;

    /// <inheritdoc/>
    /// <remarks><see cref="HeadlessOptions.HasFilePreview"/>.</remarks>
    public bool CanShowPreview => _platform.Options.HasFilePreview;

    /// <summary>The files the preview panel shows, the first at first; empty while it is closed.</summary>
    public IReadOnlyList<string> Previewed { get; private set; } = [];

    /// <summary>The icon of the item at <paramref name="path"/> from now on (an app's bundle, say), scaled down to the sizes asked for.</summary>
    public void SetIcon(string path, Bitmap icon)
    {
        IFileImages.Check(path, 1);
        ArgumentNullException.ThrowIfNull(icon);
        _icons[path] = icon;
    }

    /// <summary>The thumbnail of the file at <paramref name="path"/> from now on, scaled down to the sizes asked for; null for none.</summary>
    public void SetThumbnail(string path, Bitmap? thumbnail)
    {
        IFileImages.Check(path, 1);
        _thumbnails[path] = thumbnail;
    }

    /// <summary>The user closes the preview panel.</summary>
    public void DismissPreview() => Previewed = [];

    /// <inheritdoc/>
    public Task<Bitmap?> GetIconAsync(string path, int pixels)
    {
        IFileImages.Check(path, pixels);
        _platform.Dispatcher.VerifyAccess();
        var own = _icons.GetValueOrDefault(path);
        return _platform.Dispatcher.Complete(Task.Run(() => own is not null ? Fit(own, pixels) : Path.Exists(path) ? Drawn(path, pixels) : null));
    }

    /// <inheritdoc/>
    public Task<Bitmap?> GetThumbnailAsync(string path, int pixels)
    {
        IFileImages.Check(path, pixels);
        _platform.Dispatcher.VerifyAccess();
        var given = _thumbnails.TryGetValue(path, out var own);
        return _platform.Dispatcher.Complete(Task.Run(() =>
        {
            if (!File.Exists(path)) return null;
            if (given) return own is null ? null : Fit(own, pixels);
            return ImageDecoder.TryDecode(File.ReadAllBytes(path), out var picture) ? Fit(picture, pixels) : null;
        }));
    }

    /// <inheritdoc/>
    public bool ShowPreview(IReadOnlyList<string> paths)
    {
        var there = IFileImages.CheckPreview(paths);
        _platform.Dispatcher.VerifyAccess();
        if (!CanShowPreview || there.Count == 0) return false;
        Previewed = there;
        return true;
    }

    /// <inheritdoc/>
    public void ClosePreview()
    {
        _platform.Dispatcher.VerifyAccess();
        Previewed = [];
    }

    private static Bitmap Fit(Bitmap bitmap, int pixels)
    {
        var (width, height) = BitmapScaler.Fit(bitmap.Width, bitmap.Height, pixels, pixels);
        return width == bitmap.Width && height == bitmap.Height ? bitmap : BitmapScaler.Downscale(bitmap, width, height);
    }

    /// <summary>A page (a folder: a tab and a body) filling most of the square, in the extension's color.</summary>
    private static Bitmap Drawn(string path, int pixels)
    {
        var isFolder = Directory.Exists(path);
        var hash = 2166136261u;
        foreach (var c in isFolder ? "" : Path.GetExtension(path).ToLowerInvariant()) hash = (hash ^ c) * 16777619u;
        var (red, green, blue) = isFolder ? ((byte)90, (byte)160, (byte)230) : ((byte)(96 + (hash & 127)), (byte)(96 + ((hash >> 8) & 127)), (byte)(96 + ((hash >> 16) & 127)));
        return Bitmap.Create(pixels, pixels, (pixels, isFolder, red, green, blue), static (span, icon) =>
        {
            for (var y = 0; y < icon.pixels; y++)
            {
                for (var x = 0; x < icon.pixels; x++)
                {
                    var (across, down) = ((x + 0.5) / icon.pixels, (y + 0.5) / icon.pixels);
                    var inside = icon.isFolder
                        ? across is > 0.06 and < 0.94 && down < 0.86 && down > (across < 0.44 ? 0.16 : 0.26)
                        : across is > 0.16 and < 0.84 && down is > 0.06 and < 0.94 && across - down < 0.54;
                    var pixel = span.Slice(((y * icon.pixels) + x) * 4, 4);
                    (pixel[0], pixel[1], pixel[2], pixel[3]) = inside ? (icon.red, icon.green, icon.blue, (byte)255) : default;
                }
            }
        });
    }
}
