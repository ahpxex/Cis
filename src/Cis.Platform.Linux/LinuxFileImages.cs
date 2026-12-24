using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Cis.Graphics;
using Cis.Threading;
using Path = System.IO.Path;

namespace Cis.Platform.Linux;

/// <summary>
/// The pictures the desktop's file manager shows files by (<see cref="IFileImages"/>): the icon the user's icon theme
/// (<see cref="LinuxIconTheme"/>) draws a file's MIME type with, and the thumbnails file managers keep for each other in
/// <c>$XDG_CACHE_HOME/thumbnails</c>, as the Thumbnail Managing Standard has them.
/// </summary>
/// <remarks>
/// A picture with no thumbnail kept, or one from before the file changed, is read from the file itself; nothing is
/// written to the cache, and no desktop's thumbnailer is started, so a document no file manager has shown yet has none.
/// Linux has no preview panel other apps can show files in.
/// </remarks>
/// <param name="dispatcher">Where the tasks complete.</param>
/// <param name="dirs">Where the MIME database, the entries and the cache are.</param>
/// <param name="icons">The desktop's icons.</param>
/// <param name="theme">The name of the user's icon theme, asked on the UI thread; null where the desktop doesn't say.</param>
/// <param name="declaredType">The MIME type the app declares for a file's name; null for none.</param>
internal sealed class LinuxFileImages(Dispatcher dispatcher, XdgDirectories dirs, LinuxIconTheme icons, Func<string?> theme, Func<string, string?> declaredType) : IFileImages
{
    // Larger pictures aren't read for a thumbnail: their bytes, and their pixels.
    private const long LargestFile = 64 << 20;
    private const int LargestPicture = 64 << 20;

    // The cache's folders and the side of the square their thumbnails fit in.
    private static readonly (string Folder, int Side)[] s_kept = [("normal", 128), ("large", 256), ("x-large", 512), ("xx-large", 1024)];

    public bool CanShowPreview => false;

    public bool ShowPreview(IReadOnlyList<string> paths)
    {
        _ = IFileImages.CheckPreview(paths);
        dispatcher.VerifyAccess();
        return false;
    }

    public void ClosePreview() => dispatcher.VerifyAccess();

    public Task<Bitmap?> GetIconAsync(string path, int pixels)
    {
        IFileImages.Check(path, pixels);
        dispatcher.VerifyAccess();
        var name = theme();
        return dispatcher.Complete(Task.Run(() => IconOf(path, pixels, name)));
    }

    public Task<Bitmap?> GetThumbnailAsync(string path, int pixels)
    {
        IFileImages.Check(path, pixels);
        dispatcher.VerifyAccess();
        return dispatcher.Complete(Task.Run(() => ThumbnailOf(path, pixels)));
    }

    /// <summary>The icon of the app whose desktop entry is at <paramref name="entryPath"/>; null where the theme has none.</summary>
    internal Task<Bitmap?> GetEntryIconAsync(string entryPath, int pixels)
    {
        var name = theme();
        return dispatcher.Complete(Task.Run(() => IconOfEntry(entryPath, pixels, name, installed: true)));
    }

    private Bitmap? IconOf(string path, int pixels, string? themeName)
    {
        if (Directory.Exists(path)) return Read(icons.Find(["folder", "inode-directory"], pixels, themeName), pixels);
        if (!File.Exists(path)) return null;
        if (path.EndsWith(".desktop", StringComparison.Ordinal) && IconOfEntry(path, pixels, themeName, IsInstalled(path)) is { } own) return own;
        return Read(icons.Find(IconNames(TypeOf(path)), pixels, themeName), pixels);
    }

