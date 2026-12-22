using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Tree views: folders opened and closed, one chosen, with the row under the pointer told to the app.</summary>
public static class TreeViewPage
{
    public static void Build() =>
        Page(GalleryPage.TreeView, () =>
        {
            Example("Folders", () =>
            {
                var folders = new FolderOutline();
                var selected = new Signal<int>(-1);
                var hovered = new Signal<int>(-1);
                StackPanel(spacing: 10, content: () =>
                {
                    Card(padding: 4, height: 240, maxWidth: 320, horizontalAlignment: Alignment.Start, content: () =>
                        TreeView(Bind(() => folders.Rows.Value.Count),
                            template: index => Flex(spacing: 6, alignItems: Alignment.Center, content: () =>
                            {
                                Icon(Icons.Folder, size: 15);
                                Label(() => folders.NameAt(index.Value) ?? "");
                            }),
                            level: folders.LevelAt,
                            expanded: folders.ExpandedAt,
                            itemKey: folders.KeyAt,
                            selected: selected,
                            onExpand: folders.Expand,
                            onHover: index => hovered.Value = index,
                            accessibilityLabel: "Folders"));
                    Label(() => folders.NameAt(selected.Value) is { } name ? $"Selected: {name}" : "Nothing selected");
                    Note(() => $"{folders.Rows.Value.Count} items showing" +
                        (folders.NameAt(hovered.Value) is { } over ? $"; the pointer is over {over}." : "."));
                });
            });
            Keyboard(
                ("Up, Down, Home, End", "Choose another row."),
                ("Right", "Opens a closed folder; in an open one, goes to its first item."),
                ("Left", "Closes an open folder; in a closed one or an item, goes to the folder holding it."),
                ("A double-click, or the triangle", "Opens or closes a folder."));
            ScreenReader("A tree view reads as an outline of its name; each row reads as an outline row with its level, and " +
                "whether it is open, which VoiceOver can open and close. The app gives the rows showing, and only those in view are made.",
                windows: "A tree view reads as a tree of its name; each row reads as a tree item with its level, " +
                    "expanded or collapsed, which Narrator can expand and collapse. The app gives the rows " +
                    "showing, and only those in view are made.",
                linux: "A tree view reads as a tree of its name; each row reads as a tree item with its level, expanded or " +
                    "collapsed, which its expand and collapse actions open and close. The app gives the rows showing, and " +
                    "only those in view are made.");
        });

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
