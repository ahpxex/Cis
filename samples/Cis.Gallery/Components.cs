using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// What the gallery's pages are made of: a page with its header, examples on cards, how a control is used with the
/// keyboard and how assistive technology reads it.
/// </summary>
public static class Components
{
    /// <summary>The least width a page is laid out at: in a narrower window, it scrolls across.</summary>
    public const float PageMinWidth = 360;

    /// <summary>
    /// A page: its header (the title and what it shows, from <see cref="Catalog"/>) over the sections
    /// <paramref name="content"/> builds, scrolling when they are taller than the window, and across when the window is
    /// too narrow for them (<see cref="PageMinWidth"/>).
    /// </summary>
    public static void Page(GalleryPage page, Content content) =>
        ScrollView(horizontal: true, minContentWidth: PageMinWidth, content: () =>
        {
            StackPanel(spacing: 16, padding: 24, content: () =>
            {
                var info = Catalog.Of(page);
                PageHeader(info.Title, info.Summary);
                content();
            });
        });

    /// <summary>
    /// An example on a card: its title over what <paramref name="content"/> builds. What runs past the card's edge (text
    /// that doesn't wrap, a row of buttons in a narrow window) is cut there.
    /// </summary>
    public static void Example(string title, Content content) =>
        Card(clipToBounds: true, content: () =>
        {
            StackPanel(spacing: 12, content: () =>
            {
                Label(title, fontSize: 15, fontWeight: 650);
                content();
            });
        });

    /// <summary>
    /// A row of an example's variants (styles, states, sizes), each built by <see cref="Variant"/>: on as many lines
    /// as the width needs, their captions lined up along the bottom.
    /// </summary>
    public static void Variants(Content content) =>
        Flex(wrap: true, spacing: 20, lineSpacing: 14, alignItems: Alignment.End, content: content);

    /// <summary>One variant of a control: what <paramref name="content"/> builds, over a caption naming it.</summary>
    public static void Variant(string caption, Content content) =>
        StackPanel(spacing: 6, content: () =>
        {
            content();
            Label(caption, fontSize: 12, style: LabelStyle.Secondary);
        });

    /// <summary>Words under an example's controls: what using them did, or what to try.</summary>
    public static void Note(Prop<string> text) => Label(text, style: LabelStyle.Secondary, wrapping: TextWrapping.Wrap);

    /// <summary>Words under an example's controls that follow what using them did.</summary>
    public static void Note(Func<string> text) => Label(text, style: LabelStyle.Secondary, wrapping: TextWrapping.Wrap);

    /// <summary>How the page's controls are used with the keyboard: each key or keys, and what it does.</summary>
    public static void Keyboard(params (string Keys, string Does)[] keys) =>
        Group(header: "Keyboard", content: () =>
        {
            KeyValueList(padding: new Thickness(14, 10), content: () =>
            {
                foreach (var (what, does) in keys) KeyValue(what, does);
            });
        });

    /// <summary>How assistive technology (VoiceOver) reads the page's controls, and what it can do with them.</summary>
    public static void ScreenReader(string text) =>
        Group(header: "Screen readers", content: () => Label(text, wrapping: TextWrapping.Wrap, margin: new Thickness(14, 10)));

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
