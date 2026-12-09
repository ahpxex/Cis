using Cis.Books.Library;
using Cis.Platform;

namespace Cis.Books.Tests;

/// <summary>The app as a user sees it, on the headless platform.</summary>
public sealed class BooksAppTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-app-");

    private string Library => Path.Combine(_folder.FullName, "Library");

    private string MakeBook(string title, string author)
    {
        var builder = new EpubBuilder { Title = title, Identifier = title };
        builder.Authors.Clear();
        builder.Authors.Add(author);
        return builder.BuildFile(_folder.FullName, $"{title}.epub");
    }

    [Fact]
    public void It_opens_the_library_in_the_background_and_shows_the_books_it_was_given()
    {
        using (var ui = new BooksHarness(Library, [MakeBook("Emma", "Jane Austen"), MakeBook("Moby Dick", "Herman Melville")]))
        {
            ui.WaitFor(ui.State.Opening);
            Assert.Equal(["Moby Dick", "Emma"], ui.Books());
            Assert.True(ui.Has("Herman Melville"));
        }
        // Opened again, the library still has them.
        using var again = new BooksHarness(Library);
        again.WaitFor(again.State.Opening);
        Assert.Equal(["Moby Dick", "Emma"], again.Books());
    }

    [Fact]
    public void An_empty_library_says_so_and_a_file_that_is_not_a_book_is_told_of()
    {
        var fake = Path.Combine(_folder.FullName, "fake.epub");
        File.WriteAllText(fake, "not a book");
        using var ui = new BooksHarness(Library, [fake]);
        ui.WaitFor(ui.State.Opening);
        Assert.Empty(ui.Books());
        Assert.True(ui.Has("No books yet. Open an EPUB file with Books to add it."));
        Assert.StartsWith("“fake.epub” couldn't be added", ui.State.Problem.Peek(), StringComparison.Ordinal);
        Assert.True(ui.Has("Problem"));
    }

    [Fact]
    public void A_book_the_app_is_opened_with_alone_is_added_and_opened_to_read()
    {
        using var ui = new BooksHarness(Library, [MakeBook("Emma", "Jane Austen")]);
        ui.WaitFor(ui.State.Opening);
        Assert.Equal("It was a dark and stormy night.\n", ui.Find("Emma", AccessibilityRole.TextArea).Value);
        ui.Click("‹ Library");
        Assert.Equal(["Emma"], ui.Books());
    }

    [Fact]
    public void A_book_opens_from_the_shelf_reads_on_into_its_next_part_and_reopens_where_the_reader_left_it()
    {
        var paragraphs = string.Concat(Enumerable.Range(1, 80).Select(i => $"<p>Paragraph {i} of the first part, which goes on for a while.</p>"));
        var file = new EpubBuilder { Title = "Parts", Identifier = "parts" }
            .Chapter("One", $"<h1>One</h1>{paragraphs}")
            .Chapter("Two", "<h1>Two</h1><p>Second part.</p>")
            .BuildFile(_folder.FullName, "parts.epub");
        ReadingPosition left;
        using (var ui = new BooksHarness(Library))
        {
            ui.WaitFor(ui.State.Opening);
            ui.Do(() => ui.State.Import(file));
            ui.Click("Parts", AccessibilityRole.ListItem);
            ui.WaitUntil(() => ui.State.Reading.Peek()?.Shown.Peek() is not null);
            var session = ui.State.Reading.Peek()!;
            var page = ui.Find("Parts", AccessibilityRole.TextArea);
            Assert.StartsWith("One\n", page.Value, StringComparison.Ordinal);
            Assert.True(page.States.HasFlag(AccessibilityStates.Focused));
            Assert.Contains(ui.Nodes(), node => node.Label?.StartsWith("Page 1 of ", StringComparison.Ordinal) == true);

            // From the last page of the first part on into the second, and back to the end of the first.
            ui.Press(Key.End);
            Assert.True(ui.Press(Key.ArrowRight));
            ui.WaitFor(session.Moving);
            Assert.Equal(new ReadingPosition(1, 0), session.Position);
            Assert.StartsWith("Two\n", ui.Find("Parts", AccessibilityRole.TextArea).Value, StringComparison.Ordinal);
            Assert.Contains(ui.Nodes(), node => node.Label == "Page 1 of 1 · Last page in this chapter");
            ui.Press(Key.ArrowLeft);
            ui.WaitFor(session.Moving);
            Assert.Equal(0, session.Position!.Value.Part);
            Assert.Contains(ui.Nodes(), node => node.Label?.EndsWith("Last page in this chapter", StringComparison.Ordinal) == true);
            ui.Press(Key.ArrowLeft);
            left = session.Position!.Value;
            Assert.True(left.Offset > 0, $"{left}");

            ui.Click("‹ Library");
            Assert.Null(ui.State.Reading.Peek());
            Assert.Equal(["Parts"], ui.Books());
            ui.WaitFor(session.LastSave);
        }

        // Opened again in a window of another size, the book opens on the page holding the same place.
        using var again = new BooksHarness(Library, size: new Size(700, 900));
        again.WaitFor(again.State.Opening);
        Assert.Equal(left, Assert.Single(again.State.Library.Peek()!.Books.Peek()).Position.Peek());
        again.Click("Parts", AccessibilityRole.ListItem);
        again.WaitUntil(() => again.State.Reading.Peek()?.Shown.Peek() is not null);
        Assert.Equal(left, again.State.Reading.Peek()!.Position);
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
