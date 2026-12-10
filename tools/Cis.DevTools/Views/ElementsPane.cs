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
    public static void Build(Inspector inspector)
    {
        Grid(rows: [Auto, Fill()], content: () =>
        {
            PaneHeader.Build("Elements", () => inspector.Tree.Value is { } tree ? Count(tree.Count) : "", row: 0);
            Box(row: 1, content: () =>
                Show(() => inspector.Tree.Value?.Root is not null,
                    then: () => Tree(inspector),
                    otherwise: () => Label(() => inspector.Connection.Value == ConnectionState.Connected
                            ? inspector.WindowId.Value is null ? "The app has no window open." : "Fetching the elements…"
                            : "Start the app with CIS_AUTOMATION set to the socket DevTools was given; it connects when the app serves.",
                        wrapping: TextWrapping.Wrap, foreground: Themed(t => t.SecondaryForeground), margin: 16)));
        });
    }

    private static string Count(int elements) => elements == 1 ? "1 element" : $"{elements} elements";

    private static void Tree(Inspector inspector)
    {
        var rows = inspector.Rows;
        TreeView(Bind(() => rows.Value.Count),
            template: index => Row(inspector, index),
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

    /// <summary>A row: the element's type, its name, and its flags; dimmed while hidden or disabled.</summary>
    private static void Row(Inspector inspector, IReadOnlySignal<int> index)
    {
        var node = Bind(() => NodeAt(inspector.Rows, index.Value));
        Flex(alignItems: Alignment.Center, spacing: 6, padding: new Thickness(0, 0, 8, 0),
            opacity: Bind(() => node.Value is { } n && (n.Has("hidden") || n.Has("disabled")) ? 0.5f : 1f),
            content: () =>
            {
                Label(() => node.Value?.Type ?? "", foreground: Themed(Palette.TypeName), maxLines: 1, shrink: 0);
                Label(() => node.Value?.Name is { } name ? $"\"{name}\"" : "", maxLines: 1, shrink: 1, minWidth: 0,
                    visible: Bind(() => node.Value?.Name is not null));
                Label(() => node.Value is { Flags.Count: > 0 } n ? string.Join(" ", n.Flags) : "",
                    fontSize: Palette.SmallSize, foreground: Themed(t => t.SecondaryForeground), maxLines: 1, shrink: 1, minWidth: 0,
                    visible: Bind(() => node.Value is { Flags.Count: > 0 }));
            });
    }
}
