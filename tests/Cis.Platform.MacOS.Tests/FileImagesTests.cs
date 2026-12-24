using System.Buffers.Binary;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The icons and thumbnails the Mac shows files by, and the apps it opens them with, read from the system as it is;
/// nothing here changes what opens what.
/// </summary>
public sealed class FileImagesTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-images-");

    public FileImagesTests() => Frameworks.EnsureAppKitLoaded();

    public void Dispose() => _folder.Delete(recursive: true);

    private string Write(string name, byte[] content)
    {
        var path = System.IO.Path.Combine(_folder.FullName, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    [Theory]
    [InlineData(16)]
    [InlineData(64)]
    [InlineData(1024)]
    public void A_file_a_folder_and_an_app_have_icons_of_the_size_asked_for(int pixels)
    {
        foreach (var path in (string[])[Write("a.txt", []), _folder.FullName, "/System/Library/CoreServices/Finder.app"])
        {
            var icon = MacFileImages.IconOf(path, pixels);
            Assert.NotNull(icon);
            Assert.Equal((pixels, pixels), (icon.Width, icon.Height));
            // A shape on nothing: drawn in the middle, clear at a corner.
            Assert.True(icon.GetPixel(pixels / 2, pixels / 2).A > 0);
            Assert.True(icon.GetPixel(0, 0).A < 0.1f);
        }
        Assert.Null(MacFileImages.IconOf(System.IO.Path.Combine(_folder.FullName, "gone.txt"), pixels));
    }

    [Fact]
    public async Task A_picture_has_a_thumbnail_of_its_proportions_and_a_folder_none()
    {
        var picture = Write("wide.bmp", Bmp(200, 100, red: 220, green: 40, blue: 30));
        var thumbnail = await MacFileImages.ThumbnailOf(picture, 64).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.NotNull(thumbnail);
        Assert.Equal((64, 32), (thumbnail.Width, thumbnail.Height));
        var middle = thumbnail.GetPixel(32, 16);
        Assert.True(middle.R > 0.7f && middle.G < 0.35f && middle.B < 0.35f, middle.ToString());

        Assert.Null(await MacFileImages.ThumbnailOf(_folder.FullName, 64));
        Assert.Null(await MacFileImages.ThumbnailOf(Write("a.unknowntype", [1, 2, 3]), 64).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_apps_of_a_scheme_and_a_type_are_found_with_their_names_and_ids()
    {
        var browser = MacDefaultApps.Find(DefaultAppTarget.Scheme("https"), null);
        Assert.NotNull(browser);
        Assert.NotEmpty(browser.Name);
        Assert.DoesNotContain(".app", browser.Name, StringComparison.Ordinal);
        Assert.True(Directory.Exists(browser.Path));
        Assert.NotEmpty(browser.Id!);
        Assert.False(browser.IsThisApp);
        Assert.True(MacDefaultApps.Find(DefaultAppTarget.Scheme("https"), browser.Path + "/")!.IsThisApp);

        Assert.NotNull(MacDefaultApps.Find(DefaultAppTarget.Extension("txt"), null));
        Assert.Null(MacDefaultApps.Find(DefaultAppTarget.Extension("no-such-type-of-cis"), null));
        Assert.Null(MacDefaultApps.Find(DefaultAppTarget.Scheme("no-such-scheme-of-cis"), null));
    }

    [Fact]
    public void An_app_opens_what_it_declares()
    {
        Assert.True(MacDefaultApps.Opens(DefaultAppTarget.Extension("txt"), "/System/Applications/TextEdit.app"));
        Assert.False(MacDefaultApps.Opens(DefaultAppTarget.Scheme("mailto"), "/System/Applications/TextEdit.app"));
        Assert.False(MacDefaultApps.Opens(DefaultAppTarget.Scheme("no-such-scheme-of-cis"), "/System/Applications/TextEdit.app"));
    }

    /// <summary>A 24-bit BMP of one color.</summary>
    private static byte[] Bmp(int width, int height, byte red, byte green, byte blue)
    {
        var stride = ((width * 3) + 3) & ~3;
        var file = new byte[54 + (stride * height)];
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(2), file.Length);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(22), height);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(28), 24);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++) (file[54 + (y * stride) + (x * 3)], file[55 + (y * stride) + (x * 3)], file[56 + (y * stride) + (x * 3)]) = (blue, green, red);
        }
        return file;
    }
}
