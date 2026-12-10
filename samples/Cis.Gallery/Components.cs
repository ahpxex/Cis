using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>The pieces the gallery's pages are made of: the page frame, cards, titles and captions.</summary>
public static class Components
{
    /// <summary>The least width a page is laid out at: in a narrower window, it scrolls across.</summary>
    public const float PageMinWidth = 360;

    /// <summary>
    /// A page: its title and what it shows, over the sections <paramref name="content"/> builds, scrolling when they
    /// are taller than the window, and across when the window is too narrow for them (<see cref="PageMinWidth"/>).
    /// </summary>
    public static void Page(string title, string description, Content content) =>
        ScrollView(horizontal: true, minContentWidth: PageMinWidth, content: () =>
        {
            StackPanel(spacing: 16, padding: 24, content: () =>
            {
                PageTitle(title, description);
                content();
            });
        });

    /// <summary>A page's title, and under it what the page shows.</summary>
    public static void PageTitle(string title, string description) =>
        StackPanel(spacing: 4, content: () =>
        {
            Label(title, fontSize: 26, fontWeight: 700);
            Caption(() => Label(description));
        });

    /// <summary>A card with a title over what <paramref name="content"/> builds.</summary>
    public static void Section(string title, Content content) =>
        Card(padding: 16, content: () =>
        {
            StackPanel(spacing: 12, content: () =>
            {
                Title(title);
                content();
            });
        });

    public static void Title(string text) => Label(text, fontSize: 17, fontWeight: 650);

    /// <summary>A raised surface in the theme's colors, holding what <paramref name="content"/> builds as a box does.</summary>
    public static void Card(
        Content content,
        Thickness? padding = null,
        Thickness? margin = null,
        float cornerRadius = 10,
        int? row = null,
        int? column = null)
    {
        // What runs past the edge (text that doesn't wrap, a row of buttons in a narrow window) is cut there.
        Box(background: Themed(t => t.Surface), borderBrush: Themed(t => t.Border), borderWidth: 1,
            cornerRadius: cornerRadius, clipToBounds: true, padding: padding, margin: margin, row: row, column: column,
            content: content);
    }

    /// <summary>Holds text of less importance: text inside it draws in the theme's secondary color.</summary>
    public static void Caption(Content content)
    {
        Box(foreground: Themed(t => t.SecondaryForeground), content: content);
    }

    /// <summary>A colored tile with white text: what the layout page arranges.</summary>
    public static void Swatch(
        string text,
        Color color,
        int? row = null,
        int? column = null,
        int? columnSpan = null,
        Alignment? horizontalAlignment = null,
        Alignment? verticalAlignment = null,
        float? grow = null) =>
        Box(background: color, cornerRadius: 6, padding: new Thickness(12, 8), row: row, column: column, columnSpan: columnSpan,
            horizontalAlignment: horizontalAlignment, verticalAlignment: verticalAlignment, grow: grow, content: () =>
            {
                Label(text, foreground: Colors.White, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center);
            });
}
