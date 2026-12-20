using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.DevTools;

/// <summary>
/// The element tree of the window inspected: a row for each element whose ancestors show their children, with its
/// type, its name and what sets it apart. The row the pointer is over is highlighted in the app's window; the row
/// selected shows its element's details.
/// </summary>
public static class ElementsPane
{
    public static void Build(Inspector inspector, ViewState view)
    {
        Grid(rows: [Auto, Fill()], content: () =>
        {
            PaneHeader.Build("Elements", () => Note(inspector, view), row: 0, actions: () =>
                // Typing selects the first element whose type or name holds the words; Return the next.
                PaneHeader.SearchField(view.ElementSearch, "Find", "Find elements", () => inspector.Tree.Value is not null, width: 150,
                    onTextChanged: query => inspector.FindNext(query, fromStart: true),
                    onSubmit: () => inspector.FindNext(view.ElementSearch.Peek())));
            Box(row: 1, content: () =>
                Show(() => inspector.Tree.Value?.Root is not null,
                    then: () => Tree(inspector, view),
                    otherwise: () => PaneHeader.EmptyMessage(() => inspector.Connection.Value == ConnectionState.Connected
                            ? inspector.WindowId.Value is null ? "The app has no window open." : "Fetching the elements…"
                            : "Start the app with CIS_AUTOMATION set to the socket DevTools was given; it connects when the app serves.")));
        });
    }

    private static string Count(int elements) => elements == 1 ? "1 element" : $"{elements} elements";

    /// <summary>The header's note: how many elements, or, while searching, which match is selected of how many.</summary>
    private static string Note(Inspector inspector, ViewState view)
    {
        if (inspector.Tree.Value is not { } tree) return "";
        if (view.ElementSearch.Value.Trim().Length == 0) return Count(tree.Count);
        var matches = view.ElementMatches.Value;
        if (matches.Count == 0) return "no match";
        var at = matches.FindIndex(n => n.Id == inspector.Selected.Value);
        return at < 0 ? $"{matches.Count} found" : $"{at + 1} of {matches.Count}";
    }

    private static void Tree(Inspector inspector, ViewState view)
    {
        var rows = inspector.Rows;
        TreeView(Bind(() => rows.Value.Count),
            template: index => Row(inspector, view, index),
            level: i => NodeAt(rows, i)?.Depth ?? 0,
            expanded: i => rows.Value is var shown && i < shown.Count && shown[i].Node.Children.Count > 0 ? shown[i].Expanded : null,
            itemKey: i => NodeAt(rows, i)?.Key,
            selected: new Binding<int>(
                () => IndexOf(rows.Value, inspector.Selected.Value),
                i =>
                {
                    if (NodeAt(rows, i) is { } node && node.Id != inspector.Selected.Peek()) inspector.Select(node.Id);
                }),
            onExpand: (i, expand) =>
            {
                if (NodeAt(rows, i) is { } node) inspector.Expand(node.Id, expand);
            },
            onHover: i => inspector.Hover(NodeAt(rows, i)?.Id),
            rowHeight: Palette.RowHeight, padding: new Thickness(4, 4, 4, 4),
            accessibilityLabel: "Elements");
    }

    /// <summary>The element of the row at <paramref name="index"/>, or null past the rows (a row's template asks while they change).</summary>
    private static ElementNode? NodeAt(Computed<IReadOnlyList<TreeRow>> rows, int index)
    {
        var shown = rows.Value;
        return index >= 0 && index < shown.Count ? shown[index].Node : null;
    }

    private static int IndexOf(IReadOnlyList<TreeRow> rows, long? id)
    {
        if (id is not { } selected) return -1;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Node.Id == selected) return i;
        }
        return -1;
    }

    /// <summary>
    /// A row: the element's type and its name, colored as a web inspector colors a tag and a string, and its flags as
    /// badges; dimmed while hidden or disabled, bold when it matches the search. Selected in a theme whose selection has
    /// a text color of its own (a high contrast theme's), its words are in that; there, dimmed is the theme's disabled
    /// text color rather than translucent, as nothing else is.
    /// </summary>
    /// <remarks>
    /// A deep row has little room beside its indent, and how little depends on the fonts (a wide monospace face leaves
    /// less): the name gives way first, then the type and the flags share what is still too long, each ending in an
    /// ellipsis, and a row too deep for even those clips them at its edge rather than drawing over the details.
    /// </remarks>
    /// <summary>
    /// How much more than the type and the flags a row's name gives up when the row is too long: far more, so the name
    /// is cut to its ellipsis before the others lose a letter.
    /// </summary>
    private const float NameShrink = 1000;

    private static void Row(Inspector inspector, ViewState view, IReadOnlySignal<int> index)
    {
        var node = Bind(() => NodeAt(inspector.Rows, index.Value));
        var matches = Bind(() => node.Value is { } n && view.ElementMatches.Value.Contains(n));
        var selected = Bind(() => node.Value is { } n && n.Id == inspector.Selected.Value);
        var dimmed = Bind(() => node.Value is { } n && (n.Has("hidden") || n.Has("disabled")));
        Flex(alignItems: Alignment.Center, spacing: 6, padding: new Thickness(0, 0, 8, 0), clipToBounds: true,
            opacity: Themed(t => dimmed.Value && !Palette.IsHighContrast(t) ? 0.5f : 1f),
            content: () =>
            {
                Label(() => node.Value?.Type ?? "", font: Palette.Code, fontSize: Palette.SmallSize, foreground: Themed(t => Words(t, Palette.TypeName(t))),
                    maxLines: 1, shrink: 1, fontWeight: Bind(() => matches.Value ? 700f : 400f));
                Label(() => node.Value?.Name is { } name ? $"\"{name}\"" : "", font: Palette.Code, fontSize: Palette.SmallSize,
                    foreground: Themed(t => Words(t, Palette.NameText(t))), maxLines: 1, shrink: NameShrink, minWidth: 0,
                    fontWeight: Bind(() => matches.Value ? 700f : 400f),
                    visible: Bind(() => node.Value?.Name is not null));
                For(() => node.Value?.Flags ?? [], flag => Badge(flag, shrink: 1), key: flag => flag);
            });

        Color Words(Theme theme, Color own) =>
            Palette.OnRow(theme, dimmed.Value && Palette.IsHighContrast(theme) ? theme.DisabledForeground : own, selected.Value);
    }
}
