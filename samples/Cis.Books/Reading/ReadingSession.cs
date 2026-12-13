using System.Collections.Immutable;
using Cis.Books.Epub;
using Cis.Books.Imaging;
using Cis.Books.Library;
using Cis.Reactive;
using Cis.Text;
using Cis.Threading;
using static Cis.Reactive.Reactive;

namespace Cis.Books.Reading;

/// <summary>A part of a book ready to show: converted, and laid out with its text shaped.</summary>
/// <param name="Part">Its index in the book's reading order (the spine), as a <see cref="ReadingPosition"/> names it.</param>
public sealed record ShownPart(int Part, Chapter Chapter, FlowDocumentLayout Layout);

/// <summary>
/// A book open to read: the part shown and where in it the reader is, moving from part to part, following links and
/// the contents, and keeping the reader's place in the library. Made and used on the UI thread; references no
/// elements, so it is tested without a window.
/// </summary>
/// <remarks>
/// <para>
/// The book's file is read, its parts converted and their text shaped off the UI thread, on one worker that owns the
/// open book (which one thread uses at a time). A part is handed to the UI thread only once it is ready, and from then
/// on its layout is the reader's: the worker never touches it again. The parts either side of the one shown are made
/// ready after it is shown, so turning into them is immediate; others are let go, as laid-out text takes memory.
/// </para>
/// <para>
/// Each move (turning past the end of a part, the contents, a link) supersedes the one before: work queued for an
/// earlier one is skipped when its turn comes, and what it would have shown is dropped. A part that can't be shown
/// (it is damaged, or has nothing in it) is passed over in the direction of travel; turning goes through the parts in
/// the reading order (<see cref="SpineItem.Linear"/>), and stays put at either end of the book.
/// </para>
/// <para>
/// Where the reader is is saved a moment after they stop moving (<see cref="SaveDelay"/>), and at once when the book
/// is closed; nothing is saved before the first part is shown, so closing while it opens keeps the place it had.
/// </para>
/// </remarks>
public sealed class ReadingSession : IAsyncDisposable
{
    /// <summary>How long after the reader last moved their place is saved.</summary>
    public static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(1);

    // The size a part is laid out at before a reader gives it its own: that only breaks its lines again, which is
    // cheap; shaping, the costly part, isn't done again.
    private const float NominalWidth = 600, NominalPageHeight = 800;

    /// <summary>The most pixels an image in the book may have; a larger one isn't shown (it would take too long and too much to decode).</summary>
    public const int MaxImagePixels = 40_000_000;

    /// <summary>The largest image file read from the book.</summary>
    public const int MaxImageBytes = 32 << 20;

    private readonly ExclusiveWorker<OpenBook> _worker;
    private readonly BookLibrary _library;
    private readonly Dispatcher _dispatcher;
    private readonly FontLibrary _fonts;
    private FlowSettings _settings;
    private readonly Dictionary<string, int> _partAt = new(StringComparer.Ordinal);
    // The contents' entries in reading order, parents before their children, each with the part it is in: those in no
    // part of the reading order are left out.
    private readonly ImmutableArray<(TocEntry Entry, int Part)> _entries;
    // How much of the book comes before each part, and how much each part is, as fractions of it.
    private readonly double[] _before;
    private readonly double[] _share;
    // Parts made ready (null where a part can't be shown), and those being made, by the move they were asked for in.
    private readonly Dictionary<int, ShownPart?> _ready = new();
    private readonly Dictionary<int, (Task<Outcome> Task, int Generation)> _making = new();
    private readonly Effect _watch;
    // Saves the place once it settles: one timer, started again, for the whole session.
    private readonly DispatcherTimer _saveTimer;
    // Read on the worker: work asked for in an earlier move is skipped.
    private int _generation;
    private bool _turning;
    private bool _started;
    private (ReadingPosition Position, double Progress)? _pending;
    // When the place last moved, on the dispatcher's clock.
    private long _moved;
    private Task? _closed;

