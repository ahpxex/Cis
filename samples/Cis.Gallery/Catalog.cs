namespace Cis.Gallery;

/// <summary>
/// A page of the gallery: the group the sidebar lists it under, its title, what it shows, and the controls it shows
/// (by their markup function's name, which finding a control matches too).
/// </summary>
public sealed record PageInfo(GalleryPage Page, string Group, string Title, string Summary, IReadOnlyList<string> Controls);

/// <summary>
/// The gallery's pages, in the order the sidebar lists them under their groups, and how each is built. Every
/// <see cref="GalleryPage"/> has one entry; each page is a component in its own file under Pages/.
/// </summary>
public static class Catalog
{
    /// <summary>The groups, in the sidebar's order.</summary>
    public static IReadOnlyList<string> Groups { get; } = ["Basics", "Layout", "Collections", "Drawing"];

    /// <summary>Every page, in the sidebar's order: by group, then as each group lists them.</summary>
    public static IReadOnlyList<PageInfo> Pages { get; } =
    [
        new(GalleryPage.Text, "Basics", "Text", "Labels in any script, shaped, laid out and drawn by Cis itself.", ["Label"]),
        new(GalleryPage.Buttons, "Basics", "Buttons", "Controls pressed with the pointer, or with Space and Enter once Tab gives them focus.",
            ["Button", "CheckBox", "RadioButton", "ComboBox"]),
        new(GalleryPage.Sliders, "Basics", "Sliders and progress",
            "Sliders are dragged, or stepped with the arrow keys, Page Up and Page Down, Home and End once Tab gives them focus. Progress bars show how far work has gone, or that it goes on.",
            ["Slider", "ProgressBar"]),
        new(GalleryPage.Input, "Basics", "Text input", "Boxes the user types in, with input methods, selection, the clipboard and undo.", ["TextBox"]),
        new(GalleryPage.Layout, "Layout", "Layout", "Panels that place their children: resize the window to see them share the room.",
            ["Grid", "StackPanel", "Flex", "Box", "SplitView", "TreeView"]),
        new(GalleryPage.Changes, "Collections", "Changing list",
            "One list changed item by item, shown twice: each view builds, moves and disposes only what a change touched.", ["For", "VirtualList"]),
        new(GalleryPage.List, "Collections", "Long list", $"{ListPage.ItemCount:N0} items, of which only the rows in view exist.", ["VirtualList"]),
        new(GalleryPage.Drawing, "Drawing", "Drawing", "What the app draws itself, with the same drawing the controls use.", ["Paint", "Clock"]),
    ];

    /// <summary>The entry of <paramref name="page"/>.</summary>
    public static PageInfo Of(GalleryPage page)
    {
        foreach (var info in Pages)
        {
            if (info.Page == page) return info;
        }
        throw new ArgumentOutOfRangeException(nameof(page), page, "Not a page of the gallery.");
    }

    /// <summary>
    /// Whether finding <paramref name="search"/> shows <paramref name="info"/>: every word of it in the page's title,
    /// its group or the names of its controls, ignoring case. Nothing to find shows every page.
    /// </summary>
    public static bool Matches(PageInfo info, string search)
    {
        foreach (var word in search.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Contains(info.Title, word) && !Contains(info.Group, word) && !info.Controls.Any(control => Contains(control, word))) return false;
        }
        return true;
    }

    /// <summary>Builds <paramref name="page"/>, which keeps what it shares with the window's other pages in <paramref name="state"/>.</summary>
    public static void Build(GalleryPage page, GalleryState state)
    {
        switch (page)
        {
            case GalleryPage.Text:
                TextPage.Build();
                break;
            case GalleryPage.Buttons:
                ButtonsPage.Build();
                break;
            case GalleryPage.Sliders:
                SlidersPage.Build(state.Level, state.Busy);
                break;
            case GalleryPage.Input:
                InputPage.Build(state.Name);
                break;
            case GalleryPage.Layout:
                LayoutPage.Build();
                break;
            case GalleryPage.Drawing:
                DrawingPage.Build(state.Animating);
                break;
            case GalleryPage.Changes:
                ChangesPage.Build(state.Tasks);
                break;
            case GalleryPage.List:
                ListPage.Build();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(page), page, "Not a page of the gallery.");
        }
    }

    private static bool Contains(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);
}
