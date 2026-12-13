using Cis.Books.Library;
using Cis.Books.Reading;
using Cis.Platform;

namespace Cis.Books.Tests;

/// <summary>Bookmarks as the reader uses them: marking the page shown, finding them in the contents, and taking them away.</summary>
public sealed class BookmarksTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-bookmarks-");

    private string Library => Path.Combine(_folder.FullName, "Library");

    private string MakeBook()
    {
        var paragraphs = string.Concat(Enumerable.Range(1, 60).Select(i => $"<p>Paragraph {i} of the first part, which goes on for a while.</p>"));
        return new EpubBuilder { Title = "Parts", Identifier = "parts" }
            .Chapter("One", $"<h1>One</h1>{paragraphs}")
            .Chapter("Two", "<h1>Two</h1><p>Second part.</p>")
            .BuildFile(_folder.FullName, "parts.epub");
    }

    /// <summary>The app given <paramref name="book"/> to open, as from the command line: open at its first page.</summary>
    private static BooksHarness Open(string library, string book)
    {
        var ui = new BooksHarness(library, [book]);
        ui.WaitFor(ui.State.Opening);
        ui.WaitUntil(() => ui.State.Reading.Peek()?.Shown.Peek() is not null);
        return ui;
    }

    [Fact]
    public void A_page_is_marked_from_the_toolbar_or_with_a_shortcut_found_in_the_contents_and_kept()
    {
        using (var ui = Open(Library, MakeBook()))
        {
            var session = ui.State.Reading.Peek()!;
            ui.WaitUntil(() => ui.Has("Add Bookmark"));
            ui.Click("Add Bookmark");
            ui.WaitUntil(() => session.Bookmarks.Peek().Length == 1);
            var first = session.Bookmarks.Peek()[0];
            Assert.Equal(new ReadingPosition(0, 0), first.Position);
            Assert.StartsWith("One — Paragraph 1 of the first part", first.Excerpt, StringComparison.Ordinal);
            Assert.True(ui.Has("Remove Bookmark"));

            // A page on, it isn't marked; the shortcut marks it.
            ui.Press(Key.ArrowRight);
            Assert.True(ui.Has("Add Bookmark"));
            var place = session.Offset.Peek();
            Assert.True(ui.Press(Key.D, ui.Platform.KeyBindings.ShortcutModifier()));
            ui.WaitUntil(() => session.Bookmarks.Peek().Length == 2);
            Assert.Equal(new ReadingPosition(0, place), session.Bookmarks.Peek()[1].Position);
            Assert.True(ui.Has("Remove Bookmark"));

            // From the next part, the contents list them in reading order and take the reader back to one.
            ui.Press(Key.End);
            ui.Press(Key.ArrowRight);
            ui.WaitFor(session.Moving);
            Assert.Equal(1, session.Position!.Value.Part);
            ui.Click("Contents", AccessibilityRole.ToggleButton);
            Assert.True(ui.Has("Bookmarks"));
            ui.Click($"One: {session.Bookmarks.Peek()[1].Excerpt}");
            ui.WaitFor(session.Moving);
            Assert.Equal(new ReadingPosition(0, place), session.Position);
            Assert.True(ui.Has("Remove Bookmark"));

            // Taken away from the contents.
            ui.Click("Contents", AccessibilityRole.ToggleButton);
            ui.Click($"Remove Bookmark: {first.Excerpt}");
            Assert.Single(session.Bookmarks.Peek());
            ui.Click("Contents", AccessibilityRole.ToggleButton);
            ui.WaitFor(ui.State.Library.Peek()!.Bookmarks(session.Book));
        }

        // Opened again, the book has the one left, at the place the reader was.
        using var again = new BooksHarness(Library);
        again.WaitFor(again.State.Opening);
        again.Click("Parts", AccessibilityRole.ListItem);
        again.WaitUntil(() => again.State.Reading.Peek()?.Shown.Peek() is not null);
        var reopened = again.State.Reading.Peek()!;
        again.WaitUntil(() => reopened.Bookmarks.Peek().Length == 1);
        Assert.True(again.Has("Remove Bookmark"));
        // Unmarked with the toolbar, as it was marked.
        again.Click("Remove Bookmark");
        Assert.Empty(reopened.Bookmarks.Peek());
        Assert.True(again.Has("Add Bookmark"));
    }

    [Fact]
    public void A_marked_page_and_the_bookmarks_in_the_contents_look_right()
    {
        using var ui = Open(Library, MakeBook());
        var session = ui.State.Reading.Peek()!;
        ui.WaitUntil(() => ui.Has("Add Bookmark"));
        ui.Press(Key.ArrowRight);
        ui.Click("Add Bookmark");
        ui.WaitUntil(() => session.Bookmarks.Peek().Length == 1);
        ui.Click("Contents", AccessibilityRole.ToggleButton);
        Cis.Testing.Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "bookmarks-light");
    }

    [Theory]
    [InlineData("One\nTwo  three", 0, "One — Two three")]
    [InlineData("One\u2028Two\n\uFFFC\nThree", 0, "One Two — Three")]
    [InlineData("\nOne", 0, "One")]
    [InlineData("  \uFFFC\u2028Words", 0, "Words")]
    [InlineData("Skip this. Start here", 11, "Start here")]
    [InlineData("", 0, "")]
    public void An_excerpt_is_the_words_from_the_place_on_one_line(string text, int offset, string excerpt) =>
        Assert.Equal(excerpt, ReadingSession.Excerpt(text, offset));

    [Fact]
    public void A_long_excerpt_is_cut_at_a_word_with_an_ellipsis()
    {
        var text = string.Join(' ', Enumerable.Repeat("words", 60));
        var excerpt = ReadingSession.Excerpt(text, 0);
        Assert.True(excerpt.Length <= ReadingSession.ExcerptLength + 1, excerpt);
        Assert.EndsWith("words…", excerpt, StringComparison.Ordinal);
        // One word longer than the excerpt is cut where the excerpt ends.
        Assert.Equal(new string('w', ReadingSession.ExcerptLength) + "…", ReadingSession.Excerpt(new string('w', 200) + " words", 0));
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
