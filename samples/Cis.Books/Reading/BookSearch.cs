using System.Collections.Immutable;
using System.Text;
using Cis.Books.Library;
using Cis.Reactive;
using Cis.Threading;

namespace Cis.Books.Reading;

/// <summary>A place a search found: where it is, and the words around it, on one line.</summary>
/// <param name="Position">Where the match starts.</param>
/// <param name="Length">How long the match is in the part's text.</param>
/// <param name="Before">The words just before it, starting with "…" when cut.</param>
/// <param name="Match">The match as it is in the book.</param>
/// <param name="After">The words just after it, ending with "…" when cut.</param>
/// <param name="Where">The title of the contents' entry it is in, if the book has one.</param>
public sealed record SearchHit(ReadingPosition Position, int Length, string Before, string Match, string After, string? Where);

/// <summary>
/// Searching an open book's text: as the reader types (once they stop for a moment) or when they ask, for the words as
/// a run of characters, whatever the case, accents or width of their letters (see <see cref="TextFolding"/>), giving
/// every place in reading order with the words around it.
/// </summary>
/// <remarks>
/// The book's text is kept in the library the first time it is searched (each part as the reader lays it out, so an
/// offset found in it is a place to go to); the library's index then picks the parts that may hold the words, and
/// each place in them is found here. A search for other words takes the place of one still running (it stops, and its
/// places are never shown); asked for the same words again, a search runs once the one running is done.
/// </remarks>
public sealed class BookSearch : IDisposable
{
    /// <summary>The most places a search gives: past them the reader is told there are more.</summary>
    public const int MaxHits = 1000;

    /// <summary>How long typing has to pause before what is typed is searched for.</summary>
    public static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(300);

    private const int ContextBefore = 20, ContextAfter = 90;

    private readonly ReadingSession _session;
    private readonly Resource<string, Found> _found;
    // What is typed, searched for once typing pauses. What it last acted on is what is searched for: only Run, through
    // it or when nothing typed is waiting, sets Searched.
    private readonly Debounce<string> _typing;
    private Task _running = Task.CompletedTask;
    private Task? _indexing;

    public BookSearch(ReadingSession session, Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(dispatcher);
        _session = session;
        _found = new Resource<string, Found>(dispatcher, () => Searched.Value, Search, Found.Nothing,
            e => e is Data.SqliteException ? $"The book couldn't be searched: {e.Message}" : null);
        Hits = new Computed<ImmutableArray<SearchHit>>(() => _found.Current.Value.Hits);
        HasMore = new Computed<bool>(() => _found.Current.Value.More);
        _typing = new Debounce<string>(dispatcher, TypingPause, () => Query.Value.Trim(), _ => _running = SearchNow());
    }

    /// <summary>What is typed to search for.</summary>
    public Signal<string> Query { get; } = new("");

    /// <summary>
    /// What the places shown are searched for (the query without the spaces around it); empty before a search. Set, it
    /// is searched for at once.
    /// </summary>
    public Signal<string> Searched { get; } = new("");

    /// <summary>The places found, in reading order: at most <see cref="MaxHits"/>; none while other words are searched for.</summary>
    public IReadOnlySignal<ImmutableArray<SearchHit>> Hits { get; }

    /// <summary>Whether there were more places than <see cref="Hits"/> holds.</summary>
    public IReadOnlySignal<bool> HasMore { get; }

    /// <summary>The place last gone to from the places found, if any: marked more strongly than the rest.</summary>
    public Signal<SearchHit?> Chosen { get; } = new(null);

    /// <summary>Whether a search is running.</summary>
    public IReadOnlySignal<bool> Searching => _found.Loading;

    /// <summary>Whether the book's text is being kept for searching: the first search of a book, which takes longer.</summary>
    public Signal<bool> Indexing { get; } = new(false);

    /// <summary>Why the search couldn't be made, if it couldn't; null otherwise.</summary>
    public IReadOnlySignal<string?> Problem => _found.Problem;

    /// <summary>
    /// Searches for <see cref="Query"/> now; done once its places are shown, or it was taken over by a search for other
    /// words. The places shown stay while the same words are searched for again.
    /// </summary>
    public Task Run()
    {
        // What is typed and still waiting for the pause is searched for now, and not again once the pause is over.
        if (!_typing.IsPending) return SearchNow();
        _typing.Flush();
        return _running;
    }