    private ReadingSession(BookLibrary library, Book book, ExclusiveWorker<OpenBook> worker, Contents contents, FontLibrary fonts,
        FlowSettings settings, Dispatcher dispatcher)
    {
        _library = library;
        Book = book;
        _worker = worker;
        _fonts = fonts;
        _settings = settings;
        _dispatcher = dispatcher;
        // Read on the worker that owns the book, after the parts already asked for; decoded off it.
        Images = new ScaledBitmaps<string, string>(path => _worker.Run<byte[]?>(open => open.Book.ReadBytes(path, MaxImageBytes)), dispatcher,
            MaxImagePixels, concurrency: 2, maxWaiting: 16, budget: 96L << 20);
        Spine = contents.Spine;
        Toc = contents.Toc;
        PageDirection = contents.PageDirection;
        for (var i = 0; i < Spine.Length; i++) _partAt.TryAdd(Spine[i].Item.Path, i);
        var entries = ImmutableArray.CreateBuilder<(TocEntry, int)>();
        Flatten(contents.Toc, entries);
        _entries = entries.ToImmutable();
        var total = contents.Lengths.Sum();
        _before = new double[Spine.Length];
        _share = new double[Spine.Length];
        var sum = 0L;
        for (var i = 0; i < Spine.Length; i++)
        {
            _before[i] = (double)sum / total;
            _share[i] = (double)contents.Lengths[i] / total;
            sum += contents.Lengths[i];
        }
        _saveTimer = dispatcher.CreateTimer(SaveWhenSettled);
        // The same entry is the same object: compared by reference, as a record's equality would compare its children.
        Current = new Computed<TocEntry?>(() => Shown.Value is { } shown ? EntryAt(shown, Offset.Value) : null, ReferenceEqualityComparer.Instance);
        Search = new BookSearch(this, dispatcher);
        _watch = new Effect(() =>
        {
            if (Shown.Value is not { } shown) return;
            var offset = Offset.Value;
            // The first part shown is where the book opened: nothing has moved yet.
            if (!_started)
            {
                _started = true;
                return;
            }
            var length = shown.Chapter.Document.Text.Length;
            var progress = _before[shown.Part] + (_share[shown.Part] * (length == 0 ? 0 : (double)offset / length));
            _pending = (new ReadingPosition(shown.Part, offset), progress);
            _moved = _dispatcher.Time.GetTimestamp();
            // One timer stands for every move within the delay (a page turn makes none of its own): when it fires
            // early for the last move, it waits on for the rest.
            if (!_saveTimer.IsScheduled) _saveTimer.Start(SaveDelay);
        });
    }

    /// <summary>
    /// Opens <paramref name="book"/>'s file and shows where the reader was in it (or its start); the session is given
    /// as soon as the file is open, and <see cref="Opening"/> completes once a part is shown.
    /// </summary>
    /// <param name="fonts">The fonts the text is set in (the window's).</param>
    /// <exception cref="InvalidBookException">The file isn't a book that can be read (any more).</exception>
    /// <exception cref="IOException">The file can't be read.</exception>
    public static Task<ReadingSession> Open(BookLibrary library, Book book, FontLibrary fonts, FlowSettings settings, Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(dispatcher);
        var path = library.PathOf(book);
        return dispatcher.Complete(Task.Run(() =>
        {
            var epub = EpubBook.Open(path);
            try
            {
                // Each part weighs what its file does (at least something), for how much of the book is read.
                var lengths = epub.Spine.Select(part => Math.Max(1, epub.LengthOf(part.Item.Path))).ToImmutableArray();
                return (Worker: new ExclusiveWorker<OpenBook>(new OpenBook(epub)), Contents: new Contents(epub.Spine, epub.Toc, lengths, epub.PageDirection));
            }
            catch
            {
                epub.Dispose();
                throw;
            }
        }), opened =>
        {
            var session = new ReadingSession(library, book, opened.Worker, opened.Contents, fonts, settings, dispatcher);
            session.Start(book.Position.Peek());
            return session;
        });
    }

    public Book Book { get; }

    /// <summary>The book's parts in reading order.</summary>
    public ImmutableArray<SpineItem> Spine { get; }

    /// <summary>The book's table of contents.</summary>
    public ImmutableArray<TocEntry> Toc { get; }

    /// <summary>Which way the book's pages turn.</summary>
    public PageDirection PageDirection { get; }

    /// <summary>The part shown; null until the first is ready (or if none of the book can be shown).</summary>
    public Signal<ShownPart?> Shown { get; } = new(null);

