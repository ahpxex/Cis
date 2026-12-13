using Cis.UI;

namespace Cis.Books;

/// <summary>
/// The e-book reader: one window over the library in a folder, which opens in the background; the books named are
/// added once it has.
/// </summary>
public sealed class BooksApp : Application
{
    /// <param name="http">What books and catalogs are fetched through: the network unless given (tests give a server in memory).</param>
    public BooksApp(string folder, IReadOnlyList<string>? imports = null, HttpMessageHandler? http = null)
        : base(app =>
        {
            var state = new AppState(folder, app.Dispatcher, app.Fonts, imports ?? [], http);
            ((BooksApp)app).State = state;
            return BooksWindow.Create(state);
        })
    {
    }

    /// <summary>Where the app keeps its library: <c>~/Library/Application Support/Cis Books</c> on macOS.</summary>
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "Cis Books");

    /// <summary>The state of the app's window, once it is open.</summary>
    public AppState? State { get; private set; }

    protected override void OnStarted()
    {
        Icon = AppIcon.Load();
        base.OnStarted();
    }

    /// <summary>
    /// The window has closed and the app ends: what the library still has queued (the last reading position) is written
    /// before the process exits, which it may do as soon as this returns (when macOS ends the app at log out).
    /// </summary>
    public override void OnExiting() => State?.Finish().GetAwaiter().GetResult();
}
