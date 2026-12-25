using System.Text;
using Cis.Testing;

namespace Cis.Platform.Headless.Tests;

/// <summary>
/// The file dialogs of the platform contract (<see cref="IPlatformView.OpenFilesAsync"/>, <see cref="IPlatformView.SaveFileAsync"/>,
/// <see cref="IPlatformView.OpenFoldersAsync"/>), as the headless backend fakes them.
/// </summary>
public partial class HeadlessTests
{
    private static readonly OpenFileOptions s_books = new()
    {
        Title = "Add Books",
        AllowMultiple = true,
        FileTypes = [new FileType("EPUB book", ["epub"])],
    };

    /// <summary>The result of a task that must have completed by now.</summary>
    private static T Completed<T>(Task<T> task)
    {
        Assert.True(task.IsCompletedSuccessfully, $"The task is {task.Status}, not completed.");
        return task.Result;
    }

    /// <summary>A folder of files with the names given, each holding its own name; deleted when disposed.</summary>
    private sealed class TempFiles : IDisposable
    {
        public TempFiles(params string[] names)
        {
            Folder = Directory.CreateTempSubdirectory("cis-headless-").FullName;
            Paths = [.. names.Select(name => System.IO.Path.Combine(Folder, name))];
            foreach (var path in Paths) File.WriteAllText(path, System.IO.Path.GetFileName(path));
        }

        public string Folder { get; }

        public string[] Paths { get; }

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }

    [Fact]
    public void A_file_dialog_takes_the_keyboard_and_gives_the_chosen_files_to_the_code_awaiting_them_as_posted_work()
    {
        using var temp = new TempFiles("Moby Dick.epub", "Emma.EPUB");
        var (platform, view, handler) = Open();
        platform.RenderFrames();
        view.SetFocus(true);
        handler.Calls.Clear();

        IReadOnlyList<PickedFile>? chosen = null;
        var thread = -1;
        async Task Choose()
        {
            chosen = await view.OpenFilesAsync(s_books);
            thread = Environment.CurrentManagedThreadId;
        }
        // As app code, which runs on the UI thread: posted, so the await continues there.
        platform.Dispatcher.Post(() => _ = Choose());
        platform.RunPending();
        Assert.Same(s_books, view.OpenFileRequest);
        Assert.False(view.IsFocused);
        Assert.Equal(["focus False"], handler.Calls);

        view.AnswerOpenFiles(temp.Paths);
        Assert.Null(view.OpenFileRequest);
        Assert.True(view.IsFocused);
        Assert.Equal(["focus False", "focus True"], handler.Calls);
        // The answer arrives in posted work: nothing of the code awaiting it ran inside the answer.
        Assert.Null(chosen);
        platform.RunPending();
        Assert.NotNull(chosen);
        Assert.Equal(Environment.CurrentManagedThreadId, thread);
        Assert.Equal(temp.Paths, chosen.Select(file => file.Path));
        Assert.Equal(["Moby Dick.epub", "Emma.EPUB"], chosen.Select(file => file.Name));
        using var reader = new StreamReader(chosen[1].OpenRead());
        Assert.Equal("Emma.EPUB", reader.ReadToEnd());
    }

    [Fact]
    public void A_cancelled_file_dialog_chooses_nothing_and_another_may_follow()
    {
        var (platform, view, _) = Open();
        var first = view.OpenFilesAsync(new OpenFileOptions());
        Assert.Throws<InvalidOperationException>(() => { _ = view.OpenFilesAsync(new OpenFileOptions()); });
        view.CancelDialog();
        Assert.False(first.IsCompleted);
        platform.RunPending();
        Assert.Empty(Completed(first));

        Assert.Throws<InvalidOperationException>(view.CancelDialog);
        var second = view.OpenFilesAsync(new OpenFileOptions());
        Assert.NotNull(view.OpenFileRequest);
        view.CancelDialog();
        platform.RunPending();
        Assert.Empty(Completed(second));
    }

    [Fact]
    public void A_file_dialog_refuses_answers_a_real_one_could_not_give()
    {
        using var temp = new TempFiles("a.epub", "b.epub", "notes.txt");
        var (_, view, _) = Open();
        Assert.Throws<InvalidOperationException>(() => view.AnswerOpenFiles(temp.Paths[0]));

        _ = view.OpenFilesAsync(s_books with { AllowMultiple = false });
        Assert.Throws<InvalidOperationException>(() => view.AnswerOpenFiles(temp.Paths[0], temp.Paths[1]));
        Assert.Throws<InvalidOperationException>(() => view.AnswerOpenFiles(temp.Paths[2]));
        Assert.Throws<InvalidOperationException>(() => view.AnswerOpenFiles(System.IO.Path.Combine(temp.Folder, "missing.epub")));
        Assert.Throws<InvalidOperationException>(() => view.AnswerOpenFiles("relative.epub"));
        Assert.Throws<InvalidOperationException>(() => view.AnswerOpenFiles(temp.Folder + ".epub"));
        Assert.Throws<InvalidOperationException>(() => view.AnswerOpenFiles(Array.Empty<string>()));
        // None of those closed it.
        Assert.NotNull(view.OpenFileRequest);
        view.AnswerOpenFiles(temp.Paths[1]);
        Assert.Null(view.OpenFileRequest);
    }