    /// <summary>
    /// The book's images, by their path in it (<see cref="Cis.Text.ImageSource.Source"/>), decoded and shrunk to the pixels
    /// the page shows them at. One that can't be read or decoded, or is too large, is missing: the page shows its place.
    /// </summary>
    public ScaledBitmaps<string, string> Images { get; }

    /// <summary>Where the reader is in the part shown: an offset in its text, which the reader moves and the session sets.</summary>
    public Signal<int> Offset { get; } = new(0);

    /// <summary>Whether a part is being made ready to show.</summary>
    public Signal<bool> Loading { get; } = new(true);

    /// <summary>Searching the book's text.</summary>
    public BookSearch Search { get; }

    /// <summary>The reader's bookmarks in the book, in reading order: none until they are read from the library.</summary>
    public Signal<ImmutableArray<Bookmark>> Bookmarks { get; } = new([]);

    /// <summary>The reader's highlights in the book, in reading order: none until they are read from the library.</summary>
    public Signal<ImmutableArray<Highlight>> Highlights { get; } = new([]);

    /// <summary>The most of a bookmark's excerpt kept: the start of the text where it was made.</summary>
    public const int ExcerptLength = 120;

    /// <summary>What the user should hear went wrong (nothing of the book can be shown, the place couldn't be saved); null for nothing.</summary>
    public Signal<string?> Problem { get; } = new(null);

    /// <summary>Showing the first part: done once it is shown (or none can be).</summary>
    public Task Opening { get; private set; } = Task.CompletedTask;

    /// <summary>Saving the reader's place, the last time it was: done once it is stored.</summary>
    public Task LastSave { get; private set; } = Task.CompletedTask;

    /// <summary>The last move: done once its part is shown (or none could be). For tests, which wait for moves.</summary>
    public Task Moving { get; private set; } = Task.CompletedTask;

    /// <summary>Making ready the parts either side of the one shown: done once they are (or a move came first).</summary>
    public Task MakingNeighbors { get; private set; } = Task.CompletedTask;

    /// <summary>Where the reader is in the book.</summary>
    public ReadingPosition? Position => Shown.Peek() is { } shown ? new ReadingPosition(shown.Part, Offset.Peek()) : null;

    /// <summary>
    /// The contents' entry the reader is in (<see cref="EntryAt"/> where they are), followed as they read; null before a
    /// part is shown, or before the first entry.
    /// </summary>
    public Computed<TocEntry?> Current { get; }

    /// <summary>The contents' entry at <paramref name="offset"/> in <paramref name="shown"/>: the last one that starts at or before it.</summary>
    public TocEntry? EntryAt(ShownPart shown, int offset)
    {
        ArgumentNullException.ThrowIfNull(shown);
        TocEntry? found = null;
        var bestPart = -1;
        var bestOffset = -1;
        foreach (var (entry, part) in _entries)
        {
            if (part > shown.Part) continue;
            var at = part < shown.Part ? 0 : shown.Chapter.OffsetOf(entry.Fragment) ?? 0;
            if (part == shown.Part && at > offset) continue;
            if (part > bestPart || (part == bestPart && at >= bestOffset))
            {
                (bestPart, bestOffset, found) = (part, at, entry);
            }
        }
        return found;
    }

    /// <summary>
    /// The text of every part, in reading order, as the reader lays it out (so an offset in it is a place to go to); a
    /// part that can't be read is empty. Made on the book's worker a part at a time, between the reader's own work.
    /// </summary>
    internal async Task<string[]> PartTexts()
    {
        var texts = new string[Spine.Length];
        for (var part = 0; part < texts.Length; part++)
        {
            var path = Spine[part].Item.Path;
            texts[part] = await _worker.Run(open =>
            {
                try
                {
                    return open.Converter.Convert(path).Document.Text;
                }
                catch (InvalidBookException)
                {
                    return "";
                }
            }).ConfigureAwait(false);
        }
        return texts;
    }

    /// <summary>The library the book is in.</summary>
    internal BookLibrary Library => _library;

    /// <summary>Whether the session is closing or closed.</summary>
    internal bool IsClosed => _closed is not null;

    /// <summary>The title of the contents' entry <paramref name="part"/> is in: its first own, or else the last one before it.</summary>
    public string? TitleOfPart(int part)
    {
        string? title = null;
        foreach (var (entry, at) in _entries)
        {
            if (at > part) continue;
            if (at == part) return entry.Title;
            title = entry.Title;
        }
        return title;
    }