    private Task SearchNow()
    {
        Chosen.Value = null;
        var query = Query.Peek().Trim();
        if (query == Searched.Peek()) return _found.Reload();
        Searched.Value = query;
        return _found.Settled;
    }

    /// <summary>What a search found: the places, and whether there were more.</summary>
    private sealed record Found(ImmutableArray<SearchHit> Hits, bool More)
    {
        public static readonly Found Nothing = new([], false);
    }

    private async Task<Found> Search(string query, CancellationToken cancellation)
    {
        if (query.Length == 0 || _session.IsClosed) return Found.Nothing;
        var library = _session.Library;
        // The book's text is kept by the first search to find it missing; one asked for meanwhile waits for it too.
        if (!await library.HasText(_session.Book)) await (_indexing ??= Index(library));
        cancellation.ThrowIfCancellationRequested();
        var parts = await library.TextHolding(_session.Book, query);
        return await Task.Run(() => Find(parts, query, cancellation), cancellation);
    }

    private async Task Index(BookLibrary library)
    {
        Indexing.Value = true;
        try
        {
            await library.StoreText(_session.Book, await _session.PartTexts());
        }
        finally
        {
            // Asked again on the next search, if this one failed.
            _indexing = null;
            Indexing.Value = false;
        }
    }

    /// <summary>The places <paramref name="query"/> is in <paramref name="parts"/>' text, folded alike (see <see cref="TextFolding"/>), in order, as many as fit.</summary>
    private Found Find(ImmutableArray<(int Part, string Text)> parts, string query, CancellationToken cancellation)
    {
        var hits = ImmutableArray.CreateBuilder<SearchHit>();
        var folded = TextFolding.Fold(query);
        if (folded.Length == 0) return Found.Nothing;
        foreach (var (part, text) in parts)
        {
            // Taken over by a search for other words: its places would never be shown.
            cancellation.ThrowIfCancellationRequested();
            var where = _session.TitleOfPart(part);
            var foldedText = TextFolding.Fold(text, out var map);
            var from = 0;
            while (from < foldedText.Length)
            {
                var index = foldedText.IndexOf(folded, from, StringComparison.Ordinal);
                if (index < 0) break;
                if (hits.Count == MaxHits) return new Found(hits.ToImmutable(), true);
                var (start, end) = TextFolding.Original(text, map, index, index + folded.Length);
                hits.Add(new SearchHit(new ReadingPosition(part, start), end - start, Before(text, start), OneLine(text.AsSpan(start, end - start)),
                    After(text, end), where));
                from = index + folded.Length;
            }
        }
        return new Found(hits.ToImmutable(), false);
    }

    /// <summary>
    /// The words just before <paramref name="index"/>, on one line, from the start of its block at most (a heading or
    /// the paragraph before is another passage): from a word's start, after "…" when cut.
    /// </summary>
    private static string Before(string text, int index)
    {
        var block = index == 0 ? 0 : text.LastIndexOf('\n', index - 1) + 1;
        var start = Math.Max(block, index - ContextBefore);
        var cut = start > block;
        if (cut)
        {
            // From the start of a word, unless that loses most of it.
            var space = text.AsSpan(start, index - start).IndexOfAny(' ', '\u2028');
            if (space >= 0 && space < ContextBefore / 2) start += space + 1;
        }
        var before = OneLine(text.AsSpan(start, index - start));
        return cut ? $"…{before}" : before.TrimStart();
    }

    /// <summary>The words just after a match ending at <paramref name="end"/>, on one line, to the end of its block at most.</summary>
    private static string After(string text, int end)
    {
        var block = text.IndexOf('\n', end);
        // Enough of the block for the excerpt to cut at a word, without copying the rest of the part.
        var length = Math.Min(block < 0 ? text.Length - end : block - end, (ContextAfter * 2) + 1);
        return ReadingSession.Excerpt(text.Substring(end, length), 0, ContextAfter, keepLeadingSpace: true);
    }

    /// <summary><paramref name="text"/> as a line: its pictures, breaks and runs of spaces as one space.</summary>
    private static string OneLine(ReadOnlySpan<char> text)
    {
        var line = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || c == (char)0xFFFC || char.IsControl(c))
            {
                space = true;
                continue;
            }
            if (space) line.Append(' ');
            space = false;
            line.Append(c);
        }
        if (space) line.Append(' ');
        return line.ToString();
    }

    public void Dispose()
    {
        _typing.Dispose();
        _found.Dispose();
    }
}
