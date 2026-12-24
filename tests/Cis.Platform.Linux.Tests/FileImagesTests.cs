using System.Buffers.Binary;
using System.Text;
using Cis.Graphics;
using Cis.Testing;
using Path = System.IO.Path;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// The icons and thumbnails files are shown by, and the apps they open with, in folders of the test's own standing in for
/// the user's and the system's: icon themes, the MIME database, desktop entries, lists and kept thumbnails.
/// </summary>
public sealed class FileImagesTests : IDisposable
{
    private readonly TempXdg _xdg = new();
    private readonly UiThread _ui = new();
    private string? _theme;

    public void Dispose()
    {
        _ui.Dispose();
        _xdg.Dispose();
    }

    private string Icons => Path.Combine(_xdg.Dirs.DataDirs[0], "icons");

    private LinuxFileImages Images(Func<string, string?>? declared = null) =>
        new(_ui.Dispatcher, _xdg.Dirs, new LinuxIconTheme(_xdg.Dirs, Path.Combine(_xdg.Root, "home")), () => _theme, declared ?? (_ => null));

    /// <summary>A square picture whose every pixel is <paramref name="shade"/>, by which a test knows it.</summary>
    private static byte[] Picture(int side, byte shade)
    {
        var pixels = new byte[side * side * 4];
        for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (shade, shade, shade, 255);
        return Png.Encode(side, side, pixels);
    }

