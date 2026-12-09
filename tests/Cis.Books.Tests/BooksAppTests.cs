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

    public void Dispose() => _folder.Delete(recursive: true);
}
