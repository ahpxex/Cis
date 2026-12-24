using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// The app's files with the system: the file manager, the system's app for a file, the trash, recent documents and
/// the share menu, played by the headless platform.
/// </summary>
public sealed class FileShellTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-ui-shell-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string NewFile(string name)
    {
        var path = System.IO.Path.Combine(_folder.FullName, name);
        File.WriteAllText(path, name);
        return path;
    }

    [Fact]
    public void Before_launch_files_go_nowhere_and_there_are_no_recent_documents()
    {
        var app = new Application();
        var file = NewFile("a.txt");
        Assert.False(app.RevealFile(file));
        Assert.False(app.OpenFile(file));
        Assert.Throws<InvalidOperationException>(() => { _ = app.MoveToTrashAsync(file); });
        Assert.False(app.KeepsRecentDocuments);
        app.AddRecentDocument(file);
        Assert.Empty(app.RecentDocuments);
        Assert.Throws<ArgumentException>(() => app.AddRecentDocument("a.txt"));
    }

    [Fact]
    public void Recent_documents_are_tracked_and_read_again_as_the_app_comes_forward()
    {
        var app = new Application(() => Window("Files", size: new Size(300, 200), content: () => Label("Hello")));
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
        platform.Launch(app);
        Assert.True(app.KeepsRecentDocuments);
        var a = NewFile("a.txt");
        var b = NewFile("b.txt");
        var seen = new List<int>();
        using var watch = new Reactive.Effect(() => seen.Add(app.RecentDocuments.Count));

        app.AddRecentDocument(a);
        app.AddRecentDocument(b);
        Assert.Equal([b, a], app.RecentDocuments);
        Assert.Equal([0, 1, 2], seen);

        // Changed by the system meanwhile (the user's Clear Menu): read as the app comes forward.
        platform.SetActive(false);
        platform.RecentDocuments!.Clear();
        Assert.Equal(2, app.RecentDocuments.Count);
        platform.SetActive(true);
        Assert.Empty(app.RecentDocuments);

        app.AddRecentDocument(a);
        app.ClearRecentDocuments();
        Assert.Empty(app.RecentDocuments);
        Assert.Empty(platform.RecentDocuments.Paths);
    }

    [Fact]
    public async Task The_app_and_its_windows_show_open_and_trash_files_through_the_system()
    {
        Window? window = null;
        var app = new Application(() => window = Window("Files", size: new Size(300, 200), content: () => Label("Hello")));
        var trash = System.IO.Path.Combine(_folder.FullName, "Trash");
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions { TrashFolder = trash }));
        platform.Launch(app);
        var a = NewFile("a.txt");
        var b = NewFile("b.txt");

        Assert.True(app.RevealFile(a));
        Assert.True(window!.RevealFile(b));
        Assert.True(app.OpenFile(a));
        Assert.False(window.OpenFile(System.IO.Path.Combine(_folder.FullName, "gone.txt")));
        Assert.Equal([a, b], platform.RevealedFiles);
        Assert.Equal([a], platform.OpenedFiles);

        var trashed = window.MoveToTrashAsync(a);
        platform.RunUntil(trashed);
        Assert.True(trashed.IsCompletedSuccessfully);
        Assert.Equal(System.IO.Path.Combine(trash, "a.txt"), await trashed);
        Assert.False(File.Exists(a));
    }

    [Fact]
    public async Task Files_are_shown_by_the_systems_icons_and_thumbnails_and_the_app_asks_to_open_its_own()
    {
        var before = new Application();
        var a = NewFile("a.note");
        Assert.Throws<InvalidOperationException>(() => { _ = before.GetFileIconAsync(a, 32); });
        Assert.Throws<InvalidOperationException>(() => { _ = before.FindDefaultAppAsync(a); });
        Assert.False(before.CanPreviewFiles || before.PreviewFiles(a) || before.CanFindDefaultApps);
        before.ClosePreview();

        var note = DefaultAppTarget.Extension("note");
        var app = new Application(() => Window("Files", size: new Size(300, 200), content: () => Label("Hello")));
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions { DeclaredTargets = [note] }));
        platform.Launch(app);
        async Task<T> Given<T>(Task<T> asked)
        {
            platform.RunUntil(asked);
            return await asked;
        }
        Assert.Equal(48, (await Given(app.GetFileIconAsync(a, 48)))!.Width);
        Assert.Null(await Given(app.GetFileThumbnailAsync(a, 48)));
        Assert.True(app.CanPreviewFiles && app.PreviewFiles(a));
        Assert.Equal([a], platform.FileImages.Previewed);
        app.ClosePreview();
        Assert.Empty(platform.FileImages.Previewed);

        Assert.True(app.CanFindDefaultApps);
        Assert.Null(await Given(app.FindDefaultAppAsync(a)));
        Assert.Equal(DefaultAppChange.Made, await Given(app.MakeDefaultAppAsync(note)));
        var opener = await Given(app.FindDefaultAppAsync(a));
        Assert.Equal(HeadlessDefaultApps.ThisApp, opener);
        Assert.Equal(opener, await Given(app.FindDefaultAppAsync(note)));
        Assert.Null(await Given(app.GetAppIconAsync(opener!, 32)));
    }

    [Fact]
    public async Task The_share_menu_points_at_the_anchor_and_tells_the_service_chosen()
    {
        Element? button = null;
        using var ui = new UIHarness(Window("Share", size: new Size(300, 200), content: () =>
        {
            StackPanel(padding: 20, spacing: 8, content: () =>
            {
                Label("A book");
                button = Button("Share");
            });
        }));
        var file = NewFile("Emma.epub");
        Assert.True(ui.Window.SupportsSharing);
        var content = new ShareContent { Text = "Emma", Files = [file] };

        var chosen = ui.Window.ShareAsync(content, button!);
        var request = ui.View.ShareRequest!.Value;
        Assert.Same(content, request.Content);
        Assert.Equal(button!.BoundsInWindow, request.Anchor);
        ui.View.ChooseShareService("AirDrop");
        ui.Platform.RunPending();
        Assert.True(chosen.IsCompletedSuccessfully);
        Assert.Equal("AirDrop", await chosen);

        var other = new Window();
        Assert.Throws<InvalidOperationException>(() => { _ = other.ShareAsync(content, button); });
        Assert.False(other.SupportsSharing);
    }
}
