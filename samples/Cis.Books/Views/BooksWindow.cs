using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Books;

/// <summary>The app's window: the books in the library, or what is happening while it opens.</summary>
public static class BooksWindow
{
    public static readonly Size DefaultSize = new(1000, 700);

    /// <summary>
    /// The smallest the window goes: the sidebar beside the shelf's title and its sort control, and (with no books)
    /// the empty library's message and both its buttons.
    /// </summary>
    public static readonly Size MinSize = new(600, 460);

    public static Window Create(AppState state, Size? size = null) =>
        // The app's own theme, following the system's appearance and contrast as the window's default would.
        Window("Books", theme: (scheme, contrast) => Palette.App(scheme, contrast), size: size ?? DefaultSize, minSize: MinSize,
            titleBar: TitleBarStyle.Overlay, extendsIntoSafeArea: true, placementName: "books",
            onClosed: state.Close, content: () => Content(state));

    private static void Content(AppState state)
    {
        var window = UseWindow();
        AskBeforeStoppingDownloads(state, window);
        // While a book is read its page runs up under the window's buttons, so they are drawn as the page is light or
        // dark: night paper in a light system, sepia in a dark one. In a high contrast theme the page is the system's,
        // and so are they.
        _ = new Effect(() => window.Appearance = state.Reading.Value is null || window.Contrast.Colors is not null ? null
            : Palette.Page(Palette.App(window.ColorScheme, window.Contrast), state.Preferences.Look.Value).Dark ? ColorScheme.Dark : ColorScheme.Light);
        // The library's messages are on its pages: one that comes while a book is read (a file opened from the Finder
        // that isn't a book) shows over the page as well, one at a time.
        Toast? told = null;
        _ = new Effect(() =>
        {
            if (state.Problem.Value is not { } problem || state.Reading.Peek() is null) return;
            told?.Close();
            told = window.ShowToast(new Toast(problem) { Style = NoticeStyle.Error });
        });
        // A download fails out of sight (another page shows, a book is read), its cell saying so only where it is: read
        // out which book and why, wherever the user is.
        Switch(() => state.Downloads.Value, downloads =>
        {
            if (downloads is null) return;
            For(downloads.All, download => Problems.Announce(() =>
                download.Problem.Value is { } problem ? $"“{download.Book.Title}” couldn't be downloaded: {problem}" : null));
        });
        Switch(() => state.Reading.Value, session =>
        {
            if (session is null) LibraryView.Create(state);
            else ReaderView.Create(state, session);
        });
    }

    /// <summary>
    /// Closing the window (which ends the app) while books download asks first, with the system's alert on the window:
    /// the downloads stop, and carry on from where they were the next time. Unless the user said not to ask again.
    /// With another dialog up (adding books) it doesn't close, as that one is answered first.
    /// </summary>
    private static void AskBeforeStoppingDownloads(AppState state, Window window)
    {
        var answered = false;
        var asking = false;
        void OnClosing(CloseRequest request)
        {
            if (answered || !state.AsksBeforeStoppingDownloads.Peek() || state.DownloadsUnderWay is not (> 0 and var count))
                return;
            request.Cancel = true;
            if (asking) return;
            // A dialog of the window's (adding books) is up: it is answered first, as AppKit has a window with a sheet
            // up refuse to close; the system's sound says so.
            if (window.IsDialogUp)
            {
                window.Application?.Beep();
                return;
            }
            asking = true;
            _ = window.Dispatcher.Observe(Ask(count));
        }

        async Task Ask(int count)
        {
            AlertResult answer;
            try
            {
                answer = await window.ShowAlertAsync(new AlertOptions
                {
                    Title = count == 1 ? "Stop downloading a book?" : $"Stop downloading {count} books?",
                    Message = "Books quits as its window closes. The downloads carry on from where they were the next time you open it.",
                    Buttons = [new AlertButton("Quit"), new AlertButton("Cancel") { IsCancel = true }],
                    SuppressionText = "Don't ask again",
                });
            }
            finally
            {
                asking = false;
            }
            if (answer.Button != 0) return;
            if (answer.Suppressed) state.StopAskingBeforeStoppingDownloads();
            answered = true;
            window.Close();
        }

        window.Closing += OnClosing;
        OnCleanup(() => window.Closing -= OnClosing);
    }
}