    [Fact]
    public void A_file_dialog_answered_with_content_gives_files_without_a_path()
    {
        var (platform, view, _) = Open();
        var chosen = view.OpenFilesAsync(s_books);
        var opened = 0;
        view.AnswerOpenFiles(new PickedFile("Shared.epub", () =>
        {
            opened++;
            return new MemoryStream(Encoding.UTF8.GetBytes("content"));
        }));
        platform.RunPending();
        var file = Assert.Single(Completed(chosen));
        Assert.Null(file.Path);
        Assert.Equal("Shared.epub", file.Name);
        for (var i = 0; i < 2; i++)
        {
            using var reader = new StreamReader(file.OpenRead());
            Assert.Equal("content", reader.ReadToEnd());
        }
        Assert.Equal(2, opened);
    }

    [Fact]
    public void A_view_with_a_file_dialog_up_takes_no_pointer_input_and_gets_the_keyboard_back_only_if_its_window_has_it()
    {
        var (platform, view, handler) = Open();
        view.SetFocus(true);
        _ = view.OpenFilesAsync(new OpenFileOptions());
        Assert.Throws<InvalidOperationException>(() => view.SendPointer(new PointerEvent(PointerEventKind.Move, PointerType.Mouse, 1, new Point(1, 1),
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, 0, TimeSpan.Zero, 0)));
        Assert.Throws<InvalidOperationException>(() => view.SendScroll(default));
        Assert.Throws<InvalidOperationException>(() => view.SendKey(default));
        handler.Calls.Clear();

        // Another window is activated while the dialog is up, then this one again: the dialog keeps the keyboard.
        view.SetFocus(false);
        view.SetFocus(true);
        Assert.Empty(handler.Calls);
        view.SetFocus(false);
        view.CancelDialog();
        Assert.Empty(handler.Calls);
        view.SetFocus(true);
        Assert.Equal(["focus True"], handler.Calls);
        platform.RunPending();
    }

    [Fact]
    public void A_view_closing_with_its_file_dialog_up_chooses_nothing()
    {
        var (platform, view, handler) = Open();
        view.SetFocus(true);
        handler.Calls.Clear();
        var chosen = view.OpenFilesAsync(new OpenFileOptions());
        view.Dispose();
        Assert.Null(view.OpenFileRequest);
        Assert.Equal(["focus False", "closed"], handler.Calls);
        platform.RunPending();
        Assert.Empty(Completed(chosen));
        Assert.Throws<ObjectDisposedException>(() => { _ = view.OpenFilesAsync(new OpenFileOptions()); });
    }

    [Fact]
    public void File_types_match_names_by_extension_without_regard_to_case()
    {
        var type = new FileType("Book", ["epub", "kepub"]);
        Assert.True(type.Matches("a.epub"));
        Assert.True(type.Matches("/books/A.EPUB"));
        Assert.True(type.Matches("x.kepub"));
        Assert.False(type.Matches("a.epub.zip"));
        Assert.False(type.Matches("epub"));
        Assert.False(type.Matches("a."));
        Assert.Throws<ArgumentException>(() => new FileType("Book", []));
        Assert.Throws<ArgumentException>(() => new FileType("Book", [".epub"]));
        Assert.Throws<ArgumentException>(() => new FileType("Book", [""]));
        Assert.Throws<ArgumentException>(() => new FileType("Book", ["a/b"]));
        Assert.Throws<ArgumentException>(() => new PickedFile("relative.epub"));
    }

    private static readonly SaveFileOptions s_export = new()
    {
        Title = "Export",
        SuggestedName = "Reminders.json",
        FileTypes = [new FileType("JSON", ["json"])],
    };

    [Fact]
    public void A_save_dialog_takes_the_keyboard_and_gives_where_to_save_as_posted_work_writing_nothing()
    {
        using var temp = new TempFiles("Old.json");
        var (platform, view, handler) = Open();
        view.SetFocus(true);
        handler.Calls.Clear();
        var saved = view.SaveFileAsync(s_export);
        Assert.Same(s_export, view.SaveFileRequest);
        Assert.True(view.IsDialogUp);
        Assert.Null(view.OpenFileRequest);
        Assert.Equal(["focus False"], handler.Calls);
        Assert.Throws<InvalidOperationException>(() => { _ = view.OpenFoldersAsync(new OpenFolderOptions()); });

        // A file there already: the dialog asked the user, who chose to replace it. Nothing is written yet.
        view.AnswerSaveFile(temp.Paths[0]);
        Assert.False(view.IsDialogUp);
        Assert.Equal(["focus False", "focus True"], handler.Calls);
        Assert.False(saved.IsCompleted);
        platform.RunPending();
        var destination = Completed(saved);
        Assert.NotNull(destination);
        Assert.Equal(temp.Paths[0], destination.Path);
        Assert.Equal("Old.json", destination.Name);
        Assert.Equal("Old.json", File.ReadAllText(temp.Paths[0]));

        // Writing empties the file first.
        using (var writer = new StreamWriter(destination.OpenWrite())) writer.Write("{}");
        Assert.Equal("{}", File.ReadAllText(temp.Paths[0]));
        var fresh = new SaveDestination(System.IO.Path.Combine(temp.Folder, "New.json"));
        using (var writer = new StreamWriter(fresh.OpenWrite())) writer.Write("[]");
        Assert.Equal("[]", File.ReadAllText(fresh.Path!));
    }

