using Cis.Platform;
using Cis.Reactive;
using Cis.UI;

namespace Cis.Books;

/// <summary>
/// The e-book reader: one window over the library in a folder, which opens in the background; the books named are
/// added once it has. The Dock icon shows how far the books coming from the catalogs are, and the computer doesn't sleep
/// while they come; the books read are the recent documents the system lists for the app (its Dock menu), which open
/// to read again from there.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "An app ends with the platform's run, not when disposed: it stops following the downloads as it exits (OnExiting).")]
public sealed class BooksApp : Application
{
    /// <param name="http">What books and catalogs are fetched through: the network unless given (tests give a server in memory).</param>
    public BooksApp(string folder, IReadOnlyList<string>? imports = null, HttpMessageHandler? http = null)
        : base(app =>
        {
            var state = new AppState(folder, app.Dispatcher, app.Fonts, imports ?? [], http, app.Platform.Secrets);
            ((BooksApp)app).State = state;
            return BooksWindow.Create(state);
        })
    {
    }

    /// <summary>Where the app keeps its library: <c>~/Library/Application Support/Cis Books</c> on macOS.</summary>
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "Cis Books");

    private Effect? _downloadsEnded;
    private Effect? _readNoted;
    private IDisposable? _attention;
    private IDisposable? _awake;

    /// <summary>The state of the app's window, once it is open.</summary>
    public AppState? State { get; private set; }

    protected override void OnStarted()
    {
        Icon = AppIcon.Load();
        base.OnStarted();
        // The books coming from the catalogs, over the Dock icon, the computer kept awake while they come; once they
        // have all come (or stopped), a bounce if the user is in another app.
        var progress = new Computed<double?>(() => State?.Downloads.Value?.Progress);
        Tile.Progress = progress;
        var underWay = new Computed<bool>(() => progress.Value is not null);
        var wasUnderWay = false;
        // Each book opened to read is put first among the recent documents.
        _readNoted = new Effect(() =>
        {
            if (State?.Reading.Value is { } session && State.Library.Peek() is { } library) AddRecentDocument(library.PathOf(session.Book));
        });
        _downloadsEnded = new Effect(() =>
        {
            var now = underWay.Value;
            if (now == wasUnderWay) return;
            if (now)
            {
                _awake = PreventSleep("Downloading books");
            }
            else
            {
                _awake?.Dispose();
                _awake = null;
                _attention?.Dispose();
                _attention = Tile.RequestAttention();
            }
            wasUnderWay = now;
        });
    }

    /// <summary>
    /// The user opened books with the app from outside it (the Finder, its Dock icon, Open With; the bundle declares
    /// EPUB books): they are added to the library, and one alone is opened to read (<see cref="AppState.OpenFiles"/>).
    /// </summary>
    protected override void OnOpenFiles(IReadOnlyList<PickedFile> files)
    {
        base.OnOpenFiles(files);
        // The window (and its state) opens as the app starts, before the system tells it of any file.
        if (State is { } state) _ = state.OpenFiles(files);
    }

    /// <summary>
    /// The app was started again on this library while it runs (<see cref="CommandLine.InstanceId"/>): the books that run
    /// was given are opened here, as from the Finder, and the window comes forward.
    /// </summary>
    protected override void OnSecondInstance(SecondInstance instance)
    {
        base.OnSecondInstance(instance);
        // The library is this one's (the run's id says so): only its books matter.
        var books = CommandLine.Parse(instance.Arguments, instance.WorkingDirectory, defaultLibrary: "").Books;
        if (State is { } state && books.Count > 0) _ = state.OpenFiles([.. books.Select(path => new PickedFile(path))]);
        MainWindow?.Activate();
    }

    /// <summary>
    /// The window has closed and the app ends: what the library still has queued (the last reading position) is written
    /// before the process exits, which it may do as soon as this returns (when macOS ends the app at log out).
    /// </summary>
    public override void OnExiting()
    {
        // The downloads stop as the library closes: that isn't them having come.
        _downloadsEnded?.Dispose();
        _readNoted?.Dispose();
        _attention?.Dispose();
        _awake?.Dispose();
        State?.Finish().GetAwaiter().GetResult();
    }
}
