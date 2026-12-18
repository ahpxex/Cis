using Cis.Platform;
using Cis.Testing;
using Cis.UI;
using Cis.UI.Testing;
using static Cis.UI.Testing.Expectations;

namespace Cis.Books.Tests.EndToEnd;

/// <summary>
/// The library as a user meets it, end to end: empty at first, books added every way the app takes them (the Add
/// buttons and their dialogs, a folder, dragged in, pasted, opened from the Finder), the shelf sorted and searched,
/// a book's details and its menu, a book deleted, and the library as it was when the app comes back.
/// </summary>
public sealed class LibraryTests : IDisposable
{
    private readonly ScratchLibrary _scratch = new();

    public void Dispose() => _scratch.Dispose();

    private static Locator Shelf(AppSession ui) => ui.GetByRole(AccessibilityRole.List, "Books").GetByRole(AccessibilityRole.ListItem);

    [Fact]
    public void An_empty_library_says_how_to_add_books_and_takes_the_ones_chosen()
    {
        var emma = _scratch.Book("Emma", "Jane Austen");
        var walden = _scratch.Book("Walden", "Henry David Thoreau");
        using var ui = _scratch.Launch();

        Expect(ui.GetByText("No Books Yet")).ToBeVisible();
        Expect(ui.GetByText("0 books")).ToBeVisible();

        // Called off, the dialog adds nothing.
        ui.GetByRole(AccessibilityRole.Button, "Add Books…").Click();
        Assert.True(ui.View.OpenFileRequest is { AllowMultiple: true });
        ui.View.CancelDialog();
        Expect(ui.GetByText("No Books Yet")).ToBeVisible();

        ui.GetByRole(AccessibilityRole.Button, "Add Books…").Click();
        ui.View.AnswerOpenFiles(emma, walden);
        Expect(ui.GetByText("2 books")).ToBeVisible();
        Expect(Shelf(ui)).ToHaveLabels("Walden", "Emma");
        Expect(ui.GetByRole(AccessibilityRole.ListItem, "All Books, 2")).ToBeSelected();
        Expect(ui.GetByText("No Books Yet")).ToBeHidden();
    }

    [Fact]
    public void A_folder_adds_every_book_in_it_and_in_the_folders_inside()
    {
        var shelf = Path.Combine(_scratch.Files, "Shelf");
        _scratch.Book("Emma", folder: shelf);
        _scratch.Book("Walden", folder: Path.Combine(shelf, "Older"));
        File.WriteAllText(Path.Combine(shelf, "notes.txt"), "not a book");
        using var ui = _scratch.Launch();

        ui.GetByRole(AccessibilityRole.Button, "Add a Folder of Books").Click();
        ui.View.AnswerFolder(shelf);

        Expect(ui.GetByText("2 books")).ToBeVisible();
        ui.GetByRole(AccessibilityRole.RadioButton, "Title").Click();
        Expect(Shelf(ui)).ToHaveLabels("Emma", "Walden");
    }

    [Fact]
    public void Books_dragged_onto_the_window_or_pasted_are_added_and_what_is_not_a_book_is_told_of()
    {
        var emma = _scratch.Book("Emma");
        var walden = _scratch.Book("Walden");
        var notes = Path.Combine(_scratch.Files, "notes.txt");
        File.WriteAllText(notes, "not a book");
        using var ui = _scratch.Launch();
        Expect(ui.GetByText("No Books Yet")).ToBeVisible();

        Assert.Equal(DropEffects.Copy, ui.GetByText("No Books Yet").DropFiles(emma));
        Expect(Shelf(ui)).ToHaveLabels("Emma");

        // Copied in the Finder, pasted in the library.
        ui.Platform.Clipboard.Set(new ClipboardContent { Files = [walden] });
        ui.PressShortcut(Key.V);
        Expect(Shelf(ui)).ToHaveLabels("Walden", "Emma");

        ui.Platform.Clipboard.Set(new ClipboardContent { Files = [notes] });
        ui.PressShortcut(Key.V);
        // Shown under the shelf's title, and read out as it comes.
        Expect(ui.GetByText("“notes.txt”", LabelMatch.Contains)).ToBeVisible();
        Assert.Contains(ui.View.Announcements, said => said.Message.Contains("“notes.txt”", StringComparison.Ordinal) && said.Priority == AnnouncementPriority.Assertive);
    }

    [Fact]
    public void A_book_opened_from_the_Finder_alone_opens_to_read_and_several_go_on_the_shelf()
    {
        var emma = _scratch.Book("Emma");
        var walden = _scratch.Book("Walden");
        var persuasion = _scratch.Book("Persuasion");
        using var ui = _scratch.Launch(open: [emma]);

        Expect(ui.GetByRole(AccessibilityRole.TextArea, "Emma")).ToHaveValue("Chapter 1\nEmma, chapter 1.\n");
        ui.GetByRole(AccessibilityRole.Button, "‹ Library").Click();
        Expect(Shelf(ui)).ToHaveLabels("Emma");

        ui.Platform.OpenFiles(walden, persuasion);
        Expect(Shelf(ui)).ToHaveCount(3);
        Expect(ui.GetByRole(AccessibilityRole.TextArea)).ToBeHidden();
    }