    /// <summary>The MIME type of the file at <paramref name="path"/>: the database's by its name, else a program or a file of bytes.</summary>
    internal string TypeOf(string path)
    {
        var name = Path.GetFileName(path);
        if ((declaredType(name) ?? LinuxMimeApps.MimeTypeOf(name, dirs)) is { } type) return type;
        try
        {
            if ((File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0) return "application/x-executable";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not even its mode can be read: a file of bytes.
        }
        return "application/octet-stream";
    }

    /// <summary>
    /// The names a theme may draw <paramref name="mimeType"/> under, the closest first, as the shared MIME-info database
    /// names them: its own, the one the database gives it, its media type's generic one, and any file's.
    /// </summary>
    internal IEnumerable<string> IconNames(string mimeType)
    {
        yield return mimeType.Replace('/', '-');
        if (NamedFor(mimeType, "icons") is { } own) yield return own;
        if (NamedFor(mimeType, "generic-icons") is { } generic) yield return generic;
        yield return mimeType[..mimeType.IndexOf('/')] + "-x-generic";
        yield return "application-octet-stream";
        yield return "application-x-generic";
        yield return "text-x-generic";
    }

    private string? NamedFor(string mimeType, string file)
    {
        foreach (var dir in dirs.DataSearchPath)
        {
            foreach (var line in LinuxMimeApps.ReadLines(Path.Combine(dir, "mime", file)))
            {
                if (line.Length > mimeType.Length + 1 && line[mimeType.Length] == ':' && line.StartsWith(mimeType, StringComparison.OrdinalIgnoreCase)) return line[(mimeType.Length + 1)..];
            }
        }
        return null;
    }

    /// <summary>Whether the desktop entry at <paramref name="path"/> is in a folder apps are installed in.</summary>
    private bool IsInstalled(string path)
    {
        var full = Path.GetFullPath(path);
        return dirs.DataDirs.Prepend(dirs.DataHome).Any(dir => full.StartsWith(Path.Combine(dir, "applications") + "/", StringComparison.Ordinal));
    }

    /// <summary>
    /// The icon the entry at <paramref name="entryPath"/> gives: a theme's name, or a full path, which is read only for an
    /// app that is <paramref name="installed"/>. A downloaded entry may be anyone's, and name a file on a network mount.
    /// </summary>
    private Bitmap? IconOfEntry(string entryPath, int pixels, string? themeName, bool installed)
    {
        if (LinuxDesktopEntry.ReadFile(entryPath).GetValueOrDefault("Icon") is not { Length: > 0 } icon) return null;
        // A full path, or a theme's name; entries that give the file's extension with the name are common.
        if (icon.Contains('/', StringComparison.Ordinal)) return installed && Path.IsPathFullyQualified(icon) ? Read(icon, pixels) : null;
        return Read(icons.Find([icon, Path.GetFileNameWithoutExtension(icon)], pixels, themeName), pixels);
    }

    private Bitmap? ThumbnailOf(string path, int pixels)
    {
        if (!File.Exists(path)) return null;
        return Kept(path, pixels) ?? Read(path, pixels);
    }

    /// <summary>The thumbnail file managers keep of the file as it is now: the smallest that is large enough, else the largest; null for none.</summary>
    private Bitmap? Kept(string path, int pixels)
    {
        var uri = new Uri(path).AbsoluteUri;
        var name = NameOf(uri);
        var large = s_kept.Where(kept => kept.Side >= pixels);
        var small = s_kept.Where(kept => kept.Side < pixels).Reverse();
        foreach (var (folder, _) in large.Concat(small))
        {
            var file = Path.Combine(dirs.CacheHome, "thumbnails", folder, name);
            if (Bytes(file) is { } png && IsOf(png, uri, path) && Decode(png, pixels) is { } bitmap) return bitmap;
        }
        return null;
    }

    /// <summary>The file the thumbnail of <paramref name="uri"/>'s file is in: named by the MD5 of the URI, as the standard has it.</summary>
#pragma warning disable CA5351 // The standard's name for a file, not a protection.
    internal static string NameOf(string uri) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(uri))) + ".png";
#pragma warning restore CA5351

    /// <summary>Whether <paramref name="png"/> says it was made of <paramref name="uri"/>'s file as last changed.</summary>
    private static bool IsOf(ReadOnlySpan<byte> png, string uri, string path)
    {
        var texts = TextsOf(png);
        return texts.GetValueOrDefault("Thumb::URI") == uri
            && long.TryParse(texts.GetValueOrDefault("Thumb::MTime"), NumberStyles.None, CultureInfo.InvariantCulture, out var changed)
            && changed == new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeSeconds();
    }

    /// <summary>The <c>tEXt</c> chunks of <paramref name="png"/> before its pixels, by keyword; none where it isn't a PNG.</summary>
    internal static Dictionary<string, string> TextsOf(ReadOnlySpan<byte> png)
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (!png.StartsWith(signature)) return texts;
        var rest = png[8..];
        while (rest.Length >= 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(rest);
            var type = rest.Slice(4, 4);
            if (length > rest.Length - 12 || type.SequenceEqual("IEND"u8)) break;
            if (type.SequenceEqual("tEXt"u8))
            {
                var chunk = rest.Slice(8, (int)length);
                var end = chunk.IndexOf((byte)0);
                if (end > 0) texts.TryAdd(Encoding.Latin1.GetString(chunk[..end]), Encoding.Latin1.GetString(chunk[(end + 1)..]));
            }
            rest = rest[(12 + (int)length)..];
        }
        return texts;
    }

    private static Bitmap? Read(string? path, int pixels) => path is not null && Bytes(path) is { } bytes ? Decode(bytes, pixels) : null;

    private static byte[]? Bytes(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length is > 0 and <= LargestFile ? File.ReadAllBytes(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The picture in <paramref name="data"/>, scaled down to fit a square of <paramref name="pixels"/>, or drawn to fit
    /// it, one made of shapes; null for none Cis reads.
    /// </summary>
    private static Bitmap? Decode(ReadOnlySpan<byte> data, int pixels)
    {
        if (ImageDecoder.Detect(data) == ImageFormat.Svg) return SvgImage.TryDecode(data, out var shapes) ? Drawn(shapes, pixels) : null;
        if (!ImageDecoder.TryDecode(data, out var bitmap, LargestPicture)) return null;
        var (width, height) = BitmapScaler.Fit(bitmap.Width, bitmap.Height, pixels, pixels);
        return width == bitmap.Width && height == bitmap.Height ? bitmap : BitmapScaler.Downscale(bitmap, width, height);
    }

    private static Bitmap? Drawn(SvgImage shapes, int pixels)
    {
        var (width, height) = (shapes.NaturalSize.Width, shapes.NaturalSize.Height);
        if (!(width > 0 && height > 0)) return null;
        var scale = pixels / Math.Max(width, height);
        return shapes.Rasterize(Math.Clamp((int)MathF.Round(width * scale), 1, pixels), Math.Clamp((int)MathF.Round(height * scale), 1, pixels));
    }
}
