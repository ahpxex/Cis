using System.Collections.Immutable;
using System.Security.Cryptography;
using Cis.Books.Data;
using Cis.Books.Epub;
using Cis.Books.Reading;
using Cis.Reactive;
using Cis.Threading;
using static Cis.Reactive.Reactive;

namespace Cis.Books.Library;

/// <summary>
/// The user's books: their files in the library's folder, and what is known of them in its database. Its
/// <see cref="Books"/> signal is what the shelves show.
/// </summary>
/// <remarks>
/// <para>
/// Every operation is asynchronous: reading and copying files runs on pool threads, the database on the thread of its
/// <see cref="ExclusiveWorker{T}"/>, and the results are applied on the UI thread, by posting to the dispatcher the
/// library was opened with (not through whatever context the caller awaited in). Its signals are only ever set there,
/// and every task it returns completes there, failures included (see <see cref="Dispatcher.Complete{TResult}(Task{TResult})"/>). Call it from the UI
/// thread.
/// </para>
/// <para>
/// Changes to the database are queued in the order they are asked for (a position saved after another is the one
/// stored). Closing waits for everything started before it, and needs no UI thread to: once the app's loop has ended,
/// <see cref="DisposeAsync"/> can be waited on to finish the writes still queued.
/// </para>
/// <para>
/// A file added twice (the same bytes) is one book: adding it again gives the book already there.
/// </para>
/// </remarks>
public sealed class BookLibrary : IAsyncDisposable
{
    /// <summary>The largest cover image kept, in bytes; a larger one is left in the book and not shown on the shelf.</summary>
    public const int MaxCoverBytes = 8 << 20;

    private const string BooksFolder = "Books";

    private readonly ExclusiveWorker<SqliteConnection> _db;
    private readonly Dispatcher _dispatcher;
    private readonly TimeProvider _time;
    private readonly Lock _pendingLock = new();
    // Work on pool threads not yet done, which closing waits for; the database's own queue it waits for itself.
    private readonly HashSet<Task> _pending = new();
    // Books stored by one import that another import of the same file came back with first: by row, on the UI thread.
    private readonly Dictionary<long, List<TaskCompletionSource<Book>>> _arriving = new();
    private Task? _closing;

    private BookLibrary(string folder, ExclusiveWorker<SqliteConnection> db, Dispatcher dispatcher, TimeProvider time, ImmutableArray<Book> books,
        ImmutableDictionary<string, string> preferences)
    {
        Folder = folder;
        Preferences = preferences;
        _db = db;
        _dispatcher = dispatcher;
        _time = time;
        Books = new Signal<ImmutableArray<Book>>(books);
    }

    /// <summary>
    /// Opens the library in <paramref name="folder"/>, making it (and its database) if it isn't there yet, and
    /// reads its books.
    /// </summary>
    /// <param name="dispatcher">The UI thread's, where results are applied.</param>
    /// <param name="time">The clock books are dated by; the dispatcher's by default.</param>
    public static Task<BookLibrary> Open(string folder, Dispatcher dispatcher, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        return dispatcher.Complete(Read(folder), stored => Of(stored, dispatcher, time));
    }

