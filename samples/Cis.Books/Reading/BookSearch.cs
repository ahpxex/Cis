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
/// each place in them is found here. A later search takes the place of one still running.
/// </remarks>
public sealed class BookSearch : IDisposable
{
    /// <summary>The most places a search gives: past them the reader is told there are more.</summary>
    public const int MaxHits = 1000;

    /// <summary>How long typing has to pause before what is typed is searched for.</summary>
    public static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(300);

    private const int ContextBefore = 20, ContextAfter = 90;

    private readonly ReadingSession _session;
    private readonly Dispatcher _dispatcher;
    private readonly Effect _watch;
    private IDisposable? _typing;
    private Task? _indexing;
    private int _generation;

    public BookSearch(ReadingSession session, Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(dispatcher);
        _session = session;
        _dispatcher = dispatcher;
        // What is typed is searched for once typing pauses.
        _watch = new Effect(() =>
        {
            var query = Query.Value;
            _typing?.Dispose();
            _typing = query.Trim() == Searched.Peek() ? null : _dispatcher.PostDelayed(TypingPause, () => _ = Run());
        });
    }

    /// <summary>What is typed to search for.</summary>
    public Signal<string> Query { get; } = new("");

    /// <summary>What the places shown were searched for (the query without the spaces around it); empty before a search.</summary>
    public Signal<string> Searched { get; } = new("");

    /// <summary>The places found, in reading order: at most <see cref="MaxHits"/>.</summary>
    public Signal<ImmutableArray<SearchHit>> Hits { get; } = new([]);

    /// <summary>Whether there were more places than <see cref="Hits"/> holds.</summary>
    public Signal<bool> HasMore { get; } = new(false);

    /// <summary>The place last gone to from the places found, if any: marked more strongly than the rest.</summary>
    public Signal<SearchHit?> Chosen { get; } = new(null);

    /// <summary>Whether a search is running.</summary>
    public Signal<bool> Searching { get; } = new(false);

    /// <summary>Whether the book's text is being kept for searching: the first search of a book, which takes longer.</summary>
    public Signal<bool> Indexing { get; } = new(false);

    /// <summary>Why the search couldn't be made, if it couldn't; null otherwise.</summary>
    public Signal<string?> Problem { get; } = new(null);

    /// <summary>Searches for <see cref="Query"/> now; done once its places are shown, or it was taken over by a later one.</summary>
    public async Task Run()
    {
        _typing?.Dispose();
        _typing = null;
        var query = Query.Peek().Trim();
        var generation = ++_generation;
        Searched.Value = query;
        Hits.Value = [];
        Chosen.Value = null;
        HasMore.Value = false;
        Problem.Value = null;
        if (query.Length == 0 || _session.IsClosed)
        {
            Searching.Value = false;
            return;
        }
        Searching.Value = true;
        try
        {
            var library = _session.Library;
            if (!await library.HasText(_session.Book))
            {
                Indexing.Value = true;
                try
                {
                    _indexing ??= Index(library);
                    await _indexing;
                }
                finally
                {
                    Indexing.Value = false;
                }
            }
            if (generation != _generation) return;
            var parts = await library.TextHolding(_session.Book, query);
            if (generation != _generation) return;
            var (hits, more) = await Task.Run(() => Find(parts, query));
            if (generation != _generation) return;
            Hits.Value = hits;
            HasMore.Value = more;
        }
        catch (Data.SqliteException ex)
        {
            if (generation == _generation) Problem.Value = $"The book couldn't be searched: {ex.Message}";
        }
        catch (ObjectDisposedException) when (_session.IsClosed)
        {
            // The book closed during the search: nobody is waiting for it.
        }
        finally
        {
            if (generation == _generation) Searching.Value = false;
        }
    }

    private async Task Index(BookLibrary library)
    {
        try
        {
            await library.StoreText(_session.Book, await _session.PartTexts());
        }
        finally
        {
            // Asked again on the next search, if this one failed.
            _indexing = null;
        }
    }

    /// <summary>The places <paramref name="query"/> is in <paramref name="parts"/>' text, folded alike (see <see cref="TextFolding"/>), in order, as many as fit.</summary>
    private (ImmutableArray<SearchHit> Hits, bool More) Find(ImmutableArray<(int Part, string Text)> parts, string query)
    {
        var hits = ImmutableArray.CreateBuilder<SearchHit>();
        var folded = TextFolding.Fold(query);
        if (folded.Length == 0) return (hits.ToImmutable(), false);
        foreach (var (part, text) in parts)
        {
            var where = _session.TitleOfPart(part);
            var foldedText = TextFolding.Fold(text, out var map);
            var from = 0;
            while (from < foldedText.Length)
            {
                var index = foldedText.IndexOf(folded, from, StringComparison.Ordinal);
                if (index < 0) break;
                if (hits.Count == MaxHits) return (hits.ToImmutable(), true);
                var (start, end) = TextFolding.Original(text, map, index, index + folded.Length);
                hits.Add(new SearchHit(new ReadingPosition(part, start), end - start, Before(text, start), OneLine(text.AsSpan(start, end - start)),
                    After(text, end), where));
                from = index + folded.Length;
            }
        }
        return (hits.ToImmutable(), false);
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
        _watch.Dispose();
        _typing?.Dispose();
        _typing = null;
        _generation++;
    }
}
