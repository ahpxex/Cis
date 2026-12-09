using Cis.Books.Epub;
using Cis.Books.Library;
using Cis.Reactive;
using Cis.Threading;

namespace Cis.Books;

/// <summary>
/// The app's state, apart from its controls: the library once it is open, and what went wrong if something did.
/// Starts opening the library when made; on the UI thread.
/// </summary>
public sealed class AppState
{
    public AppState(string folder, Dispatcher dispatcher, IReadOnlyList<string> imports)
    {
        ArgumentNullException.ThrowIfNull(imports);
        Opening = Open(folder, dispatcher, imports);
    }

    /// <summary>The library, once it is open; null until then, or if it couldn't be.</summary>
    public Signal<BookLibrary?> Library { get; } = new(null);

    /// <summary>What the user should hear went wrong (the library didn't open, a book couldn't be added); null for nothing.</summary>
    public Signal<string?> Problem { get; } = new(null);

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
        foreach (var path in imports) await Import(path);
    }

    /// <summary>Adds the book at <paramref name="path"/>, telling the user if it can't be.</summary>
    public async Task Import(string path)
    {
        if (Library.Peek() is not { } library) return;
        try
        {
            await library.Import(path);
        }
        catch (Exception ex) when (ex is InvalidBookException or IOException or UnauthorizedAccessException)
        {
            Problem.Value = $"“{Path.GetFileName(path)}” couldn't be added: {ex.Message}";
        }
    }

    /// <summary>Closing the library, once the window closed: done when the work given it is, and it is closed.</summary>
    public Task? Closed { get; private set; }

    /// <summary>Closes the library once the work given it is done (see <see cref="Closed"/>).</summary>
    public void Close() => Closed ??= Library.Peek()?.Close() ?? Task.CompletedTask;

    /// <summary>
    /// Finishes the library's work and closes it, needing no UI thread: for after the app's loop has ended, so the
    /// writes still queued (the last reading position) are made before the process exits.
    /// </summary>
    public Task Finish() => Library.Peek()?.DisposeAsync().AsTask() ?? Task.CompletedTask;
}