    /// <summary>
    /// Opens the library's database in <paramref name="folder"/> as <see cref="Open"/> does and reads it, completing
    /// wherever that ends, needing no UI thread; <see cref="Of"/> makes the library of it, on the UI thread. For an app
    /// that may close or exit while the library opens, after which posted work may never run: what it holds can still
    /// be closed (<see cref="StoredLibrary.DisposeAsync"/>) rather than keep the database open until the process ends.
    /// </summary>
    internal static Task<StoredLibrary> Read(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        return Task.Run(async () =>
        {
            var books = Directory.CreateDirectory(Path.Combine(folder, BooksFolder));
            // Copies an import never finished: the app quit or failed during it.
            foreach (var partial in books.EnumerateFiles("*.partial")) partial.Delete();
            var worker = new ExclusiveWorker<SqliteConnection>(SqliteConnection.Open(Path.Combine(folder, "Library.sqlite")));
            try
            {
                var (rows, preferences) = await worker.Run(connection =>
                {
                    LibrarySchema.Migrate(connection);
                    var preferences = connection.Query("SELECT name, value FROM preferences", row => KeyValuePair.Create(row.GetString(0), row.GetString(1)));
                    return (ReadBooks(connection), preferences.ToImmutableDictionary(StringComparer.Ordinal));
                }).ConfigureAwait(false);
                return new StoredLibrary(folder, worker, rows, preferences);
            }
            catch
            {
                await worker.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        });
    }

    /// <summary>
    /// The library <paramref name="stored"/> holds, made on the UI thread (its state is the thread's), which then closes
    /// the database; <paramref name="stored"/> no longer does.
    /// </summary>
    internal static BookLibrary Of(StoredLibrary stored, Dispatcher dispatcher, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(dispatcher);
        return new BookLibrary(stored.Folder, stored.Claim(), dispatcher, time ?? dispatcher.Time,
            [.. stored.Rows.Select(row => new Book(row.Id, row.Record))], stored.Preferences);
    }

    /// <summary>The reader's choices as they were saved when the library opened, by name (see <see cref="SavePreference"/>).</summary>
    public ImmutableDictionary<string, string> Preferences { get; }

    /// <summary>Saves the reader's choice <paramref name="name"/> as <paramref name="value"/>, for when the library next opens.</summary>
    public Task SavePreference(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);
        ThrowIfClosing();
        return _dispatcher.Complete(_db.Run(connection =>
            connection.Execute("INSERT INTO preferences (name, value) VALUES (?, ?) ON CONFLICT (name) DO UPDATE SET value = excluded.value", name, value)));
    }

    /// <summary>
    /// Forgets the preference <paramref name="name"/>, and every copy of its value the database file held: for a value
    /// that must not stay on disk (a secret kept there by an older version). Deleted with SQLite's secure delete, the
    /// database then rebuilt (VACUUM: earlier values the row was changed from may still be in its page's free space) and
    /// the log emptied (a checkpoint that truncates it: the log held the pages as they were written). Takes as long as
    /// copying the database, so it is for once, not for every change.
    /// </summary>
    public Task ErasePreference(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ThrowIfClosing();
        return _dispatcher.Complete(_db.Run(connection =>
        {
            connection.Execute("PRAGMA secure_delete = ON");
            try
            {
                connection.Execute("DELETE FROM preferences WHERE name = ?", name);
                connection.Execute("VACUUM");
            }
            finally
            {
                connection.Execute("PRAGMA secure_delete = OFF");
            }
            var busy = connection.QueryFirst("PRAGMA wal_checkpoint(TRUNCATE)", row => row.GetInt32(0));
            if (busy != 0) throw new IOException("The library's log couldn't be emptied: another connection is reading it.");
        }));
    }

    /// <summary>The folder the library keeps its database and book files in.</summary>
    public string Folder { get; }

    /// <summary>The books, most recently added first.</summary>
    public Signal<ImmutableArray<Book>> Books { get; }

    /// <summary>Where <paramref name="book"/>'s file is on disk.</summary>
    public string PathOf(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        return Path.Combine(Folder, book.FileName);
    }

    /// <summary>
    /// Adds the book in the file at <paramref name="path"/>: checks it is a book, copies it into the library, and
    /// keeps what its package says of it and its cover. Gives the book already there if the same file was added.
    /// </summary>
    /// <exception cref="InvalidBookException">The file isn't a book this app can read.</exception>
    public Task<Book> Import(string path, BookOrigin? origin = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ThrowIfClosing();
        var added = _time.GetUtcNow();
        return Apply(_dispatcher.Complete(Track(Task.Run(async () =>
        {
            var prepared = Prepare(path, origin, added);
            if (await _db.Run(connection => FindByHash(connection, prepared.Record.FileHash)).ConfigureAwait(false) is { } existing)
            {
                return (Id: existing, New: (Prepared?)null);
            }
            CopyIn(path, Path.Combine(Folder, prepared.Record.FileName));
            var (id, isNew) = await _db.Run(connection => Insert(connection, prepared)).ConfigureAwait(false);
            return (Id: id, New: isNew ? prepared : null);
        }))));
    }

