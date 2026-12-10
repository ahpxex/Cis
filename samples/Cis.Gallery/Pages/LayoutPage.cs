using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// The panels: grids with sized and shared columns, stacks, flexible rows that wrap and grow, boxes that layer their
/// children, and split views whose divider the user drags, beside a tree of folders.
/// </summary>
public static class LayoutPage
{
    private static readonly Color s_blue = Color.FromRgb(88, 101, 242);
    private static readonly Color s_green = Color.FromRgb(46, 160, 67);
    private static readonly Color s_pink = Color.FromRgb(235, 69, 158);
    private static readonly Color s_orange = Color.FromRgb(255, 140, 0);
    private static readonly Color s_pane = Color.FromRgba(128, 128, 128, 30);

    public static void Build() =>
        Page("Layout", "Panels that place their children: resize the window to see them share the room.", () =>
        {
            Section("Grid", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    Label("Columns that are sized to their content, or share what is left by weight:");
                    Grid(columns: [Auto, Fill(), Fill(2)], rows: [Auto, Auto], columnSpacing: 8, rowSpacing: 8, content: () =>
                    {
                        Swatch("Auto", s_blue);
                        Swatch("1 share", s_green, column: 1);
                        Swatch("2 shares", s_pink, column: 2);
                        Swatch("Spanning all three columns", s_orange, row: 1, columnSpan: 3);
                    });
                }));
            Section("Stack", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    Label("One after another, across or down:");
                    StackPanel(Orientation.Horizontal, spacing: 8, content: () =>
                    {
                        Swatch("One", s_blue);
                        Swatch("Two", s_green);
                        Swatch("Three", s_pink);
                    });
                }));
            Section("Flex", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    Label("A row that wraps when it is full, a child that grows into the room left, and a spacer that pushes what follows it to the end:");
                    Flex(wrap: true, spacing: 8, lineSpacing: 8, content: () =>
                    {
                        Swatch("Children", s_blue);
                        Swatch("go on to", s_green);
                        Swatch("the next line", s_pink);
                        Swatch("when this one is full", s_orange);
                    });
                    Flex(spacing: 8, content: () =>
                    {
                        Swatch("Grows", s_blue, grow: 1);
                        Swatch("Keeps its size", s_green);
                    });
                    Flex(spacing: 8, content: () =>
                    {
                        Swatch("Start", s_pink);
                        Spacer();
                        Swatch("End", s_orange);
                    });
                }));
            Section("Layers", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    Label("A box draws its children over one another, each placed by its own alignment:");
                    Box(width: 180, height: 76, horizontalAlignment: Alignment.Start, cornerRadius: 8,
                        background: Color.FromRgba(128, 128, 128, 40), content: () =>
                    {
                        Swatch("Under", Color.FromRgb(120, 130, 150), horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start);
                        Swatch("Over", Color.FromRgba(46, 104, 224, 220), horizontalAlignment: Alignment.End, verticalAlignment: Alignment.End);
                        Swatch("Center", s_orange, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center);
                    });
                }));
            Section("Split view and tree", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    Label("A split view's divider shares the room between its panes: drag it, or Tab to it and move it with the arrow keys; each pane keeps a least size. On the left, a tree: click a triangle, double-click a row, or use the arrow keys to open and close folders.");
                    var folders = new FolderOutline();
                    var selected = new Signal<int>(-1);
                    SplitView(position: 200, minFirst: 120, minSecond: 140, height: 220, accessibilityLabel: "Sidebar and content",
                        first: () => Box(background: s_pane, content: () =>
                            TreeView(Bind(() => folders.Rows.Value.Count),
                                template: index => Label(() => folders.NameAt(index.Value) ?? ""),
                                level: folders.LevelAt,
                                expanded: folders.ExpandedAt,
                                itemKey: folders.KeyAt,
                                selected: selected,
                                onExpand: folders.Expand,
                                accessibilityLabel: "Folders")),
                        second: () => SplitView(Orientation.Vertical, minFirst: 40, minSecond: 40, accessibilityLabel: "Content and details",
                            first: () => Pane(Bind(() => folders.NameAt(selected.Value) is { } name ? $"Selected: {name}" : "Nothing selected")),
                            second: () => Pane(Bind(() => $"{folders.Rows.Value.Count} items showing"))));
                }));
        });

    private static void Pane(Prop<string> text) =>
        Box(background: s_pane, content: () => Label(text, margin: 10, horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start));

    /// <summary>
    /// Folders as an app keeps them for a tree: the hierarchy, which are open, and the items showing, in order (those at
    /// the top, and those in open folders).
    /// </summary>
    private sealed class FolderOutline
    {
        public sealed record Folder(string Name, params Folder[] Children);

        private static readonly Folder[] s_roots =
        [
            new("src", new Folder("Cis.Core"), new Folder("Cis.UI", new Folder("Controls"), new Folder("Markup")), new Folder("Cis.Text")),
            new("samples", new Folder("Gallery"), new Folder("Todo"), new Folder("Books")),
            new("tests"),
            new("tools", new Folder("Cis.Automate"), new Folder("Cis.DevTools")),
        ];

        private readonly HashSet<Folder> _open = [];

        public FolderOutline() => Rows = new Signal<IReadOnlyList<(Folder Folder, int Level)>>(Flatten());

        public Signal<IReadOnlyList<(Folder Folder, int Level)>> Rows { get; }

        // Each answers for an index past the items too, which a row still showing one of more items than are left asks.
        public string? NameAt(int index) => KeyAt(index)?.Name;

        public Folder? KeyAt(int index) => index >= 0 && index < Rows.Value.Count ? Rows.Value[index].Folder : null;

        public int LevelAt(int index) => index < Rows.Value.Count ? Rows.Value[index].Level : 0;

        public bool? ExpandedAt(int index) =>
            index < Rows.Value.Count && Rows.Value[index].Folder is { Children.Length: > 0 } folder ? _open.Contains(folder) : null;

        public void Expand(int index, bool expand)
        {
            if (KeyAt(index) is not { } folder) return;
            if (expand) _open.Add(folder);
            else _open.Remove(folder);
            Rows.Value = Flatten();
        }

        private List<(Folder, int)> Flatten()
        {
            var rows = new List<(Folder, int)>();
            void Add(Folder folder, int level)
            {
                rows.Add((folder, level));
                if (!_open.Contains(folder)) return;
                foreach (var child in folder.Children) Add(child, level + 1);
            }
            foreach (var root in s_roots) Add(root, 0);
            return rows;
        }
    }
}
