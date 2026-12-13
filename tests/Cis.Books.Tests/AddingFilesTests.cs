using Cis.Platform;
using Cis.Testing;

namespace Cis.Books.Tests;

/// <summary>Books as files in the library: pasted or dropped from the Finder, and a book's cover copied.</summary>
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

        // With the keyboard in the sidebar too; what was added shows.
        ui.Show("Finished");
        Assert.NotNull(ui.Driver.Focused());
        ui.Platform.Clipboard.Set(new ClipboardContent { Files = [persuasion] });
        Assert.True(ui.Driver.PressShortcut(Key.V));
        ui.WaitUntil(() => Count(ui) == 3);
        Assert.Equal(Shelf.Library, ui.State.Shelf.Peek());

        // Files with no book among them say so.
        ui.Platform.Clipboard.Set(new ClipboardContent { Files = [notes] });
        Assert.True(ui.Driver.PressShortcut(Key.V));
        ui.WaitUntil(() => ui.State.Problem.Peek() is not null);
        Assert.Equal("“notes.txt” isn't an EPUB book or a folder of them.", ui.State.Problem.Peek());
        ui.State.Problem.Value = null;

        // Text alone is not the shelf's to take.
        ui.Platform.Clipboard.SetText("Persuasion");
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
        Assert.Equal(0, Count(ui));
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

    public void Dispose() => _folder.Delete(recursive: true);
}