    /// <summary>
    /// The book an import stored, on the UI thread: a new one goes into <see cref="Books"/>; one already stored is the
    /// book there, or, when another import of the same file stored it and its book isn't there yet (each import's
    /// result comes back to this thread when its work is done, whichever finished first), the book that import brings.
    /// </summary>
    /// <param name="stored">What the import stored, completing on the UI thread (see <see cref="Dispatcher.Complete{TResult}(Task{TResult})"/>); the task
    /// returned completes there too, at once.</param>
    internal Task<Book> Apply(Task<(long Id, Prepared? New)> stored)
    {
        var applied = new TaskCompletionSource<Book>();
        // Run where the import's result arrives, at once: an await would leave the UI thread, which has a context.
        _ = stored.ContinueWith(finished =>
        {
            try
            {
                var (id, prepared) = finished.GetAwaiter().GetResult();
                if (prepared is not null)
                {
                    var book = new Book(id, prepared.Record);
                    Books.Value = Books.Peek().Insert(0, book);
                    applied.SetResult(book);
                    if (_arriving.Remove(id, out var waiting))
                    {
                        foreach (var other in waiting) other.SetResult(book);
                    }
                }
                else if (Books.Peek().FirstOrDefault(book => book.Id == id) is { } there)
                {
                    applied.SetResult(there);
                }
                else
                {
                    if (!_arriving.TryGetValue(id, out var waiting)) _arriving.Add(id, waiting = []);
                    waiting.Add(applied);
                }
            }
            catch (Exception ex)
            {
                applied.SetException(ex);
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return applied.Task;
    }

    /// <summary>Removes <paramref name="book"/>: its file, its row, and with it its cover, bookmarks and highlights.</summary>
    public Task Delete(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        ThrowIfClosing();
        var file = PathOf(book);
        var deleted = _db.Run(connection => connection.InTransaction(() =>
        {
            connection.Execute("DELETE FROM books WHERE id = ?", book.Id);
            connection.Execute("DELETE FROM book_text WHERE rowid BETWEEN ? AND ?", book.Id * MaxParts, (book.Id * MaxParts) + MaxParts - 1);
        }));
        return _dispatcher.Complete(Track(Task.Run(async () =>
        {
            await deleted.ConfigureAwait(false);
            File.Delete(file);
            return true;
        })), _ => Books.Value = Books.Peek().Remove(book));
    }

    /// <summary>
    /// Records where the reader is in <paramref name="book"/>, and how much of it that is (0 to 1): the book shows it
    /// at once, and the task completes once it is stored.
    /// </summary>
    public Task SavePosition(Book book, ReadingPosition position, double progress)
    {
        ArgumentNullException.ThrowIfNull(book);
        ThrowIfClosing();
        progress = Math.Clamp(double.IsFinite(progress) ? progress : 0, 0, 1);
        Batch(() =>
        {
            book.Position.Value = position;
            book.Progress.Value = progress;
        });
        return _dispatcher.Complete(_db.Run(connection => connection.Execute(
            "UPDATE books SET position_part = ?, position_offset = ?, progress = ? WHERE id = ?",
            position.Part, position.Offset, progress, book.Id)));
    }

    /// <summary>Records that <paramref name="book"/> was opened now.</summary>
    public Task MarkOpened(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        ThrowIfClosing();
        var now = _time.GetUtcNow();
        book.Opened.Value = now;
        return _dispatcher.Complete(_db.Run(connection =>
            connection.Execute("UPDATE books SET opened_at = ? WHERE id = ?", now.ToUnixTimeMilliseconds(), book.Id)));
    }

    /// <summary>The cover image <paramref name="book"/> was added with (its bytes as in the book), if it had one.</summary>
    public Task<byte[]?> Cover(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        ThrowIfClosing();
        return _dispatcher.Complete(_db.Run(connection =>
            connection.QueryFirst("SELECT data FROM covers WHERE book_id = ?", row => row.GetBlob(0), book.Id)));
    }

    /// <summary>Marks <paramref name="position"/> in <paramref name="book"/>.</summary>
    public Task<Bookmark> AddBookmark(Book book, ReadingPosition position, string excerpt)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(excerpt);
        ThrowIfClosing();
        var created = _time.GetUtcNow();
        return _dispatcher.Complete(_db.Run(connection =>
        {
            connection.Execute("INSERT INTO bookmarks (book_id, part, part_offset, excerpt, created_at) VALUES (?, ?, ?, ?, ?)",
                book.Id, position.Part, position.Offset, excerpt, created.ToUnixTimeMilliseconds());
            return new Bookmark(connection.LastInsertRowId, position, excerpt, created);
        }));
    }

    /// <summary>The marks in <paramref name="book"/>, in reading order.</summary>
    public Task<ImmutableArray<Bookmark>> Bookmarks(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        ThrowIfClosing();
        return _dispatcher.Complete(_db.Run(connection => connection.Query(
            "SELECT id, part, part_offset, excerpt, created_at FROM bookmarks WHERE book_id = ? ORDER BY part, part_offset",
            row => new Bookmark(row.GetInt64(0), new ReadingPosition(row.GetInt32(1), row.GetInt32(2)), row.GetString(3),
                DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(4))),
            book.Id)), rows => rows.ToImmutableArray());
    }

    public Task RemoveBookmark(Bookmark bookmark)
    {
        ArgumentNullException.ThrowIfNull(bookmark);
        ThrowIfClosing();
        return _dispatcher.Complete(_db.Run(connection => connection.Execute("DELETE FROM bookmarks WHERE id = ?", bookmark.Id)));
    }

    /// <summary>
    /// Highlights <paramref name="start"/> up to <paramref name="end"/> in <paramref name="part"/> of
    /// <paramref name="book"/>, in place of <paramref name="replacing"/> (those it takes in), all at once.
    /// </summary>
    public Task<Highlight> AddHighlight(Book book, int part, int start, int end, HighlightColor color, string note, string excerpt,
        IReadOnlyList<Highlight> replacing)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(excerpt);
        ArgumentNullException.ThrowIfNull(replacing);
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(end, start);
        ThrowIfClosing();
        var created = _time.GetUtcNow();
        var replaced = replacing.Select(highlight => highlight.Id).ToArray();
        return _dispatcher.Complete(_db.Run(connection => connection.InTransaction(() =>
        {
            foreach (var id in replaced) connection.Execute("DELETE FROM highlights WHERE id = ?", id);
            connection.Execute(
                "INSERT INTO highlights (book_id, start_part, start_offset, end_part, end_offset, color, note, excerpt, created_at) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)",
                book.Id, part, start, part, end, ColorName(color), note, excerpt, created.ToUnixTimeMilliseconds());
            return new Highlight(connection.LastInsertRowId, part, start, end, color, note, excerpt, created);
        })));
    }

