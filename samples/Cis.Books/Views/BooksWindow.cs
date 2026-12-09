using Cis.Books.Library;
using Cis.Platform;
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
        var window = UseWindow();
        Grid(rows: [Auto, Auto, Fill()], rowSpacing: 12, padding: Bind(() => new Thickness(24, window.SafeArea.Top + 12, 24, 16)), content: () =>
        {
            Label("Library", fontSize: 28, fontWeight: 700);
            Show(() => state.Problem.Value is not null, () =>
                Label(() => state.Problem.Value ?? "", row: 1, wrapping: TextWrapping.Wrap, foreground: Palette.Problem, accessibilityLabel: "Problem"));
            Switch(() => state.Library.Value, library =>
            {
                if (library is null) Label("Opening your library…", row: 2, foreground: Themed(Palette.Secondary));
                else Shelf(library, row: 2);
            });
        });
    }

    /// <summary>The books, newest first: for now a list of titles and authors.</summary>
    private static void Shelf(BookLibrary library, int row)
    {
        Show(() => library.Books.Value.IsEmpty,
            () => Label("No books yet. Open an EPUB file with Books to add it.", row: row, foreground: Themed(Palette.Secondary)),
            () => ScrollView(row: row, content: () => StackPanel(spacing: 10, content: () =>
                For(() => library.Books.Value, book => BookRow(book), key: book => book.Id))));
    }

    private static void BookRow(Book book)
    {
        StackPanel(spacing: 2, accessibilityLabel: book.Title, accessibilityRole: AccessibilityRole.ListItem, content: () =>
        {
            Label(book.Title, fontSize: 15, fontWeight: 600);
            Label(book.Byline, foreground: Themed(Palette.Secondary));
        });
    }
}
