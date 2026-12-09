using Cis.UI;

namespace Cis.Books;

/// <summary>
/// The e-book reader: one window over the library in a folder, which opens in the background; the books named are
/// added once it has.
/// </summary>
public sealed class BooksApp : Application
{
    public BooksApp(string folder, IReadOnlyList<string>? imports = null)
        : base(app =>
        {
            var state = new AppState(folder, app.Dispatcher, app.Fonts, imports ?? []);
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
}