    /// <summary>The highlights in <paramref name="book"/>, in reading order.</summary>
    public Task<ImmutableArray<Highlight>> Highlights(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        ThrowIfClosing();
        return _dispatcher.Complete(_db.Run(connection => connection.Query(
            "SELECT id, start_part, start_offset, end_part, end_offset, color, note, excerpt, created_at FROM highlights WHERE book_id = ? ORDER BY start_part, start_offset",
            row =>
            {
                var (part, start) = (row.GetInt32(1), row.GetInt32(2));
                // One going on into a later part is drawn to its part's end.
                var end = row.GetInt32(3) == part ? row.GetInt32(4) : int.MaxValue;
                return new Highlight(row.GetInt64(0), part, start, Math.Max(end, start + 1), ParseColor(row.GetString(5)), row.GetNullableString(6) ?? "",
                    row.GetString(7), DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(8)));
            },
            book.Id)), rows => rows.ToImmutableArray());
    }

    /// <summary>Keeps <paramref name="highlight"/>'s color and note as they now are.</summary>
    public Task UpdateHighlight(Highlight highlight)
    {
        ArgumentNullException.ThrowIfNull(highlight);
        ThrowIfClosing();
        return _dispatcher.Complete(_db.Run(connection => connection.Execute("UPDATE highlights SET color = ?, note = ? WHERE id = ?",
            ColorName(highlight.Color), highlight.Note, highlight.Id)));
    }

    public Task RemoveHighlight(Highlight highlight)
    {
        ArgumentNullException.ThrowIfNull(highlight);
        ThrowIfClosing();
        return _dispatcher.Complete(_db.Run(connection => connection.Execute("DELETE FROM highlights WHERE id = ?", highlight.Id)));
    }

    /// <summary>A color as the library keeps it: its name, so a later version can add colors and still read these.</summary>
    private static string ColorName(HighlightColor color) => color switch
    {
        HighlightColor.Green => "green",
        HighlightColor.Blue => "blue",
        HighlightColor.Pink => "pink",
        HighlightColor.Purple => "purple",
        _ => "yellow",
    };

    /// <summary>A kept color; one this version doesn't know (from a later version) is yellow.</summary>
    private static HighlightColor ParseColor(string name) => name switch
    {
        "green" => HighlightColor.Green,
        "blue" => HighlightColor.Blue,
        "pink" => HighlightColor.Pink,
        "purple" => HighlightColor.Purple,
        _ => HighlightColor.Yellow,
    };

    /// <summary>The most parts a book's text is kept for: a book with more can't be searched past them.</summary>
    public const int MaxParts = 100_000;

    /// <summary>Whether <paramref name="book"/>'s text is kept for searching it.</summary>
    public Task<bool> HasText(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        ThrowIfClosing();
        return _dispatcher.Complete(_db.Run(connection =>
            connection.QueryFirst("SELECT 1 FROM indexed_books WHERE book_id = ?", row => true, book.Id)));
    }

    /// <summary>Keeps the text of <paramref name="book"/>'s parts, in reading order, for searching it (in place of any kept before).</summary>
    public Task StoreText(Book book, IReadOnlyList<string> parts)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(parts);
        ThrowIfClosing();
        return _dispatcher.Complete(_db.Run(connection => connection.InTransaction(() =>
        {
            var first = book.Id * MaxParts;
            connection.Execute("DELETE FROM book_text WHERE rowid BETWEEN ? AND ?", first, first + MaxParts - 1);
            for (var part = 0; part < Math.Min(parts.Count, MaxParts); part++)
            {
                if (parts[part].Length == 0) continue;
                connection.Execute("INSERT INTO book_text (rowid, folded, text) VALUES (?, ?, ?)", first + part, TextFolding.Fold(parts[part]), parts[part]);
            }
            connection.Execute("INSERT INTO indexed_books (book_id) VALUES (?) ON CONFLICT DO NOTHING", book.Id);
        })));
    }

    /// <summary>
    /// The parts of <paramref name="book"/> whose kept text may hold <paramref name="query"/>, in reading order, with
    /// their text: those whose folded text (see <see cref="TextFolding"/>) holds the folded query, for a query of three
    /// characters or more once folded; every part, for a shorter one (too short for the index to narrow).
    /// </summary>
    public Task<ImmutableArray<(int Part, string Text)>> TextHolding(Book book, string query)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(query);
        ThrowIfClosing();
        var first = book.Id * MaxParts;
        var folded = TextFolding.Fold(query);
        // A phrase: the folded query's characters in a row, its quotes doubled.
        var phrase = $"\"{folded.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        return _dispatcher.Complete(_db.Run(connection => TextFolding.CodePoints(folded) >= 3
            ? connection.Query("SELECT rowid, text FROM book_text WHERE book_text MATCH ? AND rowid BETWEEN ? AND ? ORDER BY rowid",
                row => ((int)(row.GetInt64(0) - first), row.GetString(1)), $"folded : {phrase}", first, first + MaxParts - 1)
            : connection.Query("SELECT rowid, text FROM book_text WHERE rowid BETWEEN ? AND ? ORDER BY rowid",
                row => ((int)(row.GetInt64(0) - first), row.GetString(1)), first, first + MaxParts - 1)),
            rows => rows.ToImmutableArray());
    }

    /// <summary>
    /// Waits for the work started so far, then closes the database; completes on the UI thread, as the other tasks.
    /// Work asked for after this throws <see cref="ObjectDisposedException"/>.
    /// </summary>
    public Task Close() => _dispatcher.Complete(Closing());

    /// <summary>
    /// Closes the library as <see cref="Close"/> does, but completes wherever the closing ends, needing no UI thread:
    /// for after the app's loop has ended, when what is still queued must be written before the process exits.
    /// </summary>
    public ValueTask DisposeAsync() => new(Closing());

    private Task Closing() => _closing ??= CloseNow(this);

    private static async Task CloseNow(BookLibrary library)
    {
        Task[] pending;
        lock (library._pendingLock) pending = [.. library._pending];
        try
        {
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Each piece of work's own caller hears of its failure; closing goes ahead regardless.
        }
        await library._db.DisposeAsync().ConfigureAwait(false);
    }

    private void ThrowIfClosing() => ObjectDisposedException.ThrowIf(_closing is not null, this);

    /// <summary>Keeps <paramref name="work"/> among the pending, until it is done, for closing to wait for.</summary>
    private Task<T> Track<T>(Task<T> work)
    {
        lock (_pendingLock) _pending.Add(work);
        _ = work.ContinueWith(done =>
        {
            lock (_pendingLock) _pending.Remove(done);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return work;
    }

    /// <summary>A book ready to add: what goes in its rows, and its cover.</summary>
    internal sealed record Prepared(BookRecord Record, string? Identifier, string? CoverType, byte[]? Cover);

    private static Prepared Prepare(string path, BookOrigin? origin, DateTimeOffset added)
    {
        string hash;
        long size;
        using (var file = File.OpenRead(path))
        {
            size = file.Length;
            hash = Convert.ToHexStringLower(SHA256.HashData(file));
        }
        using var book = EpubBook.Open(path);
        var metadata = book.Metadata;
        byte[]? cover = null;
        if (book.Cover is { } item && book.Contains(item.Path))
        {
            try
            {
                cover = book.ReadBytes(item.Path, MaxCoverBytes);
            }
            catch (InvalidBookException)
            {
                // A cover too large or damaged leaves the book without one on the shelf; it still reads.
            }
        }
        var record = new BookRecord(metadata.Title, metadata.Authors, metadata.Language, metadata.Description, metadata.Publisher,
            metadata.Date, Path.Combine(BooksFolder, FileNameFor(metadata.Title, metadata.Authors, hash)), hash, size, origin, added, cover is not null);
        return new Prepared(record, metadata.Identifier, cover is null ? null : book.Cover!.MediaType, cover);
    }

    /// <summary>The longest title-and-author part of a book's file name, in characters.</summary>
    private const int MaxNamePart = 80;

    /// <summary>
    /// The name of a book's file in the library: its title and first author, which the Finder, the Dock's recent
    /// documents and a share show, then part of its hash. The name is a function of the file's bytes alone (the title
    /// and author come from them), so a file of that name left by an earlier import is the same book
    /// (<see cref="CopyIn"/>). The title is the book's to say: only what can be a file name's part of it is kept.
    /// </summary>
    internal static string FileNameFor(string title, IReadOnlyList<string> authors, string hash)
    {
        var text = authors.Count > 0 && authors[0].Length > 0 ? $"{title} - {authors[0]}" : title;
        var name = new System.Text.StringBuilder(Math.Min(text.Length, MaxNamePart));
        foreach (var rune in text.EnumerateRunes())
        {
            if (name.Length + rune.Utf16SequenceLength > MaxNamePart) break;
            // Separators and controls go; anything else a title holds is a fine file name.
            if (rune.Value is '/' or '\\' or ':' || System.Text.Rune.IsControl(rune) ||
                System.Globalization.CharUnicodeInfo.GetUnicodeCategory(rune.Value) is System.Globalization.UnicodeCategory.Format
                    or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator)
            {
                name.Append(' ');
            }
            else
            {
                name.Append(rune.ToString());
            }
        }
        // No hidden file, nor a name of only spaces and dots.
        var part = string.Join(' ', name.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).TrimStart('.').Trim();
        return part.Length == 0 ? $"{hash[..32]}.epub" : $"{part} {hash[..16]}.epub";
    }

    /// <summary>Copies the file in, whole or not at all: to a temporary name first, then into place.</summary>
    private static void CopyIn(string source, string destination)
    {
        if (File.Exists(destination)) return; // The same bytes (its name comes from them alone), left by an earlier import.
        // A file of its own: two imports of the same file at once each copy all of it, and the first to finish moves it in.
        var temporary = $"{destination}.{Guid.NewGuid():N}.partial";
        File.Copy(source, temporary, overwrite: true);
        try
        {
            File.Move(temporary, destination, overwrite: false);
        }
        catch (IOException) when (File.Exists(destination))
        {
            File.Delete(temporary);
        }
    }

    private static long? FindByHash(SqliteConnection connection, string hash) =>
        connection.QueryFirst("SELECT id FROM books WHERE file_hash = ?", row => (long?)row.GetInt64(0), hash);

    private static (long Id, bool IsNew) Insert(SqliteConnection connection, Prepared prepared) => connection.InTransaction(() =>
    {
        // Another import of the same file may have got here first.
        if (FindByHash(connection, prepared.Record.FileHash) is { } existing) return (existing, false);
        var record = prepared.Record;
        connection.Execute("""
            INSERT INTO books (title, language, identifier, description, publisher, published, file_name, file_hash, file_size,
                source, source_id, added_at)
            VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            """,
            record.Title, record.Language, prepared.Identifier, record.Description, record.Publisher, record.Published, record.FileName, record.FileHash,
            record.FileSize, record.Origin?.Source, record.Origin?.SourceId, record.Added.ToUnixTimeMilliseconds());
        var id = connection.LastInsertRowId;
        for (var i = 0; i < record.Authors.Length; i++)
        {
            connection.Execute("INSERT INTO authors (name) VALUES (?) ON CONFLICT (name) DO NOTHING", record.Authors[i]);
            connection.Execute("INSERT INTO book_authors (book_id, position, author_id) SELECT ?, ?, id FROM authors WHERE name = ?",
                id, i, record.Authors[i]);
        }
        if (prepared.Cover is { } cover)
        {
            connection.Execute("INSERT INTO covers (book_id, media_type, data) VALUES (?, ?, ?)", id, prepared.CoverType, cover);
        }
        return (id, true);
    });

    private static List<(long Id, BookRecord Record)> ReadBooks(SqliteConnection connection)
    {
        var authors = new Dictionary<long, ImmutableArray<string>.Builder>();
        foreach (var (bookId, name) in connection.Query(
            "SELECT book_authors.book_id, authors.name FROM book_authors JOIN authors ON authors.id = book_authors.author_id ORDER BY book_authors.book_id, book_authors.position",
            row => (row.GetInt64(0), row.GetString(1))))
        {
            if (!authors.TryGetValue(bookId, out var list)) authors[bookId] = list = ImmutableArray.CreateBuilder<string>();
            list.Add(name);
        }
        return connection.Query("""
            SELECT id, title, language, description, publisher, published, file_name, file_hash, file_size, source, source_id,
                added_at, opened_at, position_part, position_offset, progress, EXISTS (SELECT 1 FROM covers WHERE book_id = books.id)
            FROM books ORDER BY added_at DESC, id DESC
            """,
            row =>
            {
                var id = row.GetInt64(0);
                var origin = row.GetNullableString(9) is { } source ? new BookOrigin(source, row.GetString(10)) : null;
                var position = row.IsNull(13) ? (ReadingPosition?)null : new ReadingPosition(row.GetInt32(13), row.GetInt32(14));
                var opened = row.GetNullableInt64(12) is { } at ? DateTimeOffset.FromUnixTimeMilliseconds(at) : (DateTimeOffset?)null;
                var record = new BookRecord(row.GetString(1), authors.TryGetValue(id, out var names) ? names.ToImmutable() : [],
                    row.GetNullableString(2), row.GetNullableString(3), row.GetNullableString(4), row.GetNullableString(5),
                    row.GetString(6), row.GetString(7), row.GetInt64(8), origin, DateTimeOffset.FromUnixTimeMilliseconds(row.GetInt64(11)),
                    row.GetBoolean(16), opened, position, row.GetDouble(15));
                return (id, record);
            });
    }
}

/// <summary>
/// A library's database, opened and read off the UI thread, before <see cref="BookLibrary.Of"/> makes the library of
/// it; disposing it closes the database unless a library was made of it, which closes it itself.
/// </summary>
internal sealed class StoredLibrary : IAsyncDisposable
{
    private ExclusiveWorker<SqliteConnection>? _db;

    internal StoredLibrary(string folder, ExclusiveWorker<SqliteConnection> db, IReadOnlyList<(long Id, BookRecord Record)> rows,
        ImmutableDictionary<string, string> preferences)
    {
        Folder = folder;
        _db = db;
        Rows = rows;
        Preferences = preferences;
    }

    public string Folder { get; }

    public IReadOnlyList<(long Id, BookRecord Record)> Rows { get; }

    public ImmutableDictionary<string, string> Preferences { get; }

    /// <summary>Hands the database over, once, to the library made of it.</summary>
    internal ExclusiveWorker<SqliteConnection> Claim() =>
        Interlocked.Exchange(ref _db, null) ?? throw new InvalidOperationException("A library was already made of this, or it was closed.");

    public ValueTask DisposeAsync() => Interlocked.Exchange(ref _db, null)?.DisposeAsync() ?? ValueTask.CompletedTask;
}