    private static string WriteBytes(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private void Theme(string name, string inherits, params (string Folder, string Values)[] folders) =>
        TempXdg.Write(Path.Combine(Icons, name, "index.theme"),
            $"[Icon Theme]\nName={name}\nInherits={inherits}\nDirectories={string.Join(',', folders.Select(folder => folder.Folder))}\n\n"
            + string.Concat(folders.Select(folder => $"[{folder.Folder}]\n{folder.Values}\n\n")));

    private void Icon(string theme, string folder, string name, int side, byte shade) => WriteBytes(Path.Combine(Icons, theme, folder, name + ".png"), Picture(side, shade));

    private string NewFile(string name) => WriteBytes(Path.Combine(_xdg.Root, "files", name), [1, 2, 3]);

    private static byte Shade(Bitmap? bitmap) => Assert.IsType<Bitmap>(bitmap).Pixels[0];

    private async Task<Bitmap?> IconOf(LinuxFileImages images, string path, int pixels) => await _ui.Run(() => images.GetIconAsync(path, pixels));

    private async Task<Bitmap?> ThumbnailOf(string path, int pixels) => await _ui.Run(() => Images().GetThumbnailAsync(path, pixels));

    [Fact]
    public async Task An_icon_is_the_themes_at_the_nearest_size_then_an_inherited_themes_then_hicolors()
    {
        TempXdg.Write(Path.Combine(_xdg.Dirs.DataDirs[0], "mime", "globs2"), "50:text/x-notes:*.note\n50:image/png:*.png\n50:application/epub+zip:*.epub\n");
        TempXdg.Write(Path.Combine(_xdg.Dirs.DataDirs[0], "mime", "generic-icons"), "application/epub+zip:x-office-document\n");
        Theme("Day", "Base", ("16/mimes", "Size=16"), ("48/mimes", "Size=48\nType=Fixed"), ("48@2/mimes", "Size=48\nScale=2\nType=Fixed"));
        Theme("Base", "", ("32/mimes", "Size=32"), ("32/places", "Size=32"));
        Theme("hicolor", "", ("64x64/mimetypes", "Size=64"));
        Icon("Day", "16/mimes", "text-x-notes", 16, 16);
        Icon("Day", "48/mimes", "text-x-notes", 48, 48);
        Icon("Day", "48@2/mimes", "text-x-notes", 96, 96);
        Icon("Base", "32/mimes", "image-x-generic", 32, 132);
        Icon("Base", "32/places", "folder", 32, 133);
        Icon("hicolor", "64x64/mimetypes", "x-office-document", 64, 164);
        _theme = "Day";
        var images = Images();
        var note = NewFile("a.note");

        Assert.Equal(16, Shade(await IconOf(images, note, 16)));
        Assert.Equal(48, Shade(await IconOf(images, note, 48)));
        // Larger than asked for, scaled down to fit; the largest there is where none is as large.
        var scaled = await IconOf(images, note, 80);
        Assert.Equal((96, 80), (Shade(scaled), scaled!.Width));
        var largest = await IconOf(images, note, 256);
        Assert.Equal((96, 96), (Shade(largest), largest!.Width));

        Assert.Equal(132, Shade(await IconOf(images, NewFile("b.png"), 32)));
        Assert.Equal(133, Shade(await IconOf(images, _xdg.Root, 32)));
        Assert.Equal(164, Shade(await IconOf(images, NewFile("c.epub"), 64)));
        // No icon for it, nor for any file; nothing there.
        Assert.Null(await IconOf(images, NewFile("d.unknown"), 32));
        Assert.Null(await IconOf(images, "/no/such/file", 32));
    }

    [Fact]
    public async Task An_apps_own_type_and_a_desktop_entry_have_their_icons()
    {
        Theme("hicolor", "", ("48x48/apps", "Size=48"), ("48x48/mimetypes", "Size=48"));
        Icon("hicolor", "48x48/apps", "notes", 48, 10);
        Icon("hicolor", "48x48/mimetypes", "application-x-com.example.note", 48, 20);
        WriteBytes(Path.Combine(_xdg.Root, "secret.png"), Picture(8, 30));
        var images = Images(name => name.EndsWith(".cnote", StringComparison.Ordinal) ? "application/x-com.example.note" : null);

        Assert.Equal(20, Shade(await IconOf(images, NewFile("a.cnote"), 48)));
        var entry = TempXdg.Write(Path.Combine(_xdg.SystemApplications, "notes.desktop"), "[Desktop Entry]\nName=Notes\nIcon=notes.png\n");
        Assert.Equal(10, Shade(await IconOf(images, entry, 48)));
        // A name isn't a way out of the theme's folders.
        TempXdg.Write(entry, "[Desktop Entry]\nName=Notes\nIcon=../../../../../secret\n");
        Assert.Null(await IconOf(images, entry, 48));

        // An installed app's icon may be a file by its full path; what a downloaded entry names isn't read.
        var named = $"[Desktop Entry]\nName=Notes\nIcon={Path.Combine(_xdg.Root, "secret.png")}\n";
        TempXdg.Write(entry, named);
        Assert.Equal(30, Shade(await IconOf(images, entry, 48)));
        Assert.Null(await IconOf(images, TempXdg.Write(Path.Combine(_xdg.Root, "Downloads", "notes.desktop"), named), 48));
    }

    [Fact]
    public async Task An_icon_made_of_shapes_is_drawn_at_the_size_asked_for()
    {
        Theme("Day", "", ("scalable/places", "Size=16\nMinSize=8\nMaxSize=512\nType=Scalable"));
        TempXdg.Write(Path.Combine(_xdg.Dirs.DataDirs[0], "icons", "Day", "scalable/places", "folder.svg"),
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"16\" height=\"8\"><rect width=\"16\" height=\"8\" fill=\"#4d4d4d\"/></svg>");
        _theme = "Day";

        var icon = await IconOf(Images(), _xdg.Root, 64);

        Assert.Equal((64, 32), (icon!.Width, icon.Height));
        Assert.Equal(77, Shade(icon));

        // One that isn't well formed is no icon.
        TempXdg.Write(Path.Combine(_xdg.Dirs.DataDirs[0], "icons", "Day", "scalable/places", "folder.svg"), "<svg><rect");
        Assert.Null(await IconOf(Images(), _xdg.Root, 64));
    }

    [Fact]
    public async Task A_thumbnail_is_the_file_managers_while_the_file_is_as_it_was_else_the_picture_itself()
    {
        var document = NewFile("report März.pdf");
        Assert.Null(await ThumbnailOf(document, 128));
        var uri = new Uri(document).AbsoluteUri;
        var changed = new DateTimeOffset(File.GetLastWriteTimeUtc(document)).ToUnixTimeSeconds();
        var kept = Path.Combine(_xdg.Dirs.CacheHome, "thumbnails", "large", LinuxFileImages.NameOf(uri));
        WriteBytes(kept, WithTexts(Picture(256, 77), ("Thumb::URI", uri), ("Thumb::MTime", $"{changed}")));

        var thumbnail = await ThumbnailOf(document, 128);
        Assert.Equal((77, 128), (Shade(thumbnail), thumbnail!.Width));
        // Larger than any kept: the largest there is, as it is.
        Assert.Equal(256, (await ThumbnailOf(document, 512))!.Width);

        // Of the file before it changed, or of another file: not this one's.
        WriteBytes(kept, WithTexts(Picture(256, 77), ("Thumb::URI", uri), ("Thumb::MTime", $"{changed - 5}")));
        Assert.Null(await ThumbnailOf(document, 128));
        WriteBytes(kept, WithTexts(Picture(256, 77), ("Thumb::URI", uri + "x"), ("Thumb::MTime", $"{changed}")));
        Assert.Null(await ThumbnailOf(document, 128));

        var photo = WriteBytes(Path.Combine(_xdg.Root, "files", "photo.png"), Picture(200, 99));
        var small = await ThumbnailOf(photo, 50);
        Assert.Equal((99, 50, 50), (Shade(small), small!.Width, small.Height));
        Assert.Null(await ThumbnailOf(_xdg.Root, 50));
    }

    [Fact]
    public void A_thumbnails_name_is_the_standards()
    {
        // The Thumbnail Managing Standard's own example.
        Assert.Equal("c6ee772d9e49320e97ec29a7eb5b1697.png", LinuxFileImages.NameOf("file:///home/jens/photos/me.png"));
        Assert.Empty(LinuxFileImages.TextsOf([1, 2, 3]));
        // A chunk longer than the file ends the reading.
        Assert.Empty(LinuxFileImages.TextsOf([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0xFF, 0xFF, 0xFF, 0xFF, .. "tEXt"u8, 0, 0, 0, 0]));
    }

    [Fact]
    public async Task There_is_no_preview_panel()
    {
        var images = Images();
        Assert.False(images.CanShowPreview);
        Assert.False(await _ui.Run(() => images.ShowPreview([_xdg.Root])));
        await _ui.Run(images.ClosePreview);
    }

    /// <summary><paramref name="png"/> with a <c>tEXt</c> chunk after its header for each of <paramref name="texts"/>.</summary>
    private static byte[] WithTexts(byte[] png, params (string Key, string Value)[] texts)
    {
        const int AfterHeader = 8 + 25;
        var chunks = new List<byte>();
        foreach (var (key, value) in texts)
        {
            byte[] body = [.. "tEXt"u8, .. Encoding.Latin1.GetBytes(key), 0, .. Encoding.Latin1.GetBytes(value)];
            var number = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, body.Length - 4);
            chunks.AddRange([.. number, .. body]);
            BinaryPrimitives.WriteUInt32BigEndian(number, Crc(body));
            chunks.AddRange(number);
        }
        return [.. png[..AfterHeader], .. chunks, .. png[AfterHeader..]];
    }

    private static uint Crc(byte[] bytes)
    {
        var crc = uint.MaxValue;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }
}
