using Cis.Books.Reading;
using Cis.Platform;

namespace Cis.Books.Tests;

/// <summary>Searching an open book from the reader: typed or asked for, kept in the library's index the first time, and gone to.</summary>
public sealed class BookSearchTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-search-");

    private string Library => Path.Combine(_folder.FullName, "Library");

    private string MakeBook()
    {
        var filler = string.Concat(Enumerable.Range(1, 40).Select(i => $"<p>Paragraph {i} of the first part, which goes on for a while.</p>"));
        return new EpubBuilder { Title = "Parts", Identifier = "parts" }
            .Chapter("One", $"<h1>One</h1>{filler}<p>They met at the Café de Flore on a grey morning.</p>")
            .Chapter("Two", "<h1>Two</h1><p>Back at the cafe, nothing had changed. A naïve hope, she thought, and ordered.</p>")
            .Chapter("Three", "<h1>Three</h1><p>The end of it all.</p>")
            .BuildFile(_folder.FullName, "parts.epub");
    }

    /// <summary>The app given <paramref name="book"/> to open, as from the command line, with its search open.</summary>
    private static (BooksHarness Ui, ReadingSession Session) OpenSearch(string library, string book, bool weights = false)
    {
        var ui = new BooksHarness(library, [book], weights: weights);
        ui.WaitFor(ui.State.Opening);
        ui.WaitUntil(() => ui.State.Reading.Peek()?.Shown.Peek() is not null);
        ui.Click("Search Book", AccessibilityRole.Button);
        return (ui, ui.State.Reading.Peek()!);
    }

    /// <summary>Types <paramref name="text"/> into the focused box and lets the typing pause pass, then waits for the search.</summary>
    private static void TypeAndPause(BooksHarness ui, BookSearch search, string text)
    {
        ui.View.SendText(text);
        ui.Frames();
        ui.Platform.AdvanceTime(BookSearch.TypingPause);
        ui.WaitUntil(() => !search.Searching.Peek());
    }

    [Fact]
    public void Typing_searches_the_book_once_it_pauses_and_a_match_found_is_gone_to()
    {
        var (ui, session) = OpenSearch(Library, MakeBook());
        using var _ = ui;
        var search = session.Search;
        var library = ui.State.Library.Peek()!;
        Assert.False(Wait(ui, library.HasText(session.Book)));

        // Nothing is searched for while typing goes on.
        ui.View.SendText("caf");
        ui.Frames();
        ui.Platform.AdvanceTime(BookSearch.TypingPause / 2);
        ui.Platform.RunPending();
        Assert.Equal("", search.Searched.Peek());
        TypeAndPause(ui, search, "e");

        // The first search keeps the book's text; the places come in reading order, whatever the case or accents.
        Assert.Equal("cafe", search.Searched.Peek());
        Assert.True(Wait(ui, library.HasText(session.Book)));
        var hits = search.Hits.Peek();
        Assert.Equal(2, hits.Length);
        Assert.Equal(("Café", "One"), (hits[0].Match, hits[0].Where));
        // The words around each, within its paragraph.
        Assert.Equal(("They met at the ", " de Flore on a grey morning."), (hits[0].Before, hits[0].After));
        Assert.Equal(("cafe", "Two", "Back at the "), (hits[1].Match, hits[1].Where, hits[1].Before));
        Assert.True(ui.Has("2 matches"));

        // A match is gone to, the search staying open for the next.
        ui.Click($"Two: {hits[1].Before}{hits[1].Match}{hits[1].After}");
        ui.WaitFor(session.Moving);
        Assert.Equal(hits[1].Position, session.Position);
        Assert.Equal(1, session.Position!.Value.Part);
        Assert.True(ui.Has("Matches"));

        // Asked for with Return, a search finds a word in another form; the text kept is used again.
        ui.View.SendText("NAIVE", new TextRange(0, 4));
        Assert.True(ui.Press(Key.Enter));
        ui.WaitUntil(() => !search.Searching.Peek());
        Assert.Equal("naïve", Assert.Single(search.Hits.Peek()).Match);
        Assert.True(ui.Has("1 match"));

        // Escape clears the words, as in any search field, and again puts the search away.
        ui.Press(Key.Escape);
        Assert.Equal("", search.Query.Peek());
        Assert.True(ui.Has("Matches"));
        ui.Press(Key.Escape);
        Assert.False(ui.Has("Matches"));
    }

    [Fact]
    public void A_short_query_finds_its_places_in_every_part_and_one_not_in_the_book_says_so()
    {
        var (ui, session) = OpenSearch(Library, MakeBook());
        using var _ = ui;
        var search = session.Search;

        // Two characters: too short for the index to narrow, so each part is looked through.
        TypeAndPause(ui, search, "HA");
        Assert.Equal([1, 1], search.Hits.Peek().Select(hit => hit.Position.Part).ToArray());
        Assert.Equal(["ha", "ha"], search.Hits.Peek().Select(hit => hit.Match).ToArray());

        ui.View.SendText("unicorn", new TextRange(0, 2));
        ui.Frames();
        ui.Platform.AdvanceTime(BookSearch.TypingPause);
        ui.WaitUntil(() => !search.Searching.Peek());
        Assert.Empty(search.Hits.Peek());
        Assert.True(ui.Has("No matches for “unicorn”"));

        // Cleared, the search shows nothing.
        ui.View.SendText("", new TextRange(0, 7));
        ui.Frames();
        ui.Platform.AdvanceTime(BookSearch.TypingPause);
        ui.WaitUntil(() => !search.Searching.Peek());
        Assert.Equal("", search.Searched.Peek());
        Assert.False(ui.Has("No matches for “unicorn”"));
    }

    [Theory]
    [InlineData("cafe")]
    [InlineData("CAFÉ")]
    [InlineData("ｃａｆｅ")]
    public void A_word_is_found_whatever_its_width_accents_or_the_invisible_characters_inside_it(string query)
    {
        var book = new EpubBuilder { Title = "Forms", Identifier = "forms" }
            .Chapter("One", "<p>A caf\u00ADe with a soft hyphen.</p><p>A full-width ＣＡＦＥ sign.</p>")
            .Chapter("Two", "<p>A cafe\u0301 with its accent apart, then カフェ and ｶﾌｪ.</p>")
            .BuildFile(_folder.FullName, "forms.epub");
        var (ui, session) = OpenSearch(Library, book);
        using var _ = ui;
        TypeAndPause(ui, session.Search, query);
        Assert.Equal(["caf\u00ADe", "ＣＡＦＥ", "cafe\u0301"], session.Search.Hits.Peek().Select(hit => hit.Match).ToArray());

        // Kana is found in either form, as the index has it.
        ui.View.SendText("かふぇ", new TextRange(0, query.Length));
        ui.Frames();
        ui.Platform.AdvanceTime(BookSearch.TypingPause);
        ui.WaitUntil(() => !session.Search.Searching.Peek());
        Assert.Equal(["カフェ", "ｶﾌｪ"], session.Search.Hits.Peek().Select(hit => hit.Match).ToArray());
    }

    [Fact]
    public void A_book_with_more_places_than_are_shown_says_so()
    {
        var words = string.Concat(Enumerable.Range(0, BookSearch.MaxHits + 5).Select(i => $"<p>word {i}</p>"));
        var book = new EpubBuilder { Title = "Words", Identifier = "words" }.Chapter("All", words).BuildFile(_folder.FullName, "words.epub");
        var (ui, session) = OpenSearch(Library, book);
        using var _ = ui;
        TypeAndPause(ui, session.Search, "word");
        Assert.Equal(BookSearch.MaxHits, session.Search.Hits.Peek().Length);
        Assert.True(session.Search.HasMore.Peek());
        Assert.True(ui.Has($"The first {BookSearch.MaxHits} matches"));
    }

    [Fact]
    public void A_book_taken_out_of_the_library_takes_its_kept_text_with_it()
    {
        var (ui, session) = OpenSearch(Library, MakeBook());
        using var _ = ui;
        TypeAndPause(ui, session.Search, "cafe");
        var library = ui.State.Library.Peek()!;
        var book = session.Book;
        Assert.True(Wait(ui, library.HasText(book)));
        Assert.Equal([0, 1], Wait(ui, library.TextHolding(book, "cafe")).Select(part => part.Part).ToArray());

        // Escape clears the words, and again puts the search away.
        ui.Press(Key.Escape);
        ui.Press(Key.Escape);
        ui.Click("‹ Library", AccessibilityRole.Button);
        Assert.Null(ui.State.Reading.Peek());
        ui.WaitFor(library.Delete(book));
        Assert.False(Wait(ui, library.HasText(book)));
        Assert.Empty(Wait(ui, library.TextHolding(book, "cafe")));
        Assert.Empty(Wait(ui, library.TextHolding(book, "c")));
    }

    [Fact]
    public void The_search_and_its_matches_look_right()
    {
        var (ui, session) = OpenSearch(Library, MakeBook());
        using var _ = ui;
        TypeAndPause(ui, session.Search, "cafe");
        Cis.Testing.Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "book-search-light");
    }

    /// <summary>Set in a face with every weight, the words found stand out in bold among those around them.</summary>
    [Fact]
    public void The_words_found_are_bold_in_the_list_of_places()
    {
        var (ui, session) = OpenSearch(Library, MakeBook(), weights: true);
        using var _ = ui;
        TypeAndPause(ui, session.Search, "cafe");
        Cis.Testing.Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "book-search-bold-light");
    }

    [Fact]
    public void The_place_gone_to_is_marked_on_its_page_more_strongly_than_the_others()
    {
        var paragraphs = string.Concat(Enumerable.Range(1, 6).Select(i => $"<p>At the cafe, morning {i}: the cafe was quiet.</p>"));
        var book = new EpubBuilder { Title = "Cafes", Identifier = "cafes" }.Chapter("One", $"<h1>One</h1>{paragraphs}").BuildFile(_folder.FullName, "cafes.epub");
        var (ui, session) = OpenSearch(Library, book);
        using var _ = ui;
        TypeAndPause(ui, session.Search, "cafe");
        var third = session.Search.Hits.Peek()[2];
        ui.Click($"One: {third.Before}{third.Match}{third.After}");
        Assert.Equal(third, session.Search.Chosen.Peek());
        Cis.Testing.Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "book-search-marked-light");

        // Put away (Escape clears the words, then puts the search away), the search's marks go with it.
        ui.Press(Key.Escape);
        ui.Press(Key.Escape);
        Cis.Testing.Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "book-search-closed-light");
    }

    private static T Wait<T>(BooksHarness ui, Task<T> task)
    {
        ui.WaitFor(task);
        return task.Result;
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