    [Fact]
    public void The_shelf_sorts_by_title_and_author_and_the_search_finds_by_either()
    {
        string[] books = [_scratch.Book("Walden", "Henry David Thoreau"), _scratch.Book("Emma", "Jane Austen"), _scratch.Book("Adam Bede", "George Eliot")];
        using var ui = _scratch.Launch();
        ui.GetByRole(AccessibilityRole.Button, "Add Books…").Click();
        ui.View.AnswerOpenFiles(books);
        Expect(ui.GetByText("3 books")).ToBeVisible();

        ui.GetByRole(AccessibilityRole.RadioButton, "Title").Click();
        Expect(Shelf(ui)).ToHaveLabels("Adam Bede", "Emma", "Walden");
        ui.GetByRole(AccessibilityRole.RadioButton, "Author").Click();
        // Authors go by their last names: Austen, Eliot, Thoreau.
        Expect(Shelf(ui)).ToHaveLabels("Emma", "Adam Bede", "Walden");
        Expect(ui.GetByRole(AccessibilityRole.RadioButton, "Author")).ToBeChecked();

        ui.GetByRole(AccessibilityRole.TextField, "Search Library").Fill("thor");
        Expect(Shelf(ui)).ToHaveLabels("Walden");
        Expect(ui.GetByText("Results for “thor”")).ToBeVisible();
        ui.GetByRole(AccessibilityRole.TextField, "Search Library").Fill("dickens");
        Expect(ui.GetByText("No books in your library", LabelMatch.Prefix)).ToBeVisible();
        Expect(Shelf(ui)).ToHaveCount(0);

        // Escape empties the search, and the shelf is whole again, still by author.
        ui.GetByRole(AccessibilityRole.TextField, "Search Library").Press(Key.Escape);
        Expect(Shelf(ui)).ToHaveLabels("Emma", "Adam Bede", "Walden");
    }

    [Fact]
    public void A_book_s_details_tell_of_it_and_delete_it_after_asking()
    {
        var emma = _scratch.Book("Emma", "Jane Austen", build: book =>
        {
            book.Description = "A comedy of manners.";
            book.Chapter("Volume I", "<h1>Volume I</h1><p>Emma Woodhouse, handsome, clever, and rich.</p>");
        });
        using var ui = _scratch.Launch();
        ui.GetByRole(AccessibilityRole.Button, "Add Books…").Click();
        ui.View.AnswerOpenFiles(emma);

        ui.GetByRole(AccessibilityRole.Button, "About Emma").Click();
        var details = ui.GetByRole(AccessibilityRole.Dialog, "About Emma");
        Expect(details).ToBeVisible();
        Expect(details.GetByText("A comedy of manners.")).ToBeVisible();
        Expect(details.GetByText("Not started")).ToBeVisible();
        Expect(details.GetByRole(AccessibilityRole.Button, "Read")).ToBeVisible();

        // Asked first, and called off, the book stays.
        details.GetByRole(AccessibilityRole.Button, "Delete…").Click();
        Expect(ui.GetByText("Delete “Emma”? Its file and your place in it go too.")).ToBeVisible();
        ui.GetByRole(AccessibilityRole.Button, "Cancel").Click();
        Expect(details.GetByRole(AccessibilityRole.Button, "Delete…")).ToBeFocused();

        details.GetByRole(AccessibilityRole.Button, "Delete…").Click();
        ui.GetByRole(AccessibilityRole.Button, "Delete").Click();
        Expect(details).ToBeHidden();
        Expect(ui.GetByText("No Books Yet")).ToBeVisible();
    }

    [Fact]
    public void A_book_s_menu_reads_it_shows_its_file_and_copies_its_cover()
    {
        var emma = _scratch.Book("Emma", build: book =>
        {
            book.Cover = (Png.Encode(2, 3, [.. Enumerable.Repeat((byte)200, 2 * 3 * 4)]), "image/png");
            book.Chapter("One", "<p>Emma begins.</p>");
        });
        using var ui = _scratch.Launch();
        ui.GetByRole(AccessibilityRole.Button, "Add Books…").Click();
        ui.View.AnswerOpenFiles(emma);
        var book = ui.GetByRole(AccessibilityRole.List, "Books").GetByRole(AccessibilityRole.ListItem, "Emma");

        book.RightClick();
        ui.GetByRole(AccessibilityRole.MenuItem, "Copy Cover").Click();
        ui.WaitUntil(() => ui.Platform.Clipboard.Image is not null);
        Assert.Equal((2, 3), (ui.Platform.Clipboard.Image!.Width, ui.Platform.Clipboard.Image.Height));

        book.RightClick();
        ui.GetByRole(AccessibilityRole.MenuItem, "Show in File Explorer").Click();
        Assert.Single(ui.Platform.RevealedFiles);

        book.RightClick();
        ui.GetByRole(AccessibilityRole.MenuItem, "Read").Click();
        Expect(ui.GetByRole(AccessibilityRole.TextArea, "Emma")).ToHaveValue("Emma begins.\n");
    }

    [Fact]
    public void The_library_is_as_it_was_when_the_app_comes_back()
    {
        string[] books = [_scratch.Book("Emma"), _scratch.Book("Walden")];
        using (var ui = _scratch.Launch())
        {
            ui.GetByRole(AccessibilityRole.Button, "Add Books…").Click();
            ui.View.AnswerOpenFiles(books);
            Expect(ui.GetByText("2 books")).ToBeVisible();
            ui.GetByRole(AccessibilityRole.RadioButton, "Title").Click();
        }
        using var again = _scratch.Launch();
        Expect(again.GetByText("2 books")).ToBeVisible();
        Expect(Shelf(again)).ToHaveLabels("Walden", "Emma");
    }
}
