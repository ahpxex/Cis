using Cis.Books.Epub;
using Cis.Books.Library;
using Cis.Books.Reading;
using Cis.Reactive;
using Cis.Text;
using Cis.Threading;
using Cis.UI;

namespace Cis.Books;

/// <summary>
/// The app's state, apart from its controls: the library once it is open, the book being read, and what went wrong
/// if something did. Starts opening the library when made; on the UI thread.
/// </summary>
public sealed class AppState
{
    private readonly Dispatcher _dispatcher;
    private readonly FontLibrary _fonts;
    // Books closed whose files may still be closing, which closing the app waits for.
    private readonly List<Task> _closingBooks = [];

    /// <param name="fonts">The fonts books are set in: the app's.</param>
    /// <param name="imports">
    /// Files to add to the library once it is open; one file alone (as when the user opens a book with the app) is
    /// opened to read as well.
    /// </param>
    public AppState(string folder, Dispatcher dispatcher, FontLibrary fonts, IReadOnlyList<string> imports)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(imports);
        _dispatcher = dispatcher;
        _fonts = fonts;
        Opening = Open(folder, dispatcher, imports);
    }

    /// <summary>How books are set: in the system's book faces where it has them, at a size for reading.</summary>
    public static FlowSettings Settings { get; } = new()
    {
        BodyFamilies = ["New York", "Iowan Old Style", "Georgia", "Times New Roman"],
        MonospaceFamilies = ["SF Mono", "Menlo", "Courier New"],
        Size = 19,
        LineHeight = 1.45f,
    };

    /// <summary>The library, once it is open; null until then, or if it couldn't be.</summary>
    public Signal<BookLibrary?> Library { get; } = new(null);

    /// <summary>What the user should hear went wrong (the library didn't open, a book couldn't be added); null for nothing.</summary>
    public Signal<string?> Problem { get; } = new(null);

    /// <summary>The book being read; null while the library is shown.</summary>
    public Signal<ReadingSession?> Reading { get; } = new(null);

    /// <summary>Whether books are read a page at a time or scrolled.</summary>
    public Signal<ReadingMode> Mode { get; } = new(ReadingMode.Paged);

    /// <summary>Opening the library and adding the books given: done when both are, never failing (failures go to <see cref="Problem"/>).</summary>
    public Task Opening { get; }

    private async Task Open(string folder, Dispatcher dispatcher, IReadOnlyList<string> imports)
    {
        BookLibrary library;
        try
        {
            library = await BookLibrary.Open(folder, dispatcher);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Data.SqliteException or InvalidOperationException)
        {
            Problem.Value = $"The library in “{folder}” couldn't be opened: {ex.Message}";
            return;
        }
        Library.Value = library;
        Book? added = null;
        foreach (var path in imports) added = await Import(path);
        if (imports.Count == 1 && added is not null) await Read(added);
    }

    /// <summary>Adds the book at <paramref name="path"/>, telling the user if it can't be; gives the book, or null if it couldn't be added.</summary>
    public async Task<Book?> Import(string path)
    {
        if (Library.Peek() is not { } library) return null;
        try
        {
            return await library.Import(path);
        }
        catch (Exception ex) when (ex is InvalidBookException or IOException or UnauthorizedAccessException)
        {
            Problem.Value = $"“{Path.GetFileName(path)}” couldn't be added: {ex.Message}";
            return null;
        }
    }

    /// <summary>
    /// Opens <paramref name="book"/> to read, in place of the one open (if any), telling the user if it can't be; done
    /// once it shows (or couldn't).
    /// </summary>
    public Task OpenBook(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        // Called from a click, which doesn't wait: a failure it doesn't expect is a bug, thrown where the app's go.
        return OffThread.Observe(_dispatcher, Read(book));
    }

    private async Task Read(Book book)
    {
        if (Library.Peek() is not { } library || Closed is not null) return;
        CloseBook();
        ReadingSession session;
        try
        {
            session = await ReadingSession.Open(library, book, _fonts, Settings, _dispatcher);
        }
        catch (Exception ex) when (ex is InvalidBookException or IOException or UnauthorizedAccessException)
        {
            Problem.Value = $"“{book.Title}” couldn't be opened: {ex.Message}";
            return;
        }
        // The window closed, or another book was opened, while this one was.
        if (Closed is not null || Reading.Peek() is not null)
        {
            await session.Close();
            return;
        }
        Problem.Value = null;
        Reading.Value = session;
        await session.Opening;
    }

    /// <summary>Closes the book being read, saving the reader's place, and shows the library.</summary>
    public void CloseBook()
    {
        if (Reading.Peek() is not { } session) return;
        Reading.Value = null;
        _closingBooks.Add(session.DisposeAsync().AsTask());
    }

    /// <summary>Closing the book and the library, once the window closed: done when the work given them is, and they are closed.</summary>
    public Task? Closed { get; private set; }

    /// <summary>
    /// Closes the book being read (saving the reader's place), then the library once the work given it is done (see
    /// <see cref="Closed"/>).
    /// </summary>
    public void Close()
    {
        if (Closed is not null) return;
        CloseBook();
        // The place is saved before the library closes, which waits for it to be written.
        var library = Library.Peek()?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        Closed = OffThread.Complete(_dispatcher, Task.WhenAll([.. _closingBooks, library]));
    }

    /// <summary>
    /// Finishes the library's work and closes it and the book, needing no UI thread: for after the app's loop has
    /// ended, so the writes still queued (the last reading position) are made before the process exits.
    /// </summary>
    public Task Finish() => Task.WhenAll([.. _closingBooks, Library.Peek()?.DisposeAsync().AsTask() ?? Task.CompletedTask]);
}