    [Fact]
    public void A_save_dialog_refuses_answers_a_real_one_could_not_give_and_cancelling_saves_nowhere()
    {
        using var temp = new TempFiles("notes.txt");
        var (platform, view, _) = Open();
        Assert.Throws<InvalidOperationException>(() => view.AnswerSaveFile(System.IO.Path.Combine(temp.Folder, "a.json")));
        var saved = view.SaveFileAsync(s_export);
        Assert.Throws<InvalidOperationException>(() => view.AnswerSaveFile(System.IO.Path.Combine(temp.Folder, "a.txt")));
        Assert.Throws<InvalidOperationException>(() => view.AnswerSaveFile(System.IO.Path.Combine(temp.Folder, "missing", "a.json")));
        Assert.Throws<InvalidOperationException>(() => view.AnswerSaveFile("relative.json"));
        Assert.Throws<InvalidOperationException>(() => view.AnswerSaveFile(temp.Folder));
        Assert.Throws<InvalidOperationException>(() => view.AnswerOpenFiles(temp.Paths[0]));
        Assert.Throws<InvalidOperationException>(() => view.AnswerFolder(temp.Folder));
        Assert.NotNull(view.SaveFileRequest);
        view.CancelDialog();
        platform.RunPending();
        Assert.Null(Completed(saved));

        // Content a system hands out without a path: written through the stream it opens.
        saved = view.SaveFileAsync(s_export);
        var written = new MemoryStream();
        view.AnswerSaveFile(new SaveDestination("Shared.json", () => written));
        platform.RunPending();
        var destination = Completed(saved);
        Assert.Null(destination?.Path);
        Assert.Same(written, destination?.OpenWrite());
    }

    [Fact]
    public void A_folder_dialog_gives_folders_that_exist_or_none()
    {
        using var temp = new TempFiles("inside.txt");
        var (platform, view, handler) = Open();
        view.SetFocus(true);
        handler.Calls.Clear();
        var options = new OpenFolderOptions { Title = "Add a Folder" };
        var picked = view.OpenFoldersAsync(options);
        Assert.Same(options, view.OpenFolderRequest);
        Assert.Equal(["focus False"], handler.Calls);
        Assert.Throws<InvalidOperationException>(() => view.AnswerFolder(temp.Paths[0]));
        Assert.Throws<InvalidOperationException>(() => view.AnswerFolder(System.IO.Path.Combine(temp.Folder, "missing")));
        Assert.Throws<InvalidOperationException>(() => view.AnswerFolder(temp.Folder, TestPaths.Rooted("/")));
        Assert.Throws<InvalidOperationException>(() => view.AnswerFolder());
        Assert.Throws<InvalidOperationException>(() => view.AnswerSaveFile(System.IO.Path.Combine(temp.Folder, "a.json")));
        view.AnswerFolder(temp.Folder + System.IO.Path.DirectorySeparatorChar);
        Assert.Equal(["focus False", "focus True"], handler.Calls);
        platform.RunPending();
        var folder = Assert.Single(Completed(picked));
        Assert.Equal(temp.Folder, folder.Path);
        Assert.Equal(System.IO.Path.GetFileName(temp.Folder), folder.Name);

        picked = view.OpenFoldersAsync(options with { AllowMultiple = true, AcceptLabel = "Add", ShowsHiddenFiles = true });
        view.AnswerFolder(temp.Folder, TestPaths.Rooted("/"));
        platform.RunPending();
        Assert.Equal([temp.Folder, TestPaths.Rooted("/")], Completed(picked).Select(f => f.Path));

        picked = view.OpenFoldersAsync(options);
        view.Dispose();
        Assert.False(view.IsDialogUp);
        platform.RunPending();
        Assert.Empty(Completed(picked));
        Assert.Throws<ObjectDisposedException>(() => { _ = view.SaveFileAsync(s_export); });
        Assert.Equal(TestPaths.Rooted("/"), new PickedFolder(TestPaths.Rooted("/")).Name);
        Assert.Throws<ArgumentException>(() => new SaveDestination(TestPaths.Rooted("/tmp/")));
    }
}
