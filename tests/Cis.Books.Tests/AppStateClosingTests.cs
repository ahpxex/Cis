using Cis.Books.Data;
using Cis.Books.Tests.Online;
using Cis.Platform.Headless;

namespace Cis.Books.Tests;

/// <summary>
/// The app closing or exiting while its library is still opening: the library's database is closed once it has
/// opened, and the library is never shown. On Windows a database left open keeps its folder from being deleted.
/// </summary>
public sealed class AppStateClosingTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-closing-");
    private readonly HeadlessPlatform _platform = new(new HeadlessOptions());

    public void Dispose() => _folder.Delete(recursive: true);

    /// <summary>Made as the app makes it, on its UI thread, whose posted work runs only as the test drives it.</summary>
    private AppState State() => _platform.RunAsApp(() =>
        new AppState(_folder.FullName, _platform.Dispatcher, BookFonts.Library, [], new FakeHttp((_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("No network in tests.")))));

    /// <summary>
    /// Whether no other connection has the library's database open: only then can a database leave write-ahead logging,
    /// which the library's is in while it is open. (The log file itself isn't told by: the system's SQLite on macOS keeps it.)
    /// </summary>
    private bool DatabaseIsClosed()
    {
        using var connection = SqliteConnection.Open(Path.Combine(_folder.FullName, "Library.sqlite"));
        try
        {
            return connection.Query("PRAGMA journal_mode = DELETE", row => row.GetString(0)).Single() == "delete";
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    [Fact]
    public void The_window_closing_while_the_library_opens_closes_it_once_open()
    {
        var state = State();

        // Nothing posted has run: the library, opened or not, hasn't reached the UI thread.
        _platform.RunAsApp(state.Close);
        _platform.RunUntil(() => state.Closed!.IsCompleted && state.Opening.IsCompleted);

        Assert.True(state.Closed!.IsCompletedSuccessfully);
        Assert.True(state.Opening.IsCompletedSuccessfully);
        Assert.Null(state.Library.Peek());
        Assert.True(DatabaseIsClosed());
    }

    [Fact]
    public async Task The_app_exiting_while_the_library_opens_closes_it_without_the_ui_thread()
    {
        var state = State();

        // As the app's exit does (BooksApp.OnExiting): posted work no longer runs, so the library is never shown.
        var finishing = _platform.RunAsApp(state.Finish);
        Assert.Null(state.Library.Peek());
        await finishing.WaitAsync(HeadlessPlatform.DefaultWait, TestContext.Current.CancellationToken);

        Assert.True(DatabaseIsClosed());
    }

    [Fact]
    public async Task An_open_library_is_closed_as_the_app_exits()
    {
        var state = State();
        _platform.RunUntil(() => state.Opening.IsCompleted);
        Assert.NotNull(state.Library.Peek());

        await _platform.RunAsApp(state.Finish).WaitAsync(HeadlessPlatform.DefaultWait, TestContext.Current.CancellationToken);

        Assert.True(DatabaseIsClosed());
    }
}
