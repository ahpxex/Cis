using Cis.Testing;
using FilePath = System.IO.Path;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// The icons and thumbnails Explorer shows files by, and the apps Windows opens them with, read from the system as it is:
/// nothing here changes what opens what, or opens Settings.
/// </summary>
public sealed class FileImagesTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-images-");
    private readonly UiThread _ui = new();
    private readonly WinShellWorker _shell = new();
    private readonly WinFileImages _images;

    public FileImagesTests() => _images = new WinFileImages(_ui.Dispatcher, () => _shell);

    public void Dispose()
    {
        _shell.Dispose();
        _ui.Dispose();
        _folder.Delete(recursive: true);
    }

    private string Write(string name, byte[] content)
    {
        var path = FilePath.Combine(_folder.FullName, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    private WinDefaultApps Apps(string? executable, bool registers = false) =>
        new(_ui.Dispatcher, () => _shell, _images, "Cis tests", executable, registers, static target => target.Name == "cisnote");

    [Theory]
    [InlineData(16)]
    [InlineData(48)]
    [InlineData(256)]
    public void A_file_a_folder_and_a_program_have_icons(int pixels)
    {
        foreach (var path in (string[])[Write("a.txt", []), _folder.FullName, FilePath.Combine(Environment.SystemDirectory, "notepad.exe")])
        {
            var icon = _ui.Wait(_images.GetIconAsync(path, pixels), "an icon");
            Assert.NotNull(icon);
            Assert.Equal((pixels, pixels), (icon.Width, icon.Height));
            Assert.True(icon.GetPixel(pixels / 2, pixels / 2).A > 0, path);
            Assert.True(icon.GetPixel(0, 0).A < 0.1f, path);
        }
        Assert.Null(_ui.Wait(_images.GetIconAsync(FilePath.Combine(_folder.FullName, "gone.txt"), pixels), "no icon"));
    }

    [Fact]
    public void A_picture_has_a_thumbnail_of_its_proportions_and_what_has_none_none()
    {
        var pixels = new byte[200 * 100 * 4];
        for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (220, 40, 30, 255);
        var thumbnail = _ui.Wait(_images.GetThumbnailAsync(Write("wide.png", Png.Encode(200, 100, pixels)), 64), "a thumbnail");
        Assert.NotNull(thumbnail);
        Assert.Equal((64, 32), (thumbnail.Width, thumbnail.Height));
        var middle = thumbnail.GetPixel(32, 16);
        Assert.True(middle is { R: > 0.7f, G: < 0.35f, B: < 0.35f, A: 1 }, middle.ToString());

        Assert.Null(_ui.Wait(_images.GetThumbnailAsync(Write("a.cisunknown", [1, 2, 3]), 64), "no thumbnail"));
        Assert.Null(_ui.Wait(_images.GetThumbnailAsync(_folder.FullName, 64), "no thumbnail of a folder"));
        Assert.False(_images.CanShowPreview);
    }

    [Fact]
    public void Pixels_without_alpha_are_opaque_and_straight_ones_are_premultiplied()
    {
        byte[] none = [10, 20, 30, 0, 40, 50, 60, 0];
        WinFileImages.ToPremultipliedRgba(none, hasAlpha: true);
        Assert.Equal([30, 20, 10, 255, 60, 50, 40, 255], none);
        byte[] fewerBits = [10, 20, 30, 7];
        WinFileImages.ToPremultipliedRgba(fewerBits, hasAlpha: false);
        Assert.Equal([30, 20, 10, 255], fewerBits);
        byte[] premultiplied = [64, 0, 128, 128, 0, 0, 0, 0];
        WinFileImages.ToPremultipliedRgba(premultiplied, hasAlpha: true);
        Assert.Equal([128, 0, 64, 128, 0, 0, 0, 0], premultiplied);
        byte[] straight = [255, 0, 128, 128, 0, 0, 0, 0];
        WinFileImages.ToPremultipliedRgba(straight, hasAlpha: true);
        Assert.Equal([64, 0, 128, 128, 0, 0, 0, 0], straight);
    }

    [Fact]
    public void The_apps_of_a_scheme_a_type_and_a_file_are_found_with_a_name()
    {
        var apps = Apps(null);
        var text = _ui.Wait(apps.FindAsync(DefaultAppTarget.Extension("txt")), "the app of .txt");
        Assert.NotNull(text);
        Assert.NotEmpty(text.Name);
        Assert.False(text.IsThisApp);
        Assert.Equal(text, _ui.Wait(apps.FindForFileAsync(Write("a.txt", [])), "the app of a text file"));
        Assert.NotNull(_ui.Wait(apps.GetIconAsync(text, 32), "its icon"));
        TestContext.Current.TestOutputHelper?.WriteLine($"{text}");
        TestContext.Current.TestOutputHelper?.WriteLine($"{_ui.Wait(apps.FindAsync(DefaultAppTarget.Scheme("https")), "the browser")}");
        TestContext.Current.TestOutputHelper?.WriteLine($"{_ui.Wait(apps.FindAsync(DefaultAppTarget.Scheme("ms-settings")), "Settings")}");
        TestContext.Current.TestOutputHelper?.WriteLine($"{_ui.Wait(apps.FindForFileAsync(_folder.FullName), "Explorer")}");
        if (text.Path is not null) Assert.True(_ui.Wait(Apps(text.Path.ToUpperInvariant()).FindAsync(DefaultAppTarget.Extension("txt")), "this app")!.IsThisApp);

        Assert.Null(_ui.Wait(apps.FindAsync(DefaultAppTarget.Extension("cisunknown")), "no app"));
        Assert.Null(_ui.Wait(apps.FindAsync(DefaultAppTarget.Scheme("cis-unknown")), "no app"));
        Assert.Null(_ui.Wait(apps.FindForFileAsync(FilePath.Combine(_folder.FullName, "gone.txt")), "nothing there"));
    }

    [Fact]
    public void What_the_app_doesnt_declare_and_a_run_that_cant_be_opened_or_leaves_the_shell_alone_are_refused()
    {
        var own = DefaultAppTarget.Extension("cisnote");
        Assert.Throws<InvalidOperationException>(() => _ui.Wait(Apps(null, registers: true).MakeDefaultAsync(own), "a refusal"));
        Assert.Throws<InvalidOperationException>(() => _ui.Wait(Apps(@"C:\Notes\Notes.exe", registers: true).MakeDefaultAsync(DefaultAppTarget.Extension("txt")), "a refusal"));
        Assert.Throws<InvalidOperationException>(() => _ui.Wait(Apps(@"C:\Notes\Notes.exe").MakeDefaultAsync(own), "a refusal"));
        Assert.Equal("ms-settings:defaultapps?registeredAppUser=Cis%20%26%20Notes", WinDefaultPrograms.SettingsPage("Cis & Notes").AbsoluteUri);
    }
}