    /// <summary>
    /// Sets the book by <paramref name="settings"/> from now on: the part shown is laid out again and shown at the
    /// same place in its text (where the reader is when it is ready), and the parts either side are made again. Until
    /// then the part as it was stays shown.
    /// </summary>
    public void Restyle(FlowSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings == _settings || _closed is not null) return;
        _settings = settings;
        _ready.Clear();
        if (Shown.Peek() is { } shown) Moving = _dispatcher.Observe(Move(shown.Part, 1, _ => Offset.Peek()));
    }

    /// <summary>
    /// Goes on to the next part the reading order has (<paramref name="direction"/> 1), at its start, or back to the one
    /// before (-1), at its end: what a reader does on turning past the last page or before the first. Ignored while a
    /// turn is still being made, so a held key doesn't skip parts.
    /// </summary>
    public void TurnPast(int direction)
    {
        if (direction == 0 || _turning || _closed is not null || Shown.Peek() is not { } shown) return;
        direction = Math.Sign(direction);
        var next = Step(shown.Part, direction);
        if (next < 0 || next >= Spine.Length) return;
        _turning = true;
        Moving = _dispatcher.Observe(Move(next, direction, direction > 0 ? static _ => 0 : static chapter => chapter.Document.Text.Length));
    }

    /// <summary>Goes to where an entry of the contents is.</summary>
    public void GoTo(TocEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        GoTo(entry.Path, entry.Fragment);
    }

    /// <summary>
    /// Follows the link at <paramref name="offset"/> in the part shown, if there is one there into the book; returns
    /// whether there was. Links out of the book are left alone: they come from the book, which isn't trusted.
    /// </summary>
    public bool FollowLinkAt(int offset) => Shown.Peek()?.Chapter.LinkAt(offset) is { } link && Follow(link);

    /// <summary>
    /// Follows the link of the part shown from <paramref name="start"/> to <paramref name="end"/>, if it leads into the
    /// book; returns whether it did.
    /// </summary>
    public bool FollowLink(int start, int end)
    {
        if (Shown.Peek() is not { } shown) return false;
        foreach (var link in shown.Chapter.Links)
        {
            if (link.Start == start && link.End == end && CanFollow(link)) return Follow(link);
        }
        return false;
    }

    /// <summary>Whether <paramref name="link"/> leads to a part of the book: links out of it, or to parts it hasn't, go nowhere.</summary>
    public bool CanFollow(ChapterLink link) => link.Path is { } path && _partAt.ContainsKey(path);

    private bool Follow(ChapterLink link) => link.Path is { } path && GoTo(path, link.Fragment);

    /// <summary>Goes to <paramref name="position"/>: a bookmark's, or a match's. A part not in the book goes nowhere.</summary>
    public void GoTo(ReadingPosition position)
    {
        if (_closed is not null || position.Part < 0 || position.Part >= Spine.Length) return;
        if (Shown.Peek() is { } shown && shown.Part == position.Part)
        {
            Interlocked.Increment(ref _generation);
            Offset.Value = Math.Clamp(position.Offset, 0, shown.Chapter.Document.Text.Length);
            return;
        }
        Moving = _dispatcher.Observe(Move(position.Part, 1, _ => position.Offset));
    }

    /// <summary>The bookmarks in the part shown from <paramref name="start"/> up to <paramref name="end"/>: those on the page shown. Reactive.</summary>
    public IEnumerable<Bookmark> BookmarksIn(int start, int end)
    {
        if (Shown.Value is not { } shown) return [];
        return Bookmarks.Value.Where(mark => mark.Position.Part == shown.Part && mark.Position.Offset >= start && mark.Position.Offset < end);
    }

    /// <summary>Whether the part shown has a bookmark from <paramref name="start"/> up to <paramref name="end"/>, without allocating: asked at every page turn. Reactive.</summary>
    public bool HasBookmarkIn(int start, int end)
    {
        if (Shown.Value is not { } shown) return false;
        foreach (var mark in Bookmarks.Value)
        {
            if (mark.Position.Part == shown.Part && mark.Position.Offset >= start && mark.Position.Offset < end) return true;
        }
        return false;
    }

    /// <summary>
    /// Marks the page shown, from <paramref name="start"/> up to <paramref name="end"/> in the part shown, where the
    /// reader is; or, if it has marks, takes them away. Done once the library has it.
    /// </summary>
    public Task ToggleBookmark(int start, int end)
    {
        if (_closed is not null || Shown.Peek() is not { } shown) return Task.CompletedTask;
        var marks = BookmarksIn(start, end).ToList();
        if (marks.Count > 0)
        {
            Bookmarks.Value = Bookmarks.Peek().RemoveRange(marks);
            return _dispatcher.Observe(Task.WhenAll(marks.Select(_library.RemoveBookmark)));
        }
        var at = new ReadingPosition(shown.Part, Math.Clamp(Offset.Peek(), start, Math.Max(start, end - 1)));
        return _dispatcher.Observe(AddBookmark(at, Excerpt(shown.Chapter.Document.Text, at.Offset)));
    }

    /// <summary>Takes <paramref name="mark"/> away.</summary>
    public Task RemoveBookmark(Bookmark mark)
    {
        ArgumentNullException.ThrowIfNull(mark);
        if (_closed is not null) return Task.CompletedTask;
        Bookmarks.Value = Bookmarks.Peek().Remove(mark);
        return _dispatcher.Observe(_library.RemoveBookmark(mark));
    }

    private async Task AddBookmark(ReadingPosition at, string excerpt)
    {
        var mark = await _library.AddBookmark(Book, at, excerpt);
        // In reading order, the earlier of two at one place first.
        var marks = Bookmarks.Peek();
        var index = 0;
        while (index < marks.Length && marks[index].Position <= at) index++;
        Bookmarks.Value = marks.Insert(index, mark);
    }

    /// <summary>
    /// Highlights <paramref name="start"/> up to <paramref name="end"/> in the part shown, in <paramref name="color"/>,
    /// without the space at its ends: done with the highlight once the library has it, or with null if there is nothing
    /// to highlight. Highlights it overlaps are taken into it, which then reaches over them all, and their notes are kept,
    /// one after another.
    /// </summary>
    public Task<Highlight?> AddHighlight(int start, int end, HighlightColor color)
    {
        if (_closed is not null || Shown.Peek() is not { } shown) return Task.FromResult<Highlight?>(null);
        var text = shown.Chapter.Document.Text;
        start = Math.Clamp(start, 0, text.Length);
        end = Math.Clamp(end, start, text.Length);
        while (start < end && Blank(text[start])) start++;
        while (end > start && Blank(text[end - 1])) end--;
        if (start == end) return Task.FromResult<Highlight?>(null);
        var taken = Highlights.Peek().Where(highlight => highlight.Part == shown.Part && highlight.Start < end && start < highlight.End).ToArray();
        foreach (var highlight in taken)
        {
            start = Math.Min(start, highlight.Start);
            end = Math.Max(end, Math.Min(highlight.End, text.Length));
        }
        var note = string.Join("\n\n", taken.Select(highlight => highlight.Note).Where(note => note.Length > 0));
        var excerpt = Excerpt(text.Substring(start, Math.Min(end - start, ExcerptLength * 2)), 0);
        return _dispatcher.Observe(AddHighlight(shown.Part, start, end, color, note, excerpt, taken));

        // Space, and pictures, which a selection takes in at its ends but a highlight is not for.
        static bool Blank(char c) => char.IsWhiteSpace(c) || c == (char)0xFFFC;
    }

    private async Task<Highlight?> AddHighlight(int part, int start, int end, HighlightColor color, string note, string excerpt, Highlight[] taken)
    {
        var made = await _library.AddHighlight(Book, part, start, end, color, note, excerpt, taken);
        // In reading order; those it took in gone, as they are now (a note may have changed meanwhile).
        var highlights = Highlights.Peek().RemoveAll(highlight => taken.Any(old => old.Id == highlight.Id));
        var index = 0;
        while (index < highlights.Length && highlights[index].Position <= made.Position) index++;
        Highlights.Value = highlights.Insert(index, made);
        return made;
    }

    /// <summary>The highlight in the part shown at <paramref name="offset"/>, the one drawn over the others if several are; null if none is.</summary>
    public Highlight? HighlightAt(int offset)
    {
        if (Shown.Peek() is not { } shown) return null;
        Highlight? found = null;
        foreach (var highlight in Highlights.Peek())
        {
            if (highlight.Part == shown.Part && highlight.Start <= offset && offset < highlight.End) found = highlight;
        }
        return found;
    }

    /// <summary>The highlight with <paramref name="id"/>, as it now is; null once it is gone.</summary>
    public Highlight? FindHighlight(long id)
    {
        foreach (var highlight in Highlights.Value)
        {
            if (highlight.Id == id) return highlight;
        }
        return null;
    }

    /// <summary>Colors the highlight with <paramref name="id"/> in <paramref name="color"/>.</summary>
    public Task Recolor(long id, HighlightColor color) => ChangeHighlight(id, highlight => highlight with { Color = color });

    /// <summary>Gives the highlight with <paramref name="id"/> <paramref name="note"/> (empty for none).</summary>
    public Task Annotate(long id, string note)
    {
        ArgumentNullException.ThrowIfNull(note);
        return ChangeHighlight(id, highlight => highlight with { Note = note });
    }

    /// <summary>Takes the highlight with <paramref name="id"/> away.</summary>
    public Task RemoveHighlight(long id)
    {
        if (_closed is not null || FindHighlight(id) is not { } highlight) return Task.CompletedTask;
        Highlights.Value = Highlights.Peek().Remove(highlight);
        return _dispatcher.Observe(_library.RemoveHighlight(highlight));
    }

    private Task ChangeHighlight(long id, Func<Highlight, Highlight> change)
    {
        if (_closed is not null) return Task.CompletedTask;
        var highlights = Highlights.Peek();
        for (var index = 0; index < highlights.Length; index++)
        {
            if (highlights[index].Id != id) continue;
            var changed = change(highlights[index]);
            if (changed == highlights[index]) return Task.CompletedTask;
            Highlights.Value = highlights.SetItem(index, changed);
            return _dispatcher.Observe(_library.UpdateHighlight(changed));
        }
        return Task.CompletedTask;
    }

    private async Task LoadHighlights()
    {
        var highlights = await _library.Highlights(Book);
        // Any made while they were read are kept.
        Highlights.Value = [.. highlights.Concat(Highlights.Peek().Where(made => !highlights.Any(highlight => highlight.Id == made.Id)))
            .OrderBy(highlight => highlight.Position)];
    }

    private async Task LoadBookmarks()
    {
        var marks = await _library.Bookmarks(Book);
        // Any made while they were read are kept.
        Bookmarks.Value = [.. marks.Concat(Bookmarks.Peek().Where(made => !marks.Any(mark => mark.Id == made.Id))).OrderBy(mark => mark.Position)];
    }

    /// <summary>
    /// The words of <paramref name="text"/> from <paramref name="offset"/> on, as a line: its pictures, line breaks and
    /// runs of spaces as one space, the break between blocks (a heading and the paragraph after it) as a dash, cut at
    /// a word near <paramref name="length"/> characters, with "…" when more follows.
    /// </summary>
    /// <param name="keepLeadingSpace">Whether space at the start is kept, as one space: for words that follow others.</param>
    public static string Excerpt(string text, int offset, int length = ExcerptLength, bool keepLeadingSpace = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        var excerpt = new System.Text.StringBuilder(length + 1);
        var space = false;
        var block = false;
        var i = Math.Clamp(offset, 0, text.Length);
        for (; i < text.Length && excerpt.Length < length; i++)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c) || c == (char)0xFFFC || char.IsControl(c))
            {
                space = excerpt.Length > 0 || keepLeadingSpace;
                // A document's blocks end with a line feed.
                block |= c == '\n' && excerpt.Length > 0;
                continue;
            }
            if (block) excerpt.Append(" — ");
            else if (space) excerpt.Append(' ');
            space = false;
            block = false;
            excerpt.Append(c);
        }
        // More follows: cut at the last word's end, unless that loses much of it.
        if (!text.AsSpan(i).IsWhiteSpace())
        {
            if (excerpt.ToString().LastIndexOf(' ') is var cut and > 0 && cut > length / 2) excerpt.Length = cut;
            excerpt.Append('…');
        }
        return excerpt.ToString();
    }

    private bool GoTo(string path, string? fragment)
    {
        if (_closed is not null || !_partAt.TryGetValue(path, out var part)) return false;
        if (Shown.Peek() is { } shown && shown.Part == part)
        {
            Interlocked.Increment(ref _generation);
            Offset.Value = Math.Clamp(shown.Chapter.OffsetOf(fragment) ?? 0, 0, shown.Chapter.Document.Text.Length);
            return true;
        }
        Moving = _dispatcher.Observe(Move(part, 1, chapter => chapter.OffsetOf(fragment) ?? 0));
        return true;
    }

    /// <summary>
    /// Stops reading: saves the reader's place now, skips the work still queued, and closes the book's file; the task
    /// completes on the UI thread once the file is closed. Call it on the UI thread, before the library closes.
    /// </summary>
    public Task Close() => _dispatcher.Complete(Closing());

    /// <summary>
    /// Closes the session as <see cref="Close"/> does, but completes wherever the closing ends, needing no UI thread
    /// after it is called: for closing the app, which waits for it once its loop has ended.
    /// </summary>
    public ValueTask DisposeAsync() => new(Closing());

    private Task Closing()
    {
        if (_closed is not null) return _closed;
        _watch.Dispose();
        Current.Dispose();
        Search.Dispose();
        Images.Close();
        Interlocked.Increment(ref _generation);
        Flush();
        _saveTimer.Dispose();
        _closed = _worker.DisposeAsync().AsTask();
        return _closed;
    }

    /// <summary>Saves the reader's place once it has stayed put for <see cref="SaveDelay"/>; until then, waits the rest of it.</summary>
    private void SaveWhenSettled()
    {
        var still = _dispatcher.Time.GetElapsedTime(_moved);
        if (still < SaveDelay) _saveTimer.Start(SaveDelay - still);
        else Flush();
    }

    /// <summary>Saves the reader's place now, if it moved since it was last saved.</summary>
    public void Flush()
    {
        _saveTimer.Stop();
        if (_pending is not var (position, progress)) return;
        _pending = null;
        LastSave = Save(position, progress);
    }

    private async Task Save(ReadingPosition position, double progress)
    {
        try
        {
            await _library.SavePosition(Book, position, progress);
        }
        catch (Data.SqliteException ex)
        {
            Problem.Value = $"Your place in “{Book.Title}” couldn't be saved: {ex.Message}";
        }
    }

    private void Start(ReadingPosition? position)
    {
        _ = _library.MarkOpened(Book);
        _ = _dispatcher.Observe(LoadBookmarks());
        _ = _dispatcher.Observe(LoadHighlights());
        if (position is { } at && at.Part >= 0 && at.Part < Spine.Length)
        {
            Opening = Moving = _dispatcher.Observe(Move(at.Part, 1, _ => at.Offset));
            return;
        }
        // The first part in the reading order; the first of all if none is in it.
        var first = Step(-1, 1);
        Opening = Moving = _dispatcher.Observe(Move(first < Spine.Length ? first : 0, 1, static _ => 0));
    }

    /// <summary>
    /// Shows <paramref name="part"/>, at the offset <paramref name="landing"/> gives in it; or, if it can't be shown,
    /// the next part in <paramref name="direction"/> that can (in reading order).
    /// </summary>
    private async Task Move(int part, int direction, Func<Chapter, int> landing)
    {
        var generation = Interlocked.Increment(ref _generation);
        Loading.Value = true;
        try
        {
            for (var tries = 0; part >= 0 && part < Spine.Length && tries < Spine.Length; tries++, part = Step(part, direction))
            {
                if (!_ready.TryGetValue(part, out var ready))
                {
                    var outcome = await Make(part);
                    if (generation != _generation || _closed is not null) return;
                    ready = outcome.Part;
                }
                if (ready is not null)
                {
                    Show(ready, landing(ready.Chapter));
                    return;
                }
            }
            // Nothing that way can be shown: the reader stays where they are, or, opening, is told.
            if (Shown.Peek() is null) Problem.Value = $"Nothing in “{Book.Title}” can be shown.";
        }
        finally
        {
            if (generation == _generation)
            {
                Loading.Value = false;
                _turning = false;
            }
        }
    }

    private void Show(ShownPart shown, int offset)
    {
        Batch(() =>
        {
            Shown.Value = shown;
            Offset.Value = Math.Clamp(offset, 0, shown.Chapter.Document.Text.Length);
        });
        // Keep the parts a turn either way would show, and let the other laid-out ones go (what can't be shown is
        // remembered: it costs nothing, and saves reading it again).
        var after = Nearest(shown.Part, 1);
        var before = Nearest(shown.Part, -1);
        foreach (var (part, ready) in _ready.ToList())
        {
            if (ready is not null && part != shown.Part && part != after && part != before) _ready.Remove(part);
        }
        MakingNeighbors = Task.WhenAll(_dispatcher.Observe(MakeReady(shown.Part, 1)), _dispatcher.Observe(MakeReady(shown.Part, -1)));
    }

    /// <summary>The first part from <paramref name="part"/> in <paramref name="direction"/> not known to be one that can't be shown.</summary>
    private int Nearest(int part, int direction)
    {
        do part = Step(part, direction);
        while (_ready.TryGetValue(part, out var ready) && ready is null);
        return part;
    }

    /// <summary>Makes ready the part a turn from <paramref name="from"/> in <paramref name="direction"/> would show, unless a move comes first.</summary>
    private async Task MakeReady(int from, int direction)
    {
        var generation = _generation;
        var part = Step(from, direction);
        for (var tries = 0; part >= 0 && part < Spine.Length && tries < Spine.Length; tries++, part = Step(part, direction))
        {
            if (!_ready.TryGetValue(part, out var ready))
            {
                var outcome = await Make(part);
                if (outcome.Skipped || generation != _generation || _closed is not null) return;
                ready = outcome.Part;
            }
            if (ready is not null) return;
        }
    }

    /// <summary>Makes <paramref name="part"/> ready on the worker, unless another move comes first.</summary>
    private Task<Outcome> Make(int part)
    {
        var generation = _generation;
        if (_making.TryGetValue(part, out var making) && making.Generation == generation) return making.Task;
        var path = Spine[part].Item.Path;
        var settings = _settings;
        var task = _dispatcher.Complete(_worker.Run(open =>
        {
            if (generation != Volatile.Read(ref _generation)) return Outcome.Superseded;
            try
            {
                var chapter = open.Converter.Convert(path);
                // A part with nothing to show (a script, an empty page) is passed over like one that can't be read.
                if (chapter.Document.Blocks.IsEmpty) return Outcome.Nothing;
                var layout = new FlowDocumentLayout(chapter.Document, _fonts, settings, NominalWidth, NominalPageHeight);
                layout.Prepare();
                return new Outcome(new ShownPart(part, chapter, layout), Skipped: false);
            }
            catch (InvalidBookException)
            {
                return Outcome.Nothing;
            }
        }), outcome =>
        {
            if (_making.TryGetValue(part, out var current) && current.Generation == generation) _making.Remove(part);
            if (!outcome.Skipped && _closed is null) _ready[part] = outcome.Part;
            return outcome;
        });
        _making[part] = (task, generation);
        return task;
    }

    /// <summary>The next part from <paramref name="part"/> in <paramref name="direction"/> that the reading order has; past the ends, -1 or the spine's length.</summary>
    private int Step(int part, int direction)
    {
        do part += direction;
        while (part >= 0 && part < Spine.Length && !Spine[part].Linear);
        return part;
    }

    private void Flatten(ImmutableArray<TocEntry> entries, ImmutableArray<(TocEntry, int)>.Builder into)
    {
        foreach (var entry in entries)
        {
            if (_partAt.TryGetValue(entry.Path, out var part)) into.Add((entry, part));
            Flatten(entry.Children, into);
        }
    }

    /// <summary>What making a part ready gave: the part, or null if it can't be shown; or nothing, skipped for a later move.</summary>
    private sealed record Outcome(ShownPart? Part, bool Skipped)
    {
        public static Outcome Nothing { get; } = new(null, Skipped: false);

        public static Outcome Superseded { get; } = new(null, Skipped: true);
    }

    private sealed record Contents(ImmutableArray<SpineItem> Spine, ImmutableArray<TocEntry> Toc, ImmutableArray<long> Lengths, PageDirection PageDirection);

    /// <summary>The open book and its converter: what the worker owns.</summary>
    private sealed class OpenBook(EpubBook book) : IDisposable
    {
        public EpubBook Book { get; } = book;

        public ChapterConverter Converter { get; } = new(book);

        public void Dispose() => Book.Dispose();
    }
}
