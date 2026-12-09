using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Books;

/// <summary>The app's window: the books in the library, or what is happening while it opens.</summary>
public static class BooksWindow
{
    public static readonly Size DefaultSize = new(1000, 700);

    public static Window Create(AppState state, Size? size = null) =>
        Window("Books", size: size ?? DefaultSize, titleBar: TitleBarStyle.Overlay, extendsIntoSafeArea: true,
            onClosed: state.Close, content: () => Content(state));

    private static void Content(AppState state)
    {
        // The app's own theme, following the system's appearance as the window's default would.
        var window = UseWindow();
        _ = new Effect(() => window.Theme = Palette.App(window.ColorScheme));
        Switch(() => state.Reading.Value, session =>
        {
            if (session is null) LibraryView.Create(state);
            else ReaderView.Create(state, session);
        });
    }
}
