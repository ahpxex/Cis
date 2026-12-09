using System.Text;

namespace Cis.Platform.Headless.Tests;

/// <summary>The file dialog of the platform contract (<see cref="IPlatformView.OpenFilesAsync"/>), as the headless backend fakes it.</summary>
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
        view.CancelOpenFiles();
        Assert.False(first.IsCompleted);
        platform.RunPending();
        Assert.Empty(Completed(first));

        Assert.Throws<InvalidOperationException>(view.CancelOpenFiles);
        var second = view.OpenFilesAsync(new OpenFileOptions());
        Assert.NotNull(view.OpenFileRequest);
        view.CancelOpenFiles();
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
        view.CancelOpenFiles();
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
}
