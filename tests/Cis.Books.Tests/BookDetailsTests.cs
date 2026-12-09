using Cis.Books.Library;
using Cis.Platform;
using Cis.Testing;

namespace Cis.Books.Tests;

/// <summary>A book's details over the shelf: what they say, putting them away, reading and deleting from them; and the cards of the books being read.</summary>
public sealed class BookDetailsTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-details-");

    private string Library => Path.Combine(_folder.FullName, "Library");

    private string MakeBook(string title, string author, string? description = null, string? publisher = null, string language = "en")
    {
        var builder = new EpubBuilder { Title = title, Identifier = title, Description = description, Language = language };
        builder.Authors.Clear();
        builder.Authors.Add(author);
        builder.Chapter("One", "<p>It begins.</p>");
        if (publisher is not null)
            builder.EditPackage = package => package.Replace("</metadata>", $"<dc:publisher>{publisher}</dc:publisher></metadata>", StringComparison.Ordinal);
        return builder.BuildFile(_folder.FullName, $"{title}.epub");
    }

    private static Book BookTitled(BooksHarness ui, string title) => ui.State.Library.Peek()!.Books.Peek().Single(b => b.Title == title);

    private static bool Showing(BooksHarness ui) => ui.State.Details.Peek() is not null;

    [Fact]
    public void Details_say_what_is_known_of_the_book_and_go_away_by_escape_a_click_beside_them_or_done()
    {
        using var ui = new BooksHarness(Library,
            [MakeBook("Emma", "Jane Austen", "<p>Handsome, clever, <i>and</i> rich &amp; more.</p>", publisher: "John Murray", language: "en-GB")]);
        ui.WaitFor(ui.State.Opening);
        // A single book given opens to read; back to the shelf.
        ui.Click("‹ Library");

        ui.Click("About Emma", AccessibilityRole.Button);
        Assert.True(Showing(ui));
        Assert.True(ui.Has("Not started"));
        Assert.True(ui.Has("John Murray"));
        Assert.True(ui.Has("English"));
        // The description is read as text, its markup gone.
        Assert.True(ui.Has("Handsome, clever, and rich & more."));
        Assert.True(ui.Has("Read"));
        // It is modal: read alone, as a dialog, with the keyboard on it and kept there.
        var dialog = Assert.Single(ui.Nodes(), node => node.Parent is null);
        Assert.Equal(AccessibilityRole.Dialog, dialog.Role);
        Assert.Equal("About Emma", dialog.Label);
        Assert.False(ui.Has("All Books"));
        Assert.Equal("Done", ui.View.Accessibility!.Focused?.Label);
        for (var i = 0; i < 6; i++) ui.Press(Key.Tab);
        Assert.Same(dialog, ui.View.Accessibility!.Focused?.Parent);

        ui.Press(Key.Escape);
        Assert.False(Showing(ui));
        // The keyboard is back on the button that showed it.
        Assert.Equal("About Emma", ui.View.Accessibility!.Focused?.Label);

        ui.Click("About Emma", AccessibilityRole.Button);
        ui.Click(new Point(5, 5));
        Assert.False(Showing(ui));
        // That click didn't reach the sidebar or shelf under it: nothing opened.
        Assert.Null(ui.State.Reading.Peek());

        ui.Click("About Emma", AccessibilityRole.Button);
        ui.Press(Key.Enter);
        Assert.False(Showing(ui));
        Assert.Null(ui.State.Reading.Peek());
    }

    [Fact]
    public void Reading_from_the_details_opens_the_book_where_it_was_left()
    {
        using var ui = new BooksHarness(Library, [MakeBook("Walden", "Henry David Thoreau")]);
        ui.WaitFor(ui.State.Opening);
        var library = ui.State.Library.Peek()!;
        ui.Click("‹ Library");
        ui.Do(() => library.SavePosition(BookTitled(ui, "Walden"), new ReadingPosition(0, 3), 0.4));

        ui.Click("About Walden", AccessibilityRole.Button);
        // It was opened when it was given on the command line.
        Assert.Contains(ui.Nodes(), node => node.Label?.StartsWith("40% · last read ", StringComparison.Ordinal) == true);
        ui.Click("Continue Reading", AccessibilityRole.Button);
        ui.WaitUntil(() => ui.State.Reading.Peek()?.Shown.Peek() is not null);
        Assert.False(Showing(ui));
        Assert.Equal("Walden", ui.State.Reading.Peek()!.Book.Title);
    }

    [Fact]
    public void Deleting_asks_first_and_then_takes_the_book_and_its_file_away()
    {
        using var ui = new BooksHarness(Library, [MakeBook("Emma", "Jane Austen"), MakeBook("Persuasion", "Jane Austen")]);
        ui.WaitFor(ui.State.Opening);
        var library = ui.State.Library.Peek()!;
        var file = library.PathOf(BookTitled(ui, "Emma"));
        Assert.True(File.Exists(file));

        ui.Click("About Emma", AccessibilityRole.Button);
        ui.Click("Delete…", AccessibilityRole.Button);
        Assert.True(ui.Has("Delete “Emma”? Its file and your place in it go too."));
        // Escape takes back the question, not the details.
        ui.Press(Key.Escape);
        Assert.True(Showing(ui));
        Assert.False(ui.Has("Delete “Emma”? Its file and your place in it go too."));
        ui.Click("Delete…", AccessibilityRole.Button);
        ui.Click("Cancel", AccessibilityRole.Button);
        Assert.Equal(2, library.Books.Peek().Length);

        ui.Click("Delete…", AccessibilityRole.Button);
        ui.Click("Delete", AccessibilityRole.Button);
        ui.WaitUntil(() => library.Books.Peek().Length == 1);
        Assert.False(Showing(ui));
        Assert.False(File.Exists(file));
        Assert.Equal(["Persuasion"], ui.Books());
        Assert.True(ui.Has("1 book"));
    }

    [Fact]
    public void Reading_now_shows_a_card_for_each_book_with_how_far_it_is_read()
    {
        using var ui = new BooksHarness(Library, [MakeBook("Emma", "Jane Austen"), MakeBook("Walden", "Henry David Thoreau")]);
        ui.WaitFor(ui.State.Opening);
        var library = ui.State.Library.Peek()!;
        ui.Do(() => Task.WhenAll(library.MarkOpened(BookTitled(ui, "Emma")), library.SavePosition(BookTitled(ui, "Emma"), new ReadingPosition(0, 3), 0.62)));

        ui.Click("Reading Now");
        Assert.Equal(["Emma"], ui.Books());
        // The card reads as what it says: the book, its author and how far it is read.
        Assert.True(ui.Has("Emma, Jane Austen, 62% read"));

        // The card's button opens the book.
        ui.Click("Emma", AccessibilityRole.ListItem);
        ui.WaitUntil(() => ui.State.Reading.Peek()?.Shown.Peek() is not null);
        Assert.Equal("Emma", ui.State.Reading.Peek()!.Book.Title);
    }

    [Fact]
    public void The_details_and_the_reading_now_cards_look_right_in_either_appearance()
    {
        foreach (var scheme in new[] { ColorScheme.Light, ColorScheme.Dark })
        {
            var folder = Path.Combine(_folder.FullName, $"Library-{scheme}");
            using var ui = new BooksHarness(folder,
            [
                MakeBook("Emma", "Jane Austen", "<p>Emma Woodhouse, handsome, clever, and rich, with a comfortable home and happy disposition, seemed to unite some of the best blessings of existence.</p>", publisher: "John Murray"),
                MakeBook("Walden", "Henry David Thoreau"),
            ], size: new Size(820, 560), colorScheme: scheme);
            ui.WaitFor(ui.State.Opening);
            var library = ui.State.Library.Peek()!;
            ui.Do(() => Task.WhenAll(library.MarkOpened(BookTitled(ui, "Emma")), library.SavePosition(BookTitled(ui, "Emma"), new ReadingPosition(0, 3), 0.62)));
            ui.Click("Reading Now");
            var covers = ui.State.Covers!;
            ui.WaitUntil(() => covers.Running == 0);
            var name = scheme == ColorScheme.Dark ? "dark" : "light";
            Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"reading-now-{name}");

            ui.Click("About Emma", AccessibilityRole.Button);
            ui.WaitUntil(() => covers.Running == 0);
            Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"details-{name}");
        }
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
