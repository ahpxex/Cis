using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;

namespace Cis.Books.Tests;

/// <summary>Books as files in the library: pasted, dropped or opened from the Finder, and a book's cover copied.</summary>
public sealed class AddingFilesTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-clipboard-");

    private string Library => Path.Combine(_folder.FullName, "Library");

    private string MakeBook(string title, string author, byte[]? cover = null, string? folder = null)
    {
        var builder = new EpubBuilder { Title = title, Identifier = title, Cover = cover is null ? null : (cover, "image/png") };
        builder.Authors.Clear();
        builder.Authors.Add(author);
        return builder.BuildFile(folder ?? _folder.FullName, $"{title}.epub");
    }

    private static int Count(BooksHarness ui) => ui.State.Library.Peek()!.Books.Peek().Length;

    [Fact]
    public void Books_copied_in_the_Finder_are_added_with_a_paste_and_those_in_folders_copied_with_them()
    {
        var shelf = Directory.CreateDirectory(Path.Combine(_folder.FullName, "Shelf"));
        MakeBook("Walden", "Henry David Thoreau", folder: shelf.FullName);
        var emma = MakeBook("Emma", "Jane Austen");
        var persuasion = MakeBook("Persuasion", "Jane Austen");
        var notes = Path.Combine(_folder.FullName, "notes.txt");
        File.WriteAllText(notes, "not a book");

        using var ui = new BooksHarness(Library);
        ui.WaitFor(ui.State.Opening);
        Assert.Null(ui.Driver.Focused());

        // Copied with their names as text, as the Finder copies them; with nothing focused the window gives the key to
        // its content, the library.
        ui.Platform.Clipboard.Set(new ClipboardContent { Text = "Emma.epub", Files = [emma, notes, shelf.FullName] });
        Assert.True(ui.Driver.PressShortcut(Key.V));
        ui.WaitUntil(() => Count(ui) == 2);
        Assert.Equal(Shelf.Library, ui.State.Shelf.Peek());
        Assert.Equal(["Walden", "Emma"], ui.Books());
        Assert.Null(ui.State.Problem.Peek());

        // With the keyboard in the sidebar too, and from the Edit menu, whose Paste is enabled while there are files
        // to take (Copy has nothing to copy here); what was added shows.
        ui.Show("Finished");
        Assert.NotNull(ui.Driver.Focused());
        ui.Platform.Clipboard.Set(new ClipboardContent { Files = [persuasion] });
        Assert.True(ui.View.IsEditCommandEnabled(EditCommand.Paste));
        Assert.False(ui.View.IsEditCommandEnabled(EditCommand.Copy));
        Assert.True(ui.View.ChooseEditCommand(EditCommand.Paste));
        ui.WaitUntil(() => Count(ui) == 3);
        Assert.Equal(Shelf.Library, ui.State.Shelf.Peek());

        // Files with no book among them say so.
        ui.Platform.Clipboard.Set(new ClipboardContent { Files = [notes] });
        Assert.True(ui.Driver.PressShortcut(Key.V));
        ui.WaitUntil(() => ui.State.Problem.Peek() is not null);
        Assert.Equal("“notes.txt” isn't an EPUB book or a folder of them.", ui.State.Problem.Peek());
        ui.State.Problem.Value = null;

        // Text alone is not the shelf's to take: Paste is disabled, and its shortcut unused.
        ui.Platform.Clipboard.SetText("Persuasion");
        Assert.False(ui.View.IsEditCommandEnabled(EditCommand.Paste));
        Assert.False(ui.Driver.PressShortcut(Key.V));
        ui.Frames();
        Assert.Equal(3, Count(ui));
    }

    [Fact]
    public void Books_dragged_from_the_Finder_are_added_where_dropped_and_a_drop_isnt_taken_under_a_card()
    {
        var shelf = Directory.CreateDirectory(Path.Combine(_folder.FullName, "Shelf"));
        MakeBook("Walden", "Henry David Thoreau", folder: shelf.FullName);
        var emma = MakeBook("Emma", "Jane Austen");
        var notes = Path.Combine(_folder.FullName, "notes.txt");
        File.WriteAllText(notes, "not a book");

        using var ui = new BooksHarness(Library);
        ui.WaitFor(ui.State.Opening);
        ui.Show("Finished");
        var middle = new Point(BooksWindow.DefaultSize.Width / 2, BooksWindow.DefaultSize.Height / 2);

        // Over the window it would be copied in; dropped, the books in it are added and shown.
        var drag = ui.View.DragFiles([emma, notes, shelf.FullName]);
        Assert.Equal(DropEffects.Copy, drag.MoveTo(middle));
        // An outline round the window says where they go.
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "dropping-light");
        Assert.Equal(DropEffects.Copy, drag.Drop());
        ui.WaitUntil(() => Count(ui) == 2);
        Assert.Equal(Shelf.Library, ui.State.Shelf.Peek());
        Assert.Equal(["Walden", "Emma"], ui.Books());

        // Files with no book among them say so.
        drag = ui.View.DragFiles([notes]);
        drag.MoveTo(middle);
        Assert.Equal(DropEffects.Copy, drag.Drop());
        ui.WaitUntil(() => ui.State.Problem.Peek() is not null);
        Assert.Equal("“notes.txt” isn't an EPUB book or a folder of them.", ui.State.Problem.Peek());
        ui.State.Problem.Value = null;

        // A source that only lets them be moved away isn't taken from.
        drag = ui.View.DragFiles([emma], DropEffects.Move);
        Assert.Equal(DropEffects.None, drag.MoveTo(middle));
        drag.Leave();

        // Nor is a drop while a book's details are over the shelf.
        ui.Click("About Emma");
        drag = ui.View.DragFiles([emma]);
        Assert.Equal(DropEffects.None, drag.MoveTo(middle));
        Assert.Equal(DropEffects.None, drag.Drop());
        ui.Frames();
        Assert.Equal(2, Count(ui));
    }

    [Fact]
    public void A_paste_while_typing_is_the_texts_and_adds_no_books()
    {
        var emma = MakeBook("Emma", "Jane Austen");
        using var ui = new BooksHarness(Library);
        ui.WaitFor(ui.State.Opening);

        ui.Platform.Clipboard.Set(new ClipboardContent { Text = "Emma", Files = [emma] });
        ui.Click("Search Library");
        Assert.True(ui.Driver.PressShortcut(Key.V));
        ui.Frames();
        Assert.Equal("Emma", ui.State.Search.Peek());
        // The Edit menu's Paste is the text's too.
        Assert.True(ui.View.ChooseEditCommand(EditCommand.Paste));
        ui.Frames();
        Assert.Equal("EmmaEmma", ui.State.Search.Peek());
        Assert.Equal(0, Count(ui));
    }

    [Fact]
    public void A_book_opened_from_the_Finder_is_added_and_read_whatever_the_window_shows()
    {
        var emma = MakeBook("Emma", "Jane Austen");
        var walden = MakeBook("Walden", "Henry David Thoreau");
        var persuasion = MakeBook("Persuasion", "Jane Austen");

        // The book that launched the app is read once the library is open.
        using var ui = new BooksHarness(Library, opened: [emma]);
        ui.WaitUntil(() => ui.State.Reading.Peek()?.Shown.Peek() is not null);
        Assert.Equal("Emma", ui.State.Reading.Peek()!.Book.Title);
        Assert.Equal(1, Count(ui));

        // Another, while reading: read in its place.
        ui.Platform.OpenFiles(walden);
        ui.WaitUntil(() => ui.State.Reading.Peek() is { Book.Title: "Walden" } session && session.Shown.Peek() is not null);
        Assert.Equal(2, Count(ui));

        // One under a book's details: the card is put away.
        ui.State.CloseBook();
        ui.Frames();
        ui.Show("All Books");
        ui.Click("About Emma");
        Assert.NotNull(ui.State.Details.Peek());
        ui.Platform.OpenFiles(persuasion);
        ui.WaitUntil(() => ui.State.Reading.Peek() is { Book.Title: "Persuasion" } session && session.Shown.Peek() is not null);
        Assert.Null(ui.State.Details.Peek());

        // A book already in the library is read, not added again.
        ui.Platform.OpenFiles(emma);
        ui.WaitUntil(() => ui.State.Reading.Peek() is { Book.Title: "Emma" } session && session.Shown.Peek() is not null);
        Assert.Equal(3, Count(ui));
        Assert.Null(ui.State.Problem.Peek());

        // A file that isn't a book, while reading: said over the page, which stays; and again for the same file.
        var notes = Path.Combine(_folder.FullName, "notes.txt");
        File.WriteAllText(notes, "not a book");
        const string NotABook = "“notes.txt” isn't an EPUB book or a folder of them.";
        for (var i = 0; i < 2; i++)
        {
            ui.Platform.OpenFiles(notes);
            ui.WaitUntil(() => ui.State.Problem.Peek() is not null);
            Assert.Equal(NotABook, ui.Find(NotABook, AccessibilityRole.Group).Label);
            Assert.Equal("Emma", ui.State.Reading.Peek()?.Book.Title);
            ui.Press(Key.Escape);
            ui.Frames();
        }

        // Back in the library the message is under the shelf's title, not over it.
        ui.State.CloseBook();
        ui.Frames();
        var problem = ui.Find(ui.State.Problem.Peek()!, AccessibilityRole.Text).Bounds;
        // The shelf's title, beside the sidebar's item of the same name.
        var title = ui.Driver.FindAll("All Books", AccessibilityRole.Text).Single(node => node.Bounds.Left >= problem.Left).Bounds;
        Assert.True(problem.Top >= title.Bottom, ui.App.MainWindow!.DescribeLayout());
    }

    [Fact]
    public void A_book_the_app_is_started_with_again_is_read_in_the_running_one()
    {
        var walden = MakeBook("Walden", "Henry David Thoreau");
        MakeBook("Emma", "Jane Austen");
        using var ui = new BooksHarness(Library);
        ui.WaitUntil(() => ui.State.Library.Peek() is not null);

        // Started again with a book, by a path relative to where it was started: read here.
        ui.Platform.StartSecondInstance(["--offline", Path.GetFileName(walden)], _folder.FullName);
        ui.WaitUntil(() => ui.State.Reading.Peek() is { Book.Title: "Walden" } session && session.Shown.Peek() is not null);
        Assert.Equal(1, Count(ui));

        // Started again with nothing: the window comes forward, as it is.
        ui.Platform.StartSecondInstance([], _folder.FullName);
        ui.Frames();
        Assert.Equal("Walden", ui.State.Reading.Peek()?.Book.Title);
        Assert.Equal(1, Count(ui));
    }

    [Fact]
    public void The_command_line_names_the_library_and_the_books_from_where_the_app_was_started()
    {
        var someone = TestPaths.Rooted("/Users/someone");
        var line = CommandLine.Parse(["--library", "Scratch", "--offline", "a.epub", TestPaths.Rooted("/books/b.epub"), ""], someone, TestPaths.Rooted("/default"));
        Assert.Equal(Path.Combine(someone, "Scratch"), line.Library);
        Assert.True(line.Offline);
        Assert.Equal([Path.Combine(someone, "a.epub"), TestPaths.Rooted("/books/b.epub")], line.Books);
        Assert.Equal("io.github.ahpxex.cis.books:" + Path.Combine(someone, "Scratch"), line.InstanceId);
        Assert.Equal(TestPaths.Rooted("/default"), CommandLine.Parse([], TestPaths.Rooted("/"), TestPaths.Rooted("/default")).Library);
    }

    [Fact]
    public void Books_opened_together_are_added_to_the_shelf_shown_with_nothing_over_it()
    {
        var shelf = Directory.CreateDirectory(Path.Combine(_folder.FullName, "Shelf"));
        MakeBook("Walden", "Henry David Thoreau", folder: shelf.FullName);
        var emma = MakeBook("Emma", "Jane Austen");
        var persuasion = MakeBook("Persuasion", "Jane Austen");
        var notes = Path.Combine(_folder.FullName, "notes.txt");
        File.WriteAllText(notes, "not a book");

        using var ui = new BooksHarness(Library, imports: [emma]);
        ui.WaitUntil(() => ui.State.Reading.Peek()?.Shown.Peek() is not null);
        ui.State.Search.Value = "Emma";

        // Several, while reading and searching: the book closes, and the library's shelf shows them all.
        ui.Platform.OpenFiles(persuasion, notes);
        ui.WaitUntil(() => Count(ui) == 2);
        Assert.Null(ui.State.Reading.Peek());
        Assert.Equal("", ui.State.Search.Peek());
        Assert.Equal(Shelf.Library, ui.State.Shelf.Peek());
        Assert.Null(ui.State.Browsing.Peek());
        Assert.Equal(["Persuasion", "Emma"], ui.Books());

        // A folder alone is several books, however many it holds: shown on the shelf, none opened.
        ui.Platform.OpenFiles(shelf.FullName);
        ui.WaitUntil(() => Count(ui) == 3);
        Assert.Null(ui.State.Reading.Peek());

        // Files with no book among them say so, and leave the window as it is.
        ui.Show("Finished");
        ui.Platform.OpenFiles(notes);
        ui.WaitUntil(() => ui.State.Problem.Peek() is not null);
        Assert.Equal("“notes.txt” isn't an EPUB book or a folder of them.", ui.State.Problem.Peek());
        Assert.Equal(Shelf.Finished, ui.State.Shelf.Peek());
    }

    [Fact]
    public void A_books_cover_is_copied_as_the_book_has_it_from_its_menu()
    {
        // Larger than the shelf shows it, so a copy of what the shelf drew would be smaller.
        var cover = new byte[600 * 900 * 4];
        for (var i = 0; i < cover.Length; i += 4) (cover[i], cover[i + 1], cover[i + 2], cover[i + 3]) = (40, 90, 160, 255);
        MakeBook("Emma", "Jane Austen", Png.Encode(600, 900, cover));
        MakeBook("Walden", "Henry David Thoreau");

        using var ui = new BooksHarness(Library, imports: [Path.Combine(_folder.FullName, "Emma.epub"), Path.Combine(_folder.FullName, "Walden.epub")]);
        ui.WaitFor(ui.State.Opening);
        ui.WaitUntil(() => Count(ui) == 2);
        ui.Show("All Books");

        // A book without a cover has nothing to copy.
        ui.Driver.Click(ui.Find("Walden", AccessibilityRole.ListItem), button: PointerButtons.Secondary);
        ui.Frames();
        Assert.True(ui.Find("Copy Cover", AccessibilityRole.MenuItem).States.HasFlag(AccessibilityStates.Disabled));
        ui.Press(Key.Escape);

        ui.Driver.Click(ui.Find("Emma", AccessibilityRole.ListItem), button: PointerButtons.Secondary);
        ui.Frames();
        ui.Click("Copy Cover", AccessibilityRole.MenuItem);
        ui.WaitUntil(() => ui.Platform.Clipboard.Image is not null);
        var copied = ui.Platform.Clipboard.Image!;
        Assert.Equal((600, 900), (copied.Width, copied.Height));
        Assert.Equal([40, 90, 160, 255], copied.Pixels[..4].ToArray());
        Assert.Equal(ClipboardFormats.Image, ui.Platform.Clipboard.Formats);
    }

    [Fact]
    public void A_books_file_is_shown_in_the_finder_and_shared_from_its_menu()
    {
        MakeBook("Emma", "Jane Austen");
        MakeBook("Walden", "Henry David Thoreau");
        using var ui = new BooksHarness(Library, imports: [Path.Combine(_folder.FullName, "Emma.epub"), Path.Combine(_folder.FullName, "Walden.epub")]);
        ui.WaitFor(ui.State.Opening);
        ui.WaitUntil(() => Count(ui) == 2);
        ui.Show("All Books");
        var library = ui.State.Library.Peek()!;
        var file = library.PathOf(library.Books.Peek().Single(b => b.Title == "Emma"));

        ui.Driver.Click(ui.Find("Emma", AccessibilityRole.ListItem), button: PointerButtons.Secondary);
        ui.Frames();
        ui.Click("Show in File Explorer", AccessibilityRole.MenuItem);
        Assert.Equal([file], ui.Platform.RevealedFiles);

        // The share menu points at the book the menu was for, which has the keyboard again.
        ui.Driver.Click(ui.Find("Emma", AccessibilityRole.ListItem), button: PointerButtons.Secondary);
        ui.Frames();
        ui.Click("Share…", AccessibilityRole.MenuItem);
        var (content, anchor) = ui.View.ShareRequest!.Value;
        Assert.Equal([file], content.Files);
        // Named after the book, not its hash: what the receiver sees.
        Assert.StartsWith("Emma - ", Path.GetFileName(file), StringComparison.Ordinal);
        Assert.Equal(ui.Find("Emma", AccessibilityRole.ListItem).Bounds, anchor);
        ui.View.DismissShare();
        ui.Frames();
    }

    [Fact]
    public void A_book_dragged_by_its_cover_out_of_the_app_carries_its_file_and_nothing_in_the_app_takes_it()
    {
        MakeBook("Emma", "Jane Austen");
        MakeBook("Walden", "Henry David Thoreau");
        using var ui = new BooksHarness(Library, imports: [Path.Combine(_folder.FullName, "Emma.epub"), Path.Combine(_folder.FullName, "Walden.epub")]);
        ui.WaitFor(ui.State.Opening);
        ui.WaitUntil(() => Count(ui) == 2);
        ui.Show("All Books");
        var library = ui.State.Library.Peek()!;
        var file = library.PathOf(library.Books.Peek().Single(b => b.Title == "Emma"));

        var cover = ui.Find("Emma", AccessibilityRole.ListItem).Bounds;
        var at = new Point(cover.X + (cover.Width / 2), cover.Y + 40);
        ui.Driver.MoveTo(at);
        ui.Driver.Down(at);
        ui.Driver.MoveTo(at with { X = at.X + 30 });
        var session = Assert.IsType<HeadlessDragSession>(ui.Platform.DragSession);
        Assert.Equal([file], session.Start.Content!.Files);
        Assert.Equal((DropEffects.Copy, DropEffects.None), (session.Start.Allowed, session.Start.AllowedWithin));

        // Over the library, which takes books dragged in from the Finder: not this one, already in it.
        var shelf = new Point(cover.Right + 200, cover.Y + 40);
        Assert.Equal(DropEffects.None, session.MoveTo(ui.View, shelf));
        ui.Driver.Up(shelf);
        ui.Frames();
        Assert.True(session.IsEnded);
        Assert.Equal(DropEffects.None, session.Effect);
        Assert.Equal(2, Count(ui));
        // The press that dragged didn't open the book; a click does.
        Assert.Null(ui.State.Reading.Peek());
        ui.Click("Emma", AccessibilityRole.ListItem);
        ui.WaitUntil(() => ui.State.Reading.Peek() is { Book.Title: "Emma" });
    }

    [Fact]
    public void Books_read_are_the_recent_documents_and_open_to_read_again_from_there()
    {
        var emma = MakeBook("Emma", "Jane Austen");
        var walden = MakeBook("Walden", "Henry David Thoreau");
        using var ui = new BooksHarness(Library, opened: [emma]);
        ui.WaitUntil(() => ui.State.Reading.Peek()?.Shown.Peek() is not null);
        ui.Platform.OpenFiles(walden);
        ui.WaitUntil(() => ui.State.Reading.Peek() is { Book.Title: "Walden" } session && session.Shown.Peek() is not null);
        var library = ui.State.Library.Peek()!;
        string PathOf(string title) => library.PathOf(library.Books.Peek().Single(b => b.Title == title));
        // The library's own copies, the latest first.
        Assert.Equal([PathOf("Walden"), PathOf("Emma")], ui.Platform.RecentDocuments!.Paths);

        ui.State.CloseBook();
        ui.Frames();
        ui.Platform.RecentDocuments.Choose(PathOf("Emma"));
        ui.WaitUntil(() => ui.State.Reading.Peek() is { Book.Title: "Emma" } session && session.Shown.Peek() is not null);
        Assert.Equal(2, Count(ui));
        Assert.Equal([PathOf("Emma"), PathOf("Walden")], ui.Platform.RecentDocuments.Paths);
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
