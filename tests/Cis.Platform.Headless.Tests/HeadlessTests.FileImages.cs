using Cis.Graphics;
using Cis.Testing;

namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    private static Bitmap Square(int side, byte red) =>
        Bitmap.Create(side, side, red, static (pixels, red) =>
        {
            for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (red, 0, 0, 255);
        });

    [Fact]
    public async Task Files_have_drawn_icons_the_tests_own_and_thumbnails_of_what_is_in_them()
    {
        var platform = new HeadlessPlatform();
        async Task<Bitmap?> Given(Task<Bitmap?> asked)
        {
            platform.RunUntil(asked);
            return await asked;
        }
        var folder = Directory.CreateTempSubdirectory("cis-headless-images-");
        try
        {
            var picture = System.IO.Path.Combine(folder.FullName, "wide.png");
            var text = System.IO.Path.Combine(folder.FullName, "a.txt");
            File.WriteAllText(text, "a");
            var pixels = new byte[40 * 20 * 4];
            Array.Fill(pixels, (byte)255);
            File.WriteAllBytes(picture, Png.Encode(40, 20, pixels));

            var images = platform.FileImages;
            var icon = await Given(images.GetIconAsync(text, 32));
            Assert.Equal((32, 32), (icon!.Width, icon.Height));
            Assert.NotEqual(icon.GetPixel(16, 16), (await Given(images.GetIconAsync(picture, 32)))!.GetPixel(16, 16));
            Assert.NotNull(await Given(images.GetIconAsync(folder.FullName, 32)));
            Assert.Null(await Given(images.GetIconAsync(System.IO.Path.Combine(folder.FullName, "gone"), 32)));
            var app = TestPaths.Rooted("/Applications/Notes.app");
            images.SetIcon(app, Square(64, 200));
            Assert.Equal(16, (await Given(images.GetIconAsync(app, 16)))!.Width);

            var thumbnail = await Given(images.GetThumbnailAsync(picture, 20));
            Assert.Equal((20, 10), (thumbnail!.Width, thumbnail.Height));
            Assert.Null(await Given(images.GetThumbnailAsync(text, 20)));
            images.SetThumbnail(text, Square(10, 90));
            Assert.Equal(10, (await Given(images.GetThumbnailAsync(text, 20)))!.Width);
            images.SetThumbnail(picture, null);
            Assert.Null(await Given(images.GetThumbnailAsync(picture, 20)));

            Assert.Throws<ArgumentException>(() => { _ = images.GetIconAsync("a.txt", 32); });
            Assert.Throws<ArgumentOutOfRangeException>(() => { _ = images.GetIconAsync(text, 0); });
            Assert.Throws<ArgumentOutOfRangeException>(() => { _ = images.GetThumbnailAsync(text, IFileImages.LargestSide + 1); });

            Assert.True(images.ShowPreview([text, System.IO.Path.Combine(folder.FullName, "gone"), picture]));
            Assert.Equal([text, picture], images.Previewed);
            images.DismissPreview();
            Assert.Empty(images.Previewed);
            Assert.False(images.ShowPreview([System.IO.Path.Combine(folder.FullName, "gone")]));
            Assert.Throws<ArgumentException>(() => images.ShowPreview([]));
            var none = new HeadlessPlatform(new HeadlessOptions { HasFilePreview = false }).FileImages;
            Assert.False(none.CanShowPreview || none.ShowPreview([text]));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task The_user_chooses_what_opens_files_and_links_and_answers_the_app_asking()
    {
        var note = DefaultAppTarget.Extension(".Note");
        var link = DefaultAppTarget.Scheme("notes");
        Assert.Equal(DefaultAppTarget.Extension("note"), note);
        var platform = new HeadlessPlatform(new HeadlessOptions { DeclaredTargets = [note, link] });
        var apps = platform.DefaultApps;
        async Task<T> Given<T>(Task<T> asked)
        {
            platform.RunUntil(asked);
            return await asked;
        }
        var other = new InstalledApp("Other Notes", "/Applications/Other.app", "com.example.other", IsThisApp: false);
        apps.Set(note, other);
        var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-headless-{Guid.NewGuid():N}.note");
        File.WriteAllText(file, "");
        try
        {
            Assert.Equal(other, await Given(apps.FindForFileAsync(file)));
        }
        finally
        {
            File.Delete(file);
        }
        Assert.Null(await Given(apps.FindForFileAsync(file)));
        Assert.Null(await Given(apps.FindAsync(link)));

        apps.Answer = DefaultAppChange.Refused;
        Assert.Equal(DefaultAppChange.Refused, await Given(apps.MakeDefaultAsync(note)));
        Assert.Equal(other, await Given(apps.FindAsync(note)));
        apps.Answer = DefaultAppChange.Made;
        Assert.Equal(DefaultAppChange.Made, await Given(apps.MakeDefaultAsync(note)));
        Assert.True((await Given(apps.FindAsync(note)))!.IsThisApp);
        // Already its own: made, whatever the user would say.
        apps.Answer = DefaultAppChange.Refused;
        Assert.Equal(DefaultAppChange.Made, await Given(apps.MakeDefaultAsync(note)));
        Assert.Equal([note, note, note], apps.Asked);
        await Assert.ThrowsAsync<InvalidOperationException>(() => apps.MakeDefaultAsync(DefaultAppTarget.Extension("txt")));

        var hidden = new HeadlessPlatform(new HeadlessOptions { FindsDefaultApps = false });
        hidden.DefaultApps.Set(note, other);
        var asked = hidden.DefaultApps.FindAsync(note);
        hidden.RunUntil(asked);
        Assert.Null(await asked);
    }
}
