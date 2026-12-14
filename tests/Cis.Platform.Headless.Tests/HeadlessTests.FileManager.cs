namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    [Fact]
    public void Files_are_shown_and_opened_only_when_they_exist_by_their_full_path()
    {
        var folder = Directory.CreateTempSubdirectory("cis-shell-");
        try
        {
            var emma = System.IO.Path.Combine(folder.FullName, "Emma.epub");
            File.WriteAllText(emma, "");
            var platform = new HeadlessPlatform();
            platform.Launch(new RecordingApplication { ViewCount = 0 });

            Assert.True(platform.RevealFile(emma));
            Assert.True(platform.RevealFile(folder.FullName));
            Assert.False(platform.RevealFile(System.IO.Path.Combine(folder.FullName, "gone.epub")));
            Assert.Equal([emma, folder.FullName], platform.RevealedFiles);

            Assert.True(platform.OpenFile(emma));
            Assert.False(platform.OpenFile(System.IO.Path.Combine(folder.FullName, "gone.epub")));
            Assert.Equal([emma], platform.OpenedFiles);
            Assert.Throws<ArgumentException>(() => platform.OpenFile("Emma.epub"));
            Assert.Throws<ArgumentException>(() => platform.RevealFile(""));

            // Nothing to open it with: false, recorded all the same.
            var none = new HeadlessPlatform(new HeadlessOptions { OpensUrls = false });
            none.Launch(new RecordingApplication { ViewCount = 0 });
            Assert.False(none.OpenFile(emma));
            Assert.Equal([emma], none.OpenedFiles);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Moving_to_the_trash_moves_the_item_off_the_ui_thread_renaming_it_as_the_trash_holds_one_already()
    {
        var folder = Directory.CreateTempSubdirectory("cis-trash-");
        try
        {
            var trash = System.IO.Path.Combine(folder.FullName, "Trash");
            var platform = new HeadlessPlatform(new HeadlessOptions { TrashFolder = trash });
            platform.Launch(new RecordingApplication { ViewCount = 0 });
            var notes = System.IO.Path.Combine(folder.FullName, "notes.txt");
            File.WriteAllText(notes, "first");

            var first = platform.MoveToTrashAsync(notes);
            platform.RunUntil(first);
            Assert.Equal(System.IO.Path.Combine(trash, "notes.txt"), Completed(first));
            Assert.False(File.Exists(notes));
            Assert.Equal("first", File.ReadAllText(Completed(first)!));

            // A second of the same name is renamed there; a folder goes as a whole.
            File.WriteAllText(notes, "second");
            var second = platform.MoveToTrashAsync(notes);
            platform.RunUntil(second);
            Assert.Equal(System.IO.Path.Combine(trash, "notes 2.txt"), Completed(second));
            var album = Directory.CreateDirectory(System.IO.Path.Combine(folder.FullName, "Album"));
            File.WriteAllText(System.IO.Path.Combine(album.FullName, "a.png"), "");
            var third = platform.MoveToTrashAsync(album.FullName);
            platform.RunUntil(third);
            Assert.True(File.Exists(System.IO.Path.Combine(trash, "Album", "a.png")));
            Assert.Equal(
                [new HeadlessTrashedItem(notes, Completed(first)!), new HeadlessTrashedItem(notes, Completed(second)!), new HeadlessTrashedItem(album.FullName, Completed(third)!)],
                platform.Trashed);

            // Nothing there fails through the task, and nothing is recorded.
            var gone = platform.MoveToTrashAsync(notes);
            platform.RunUntil(gone);
            Assert.IsType<FileNotFoundException>(gone.Exception?.InnerException);
            Assert.Equal(3, platform.Trashed.Count);
            Assert.Throws<ArgumentException>(() => { _ = platform.MoveToTrashAsync("notes.txt"); });
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Recent_documents_keep_the_latest_first_up_to_the_capacity_and_choosing_one_opens_it()
    {
        var folder = Directory.CreateTempSubdirectory("cis-recent-");
        try
        {
            var paths = new string[4];
            for (var i = 0; i < paths.Length; i++)
            {
                paths[i] = System.IO.Path.Combine(folder.FullName, $"{i}.epub");
                File.WriteAllText(paths[i], "");
            }
            var app = new RecordingApplication { ViewCount = 0 };
            var platform = new HeadlessPlatform(new HeadlessOptions { RecentDocumentCapacity = 3 });
            platform.Launch(app);
            var recent = platform.RecentDocuments!;
            Assert.Same(recent, ((IPlatform)platform).RecentDocuments);
            Assert.Equal(3, recent.Capacity);
            Assert.Empty(recent.Paths);

            recent.Add(paths[0]);
            recent.Add(paths[1]);
            recent.Add(paths[0]);
            Assert.Equal([paths[0], paths[1]], recent.Paths);
            recent.Add(paths[2]);
            recent.Add(paths[3]);
            Assert.Equal([paths[3], paths[2], paths[0]], recent.Paths);
            // Only what exists is listed.
            recent.Add(System.IO.Path.Combine(folder.FullName, "gone.epub"));
            Assert.Equal(3, recent.Paths.Count);
            Assert.Throws<ArgumentException>(() => recent.Add("0.epub"));

            recent.Choose(paths[2]);
            Assert.Equal($"open {paths[2]}", app.Calls[^1]);
            Assert.Throws<InvalidOperationException>(() => recent.Choose(paths[1]));

            recent.Clear();
            Assert.Empty(recent.Paths);
            Assert.Null(new HeadlessPlatform(new HeadlessOptions { RecentDocumentCapacity = null }).RecentDocuments);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_share_menu_waits_for_the_user_and_tells_the_service_chosen_or_nothing()
    {
        var folder = Directory.CreateTempSubdirectory("cis-share-");
        try
        {
            var file = System.IO.Path.Combine(folder.FullName, "Emma.epub");
            File.WriteAllText(file, "");
            var platform = new HeadlessPlatform();
            var app = new RecordingApplication();
            platform.Launch(app);
            var view = platform.Views[0];
            Assert.True(view.SupportsSharing);
            var content = new ShareContent { Text = "Emma", Url = new Uri("https://www.gutenberg.org/ebooks/158"), Files = [file] };

            var chosen = view.ShareAsync(content, new Rect(10, 20, 80, 24));
            Assert.Equal((content, new Rect(10, 20, 80, 24)), view.ShareRequest);
            Assert.Throws<InvalidOperationException>(() => { _ = view.ShareAsync(content, default); });
            view.ChooseShareService("Mail");
            Assert.Null(view.ShareRequest);
            // Told as posted work, as on a real backend.
            Assert.False(chosen.IsCompleted);
            platform.RunPending();
            Assert.Equal("Mail", Completed(chosen));

            var dismissed = view.ShareAsync(new ShareContent { Text = "Emma" }, default);
            view.DismissShare();
            platform.RunPending();
            Assert.Null(Completed(dismissed));
            Assert.Throws<InvalidOperationException>(view.DismissShare);

            // Closing the view takes the menu with it; what is shared must be something, and what exists.
            var closed = view.ShareAsync(new ShareContent { Files = [file] }, default);
            Assert.Throws<ArgumentException>(() => { _ = view.ShareAsync(new ShareContent(), default); });
            Assert.Throws<ArgumentException>(() => { _ = view.ShareAsync(new ShareContent { Url = new Uri("ebooks/158", UriKind.Relative) }, default); });
            Assert.Throws<ArgumentException>(() => { _ = view.ShareAsync(new ShareContent { Files = [System.IO.Path.Combine(folder.FullName, "gone")] }, default); });
            view.Dispose();
            platform.RunPending();
            Assert.Null(Completed(closed));

            // Without sharing, nothing is offered.
            var none = new HeadlessPlatform(new HeadlessOptions { SupportsSharing = false });
            none.Launch(new RecordingApplication());
            Assert.False(none.Views[0].SupportsSharing);
            Assert.Null(Completed(none.Views[0].ShareAsync(content, default)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
