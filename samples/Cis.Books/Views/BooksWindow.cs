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
        // The app's own theme, following the system's appearance as the window's default would. While a book is read
        // its page runs up under the window's buttons, so they are drawn as the page is light or dark: night paper in a
        // light system, sepia in a dark one.
        var window = UseWindow();
        _ = new Effect(() =>
        {
            var scheme = window.ColorScheme;
            var buttons = state.Reading.Value is null ? scheme
                : Palette.Page(Palette.App(scheme), state.Preferences.Look.Value).Dark ? ColorScheme.Dark : ColorScheme.Light;
            window.Theme = Palette.App(scheme, buttons);
        });
        Switch(() => state.Reading.Value, session =>
        {
            if (session is null) LibraryView.Create(state);
            else ReaderView.Create(state, session);
        });
    }
}
