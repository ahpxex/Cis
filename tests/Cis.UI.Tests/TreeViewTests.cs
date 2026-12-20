using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// How a tree shows the items an app gives it, indented with their triangles; how the pointer and the keys select,
/// expand and collapse them; and how it reads to assistive technology.
/// </summary>
public class TreeViewTests
{
    private sealed record Item(string Name, params Item[] Children);

    /// <summary>An app's hierarchy: which items are expanded, and the items showing, as the tree is given them.</summary>
    private sealed class Outline
    {
        private readonly Item[] _roots;
        private readonly HashSet<Item> _open = new(ReferenceEqualityComparer.Instance);

        public Outline(params Item[] roots)
        {
            _roots = roots;
            Rows = new Signal<IReadOnlyList<(Item Item, int Level)>>(Flatten());
        }

        public Signal<IReadOnlyList<(Item Item, int Level)>> Rows { get; }

        public List<(int Index, bool Expand)> Asked { get; } = [];

        /// <summary>The indices the tree told the pointer moved over, -1 off the rows.</summary>
        public List<int> Hovered { get; } = [];

        public void Expand(int index, bool expand)
        {
            Asked.Add((index, expand));
            var item = Rows.Value[index].Item;
            if (expand) _open.Add(item);
            else _open.Remove(item);
            Rows.Value = Flatten();
        }

        public void Open(string name)
        {
            _open.Add(Rows.Value.First(r => r.Item.Name == name).Item);
            Rows.Value = Flatten();
        }

        // As a row's template does, each answers for an index past the items, which a row still showing one of more
        // items than are left asks while they change.
        public bool? ExpandedAt(int index) =>
            At(index) is not { } item || item.Children.Length == 0 ? null : _open.Contains(item);

        public int LevelAt(int index) => index < Rows.Value.Count ? Rows.Value[index].Level : 0;

        public Item? At(int index) => index < Rows.Value.Count ? Rows.Value[index].Item : null;

        private List<(Item, int)> Flatten()
        {
            var rows = new List<(Item, int)>();
            void Add(Item item, int level)
            {
                rows.Add((item, level));
                if (!_open.Contains(item)) return;
                foreach (var child in item.Children) Add(child, level + 1);
            }
            foreach (var root in _roots) Add(root, 0);
            return rows;
        }
    }

    private static Outline Sample() => new(
        new Item("Window", new Item("Sidebar", new Item("Search"), new Item("Lists")), new Item("Content")),
        new Item("Toolbar"),
        new Item("Menu", new Item("File")));

    private static (UIHarness Ui, TreeView Tree, Outline Outline, Signal<int> Selected) Open(Outline? outline = null, Size? size = null, bool checkFrames = true,
        bool? auditLayout = null)
    {
        outline ??= Sample();
        var selected = new Signal<int>(-1);
        TreeView? tree = null;
        var model = outline;
        var ui = new UIHarness(Window("Test", size: size ?? new Size(240, 200), content: () =>
            tree = TreeView(Bind(() => model.Rows.Value.Count),
                template: index => Label(() => model.At(index.Value)?.Name ?? "", maxLines: 1),
                level: model.LevelAt,
                expanded: model.ExpandedAt,
                itemKey: model.At,
                selected: selected,
                onExpand: model.Expand,
                onHover: model.Hovered.Add,
                accessibilityLabel: "Elements")), checkFrames: checkFrames, auditLayout: auditLayout);
        ui.Frames();
        return (ui, tree!, outline, selected);
    }

    private static List<TreeViewRow> Shown(TreeView tree)
    {
        var rows = new List<TreeViewRow>();
        Collect(tree, rows);
        rows.Sort((a, b) => a.Bounds.Y.CompareTo(b.Bounds.Y));
        return rows;

        static void Collect(Element element, List<TreeViewRow> rows)
        {
            for (var i = 0; i < element.ChildCount; i++)
            {
                var child = element.GetChild(i);
                if (child is TreeViewRow row)
                {
                    if (row.IsVisible) rows.Add(row);
                }
                else
                {
                    Collect(child, rows);
                }
            }
        }
    }

    private static string Text(TreeViewRow row) => ((Label)row.Content).Text;

    private static Point Middle(TreeViewRow row) => row.BoundsInWindow.Center;

    /// <summary>The middle of a row's triangle.</summary>
    private static Point Triangle(TreeViewRow row)
    {
        var bounds = row.BoundsInWindow;
        return new Point(bounds.X + (row.ItemLevel * TreeView.Indent) + (TreeView.DisclosureWidth / 2), bounds.Center.Y);
    }

    [Fact]
    public void Rows_show_the_items_indented_by_level_and_follow_the_app_expanding_them()
    {
        var (ui, tree, outline, _) = Open();
        using var _ = ui;
        Assert.Equal(["Window", "Toolbar", "Menu"], Shown(tree).Select(Text));
        var rows = Shown(tree);
        Assert.Equal(TreeView.DisclosureWidth, rows[0].Content.Bounds.X);
        Assert.Equal([false, null, false], rows.Select(r => r.IsExpanded));

        // A press on the triangle asks the app, and the rows follow what it shows.
        ui.Click(Triangle(rows[0]).X, Triangle(rows[0]).Y);
        Assert.Equal([(0, true)], outline.Asked);
        ui.Frames();
        rows = Shown(tree);
        Assert.Equal(["Window", "Sidebar", "Content", "Toolbar", "Menu"], rows.Select(Text));
        Assert.Equal([0, 1, 1, 0, 0], rows.Select(r => r.ItemLevel));
        Assert.Equal(TreeView.Indent + TreeView.DisclosureWidth, rows[1].Content.Bounds.X);
        Assert.Equal([true, false, null, null, false], rows.Select(r => r.IsExpanded));
        // The triangle press didn't select.
        Assert.Equal(-1, tree.SelectedIndex);

        // A double click on a row expands it too, and selects it.
        ui.Click(Middle(rows[1]).X, Middle(rows[1]).Y);
        ui.Click(Middle(rows[1]).X, Middle(rows[1]).Y, clicks: 2);
        ui.Frames();
        Assert.Equal(["Window", "Sidebar", "Search", "Lists", "Content", "Toolbar", "Menu"], Shown(tree).Select(Text));
        Assert.Equal(1, tree.SelectedIndex);
        Assert.Equal(2, Shown(tree)[2].ItemLevel);

        // Collapsing hides them again.
        ui.Click(Triangle(rows[0]).X, Triangle(rows[0]).Y);
        ui.Frames();
        Assert.Equal(["Window", "Toolbar", "Menu"], Shown(tree).Select(Text));

        // Shown again by the app, the rows kept aside for the items past the three show them at their levels, though
        // their indices are those they had (so only the items changing, and how many there are, tells them).
        outline.Open("Window");
        ui.Frames();
        rows = Shown(tree);
        Assert.Equal(["Window", "Sidebar", "Search", "Lists", "Content", "Toolbar", "Menu"], rows.Select(Text));
        Assert.Equal([0, 1, 2, 2, 1, 0, 0], rows.Select(r => r.ItemLevel));
        Assert.Equal([true, true, null, null, null, null, false], rows.Select(r => r.IsExpanded));
    }

    [Fact]
    public void A_row_deeper_than_the_tree_is_wide_keeps_its_content_within_itself_and_clips_it()
    {
        // Twenty levels in a tree 240 wide: past the thirteenth, the indent alone is about as wide as the row. The
        // layout isn't audited frame by frame, as the words of the deepest rows have no room even for an ellipsis and
        // say so (their label's text runs past it), cut by the row's clip; what is checked is the rows themselves.
        var deepest = new Item("Bottom");
        for (var level = 19; level >= 0; level--) deepest = new Item($"Level {level}", deepest);
        var outline = new Outline(deepest);
        var (ui, tree, _, _) = Open(outline, size: new Size(240, 600), auditLayout: false);
        using var _ = ui;
        for (var level = 0; level < 20; level++)
        {
            outline.Open($"Level {level}");
            ui.Frames();
        }
        var rows = Shown(tree);
        Assert.Equal(21, rows.Count);
        foreach (var row in rows)
        {
            var bounds = row.Bounds;
            var content = row.Content.Bounds;
            Assert.True(content.X >= 0 && content.Right <= bounds.Width, $"{Text(row)}: its content at {content} in a row of {bounds.Width}");
        }
        // Where the row has room, its content still starts past its level's indent and the triangle.
        Assert.Equal((5 * TreeView.Indent) + TreeView.DisclosureWidth, rows[5].Content.Bounds.X);
        // A row whose indent leaves no room shows its content as nothing at its end, rather than past it, and every row
        // clips what it draws (its triangle and the content's words), so none spills over the tree's edge.
        Assert.Equal(0, rows[^1].Content.Bounds.Width);
        Assert.All(rows, row => Assert.True(row.ClipToBounds));
        Assert.DoesNotContain(ui.Window.AuditLayout(), problem => problem.Kind is LayoutProblemKind.ChildrenOutside or LayoutProblemKind.LargerThanSlot);
    }

    [Fact]
    public void The_keys_move_the_selection_expand_collapse_and_go_in_and_out()
    {
        var (ui, tree, outline, selected) = Open();
        using var _ = ui;
        ui.Press(Key.Tab);
        Assert.True(tree.IsFocused);
        ui.Press(Key.ArrowDown);
        Assert.Equal(0, selected.Value);
        // Right expands, then goes into the first child.
        ui.Press(Key.ArrowRight);
        Assert.Equal([(0, true)], outline.Asked);
        Assert.Equal(0, selected.Value);
        ui.Press(Key.ArrowRight);
        Assert.Equal(1, selected.Value);
        // Left on an item without children shown goes to the one it is under; on an expanded one, collapses it.
        ui.Press(Key.ArrowLeft);
        Assert.Equal(0, selected.Value);
        ui.Press(Key.ArrowLeft);
        Assert.Equal([(0, true), (0, false)], outline.Asked);
        // On an item with no children, Right does nothing more.
        ui.Press(Key.ArrowDown);
        Assert.Equal(1, selected.Value);
        Assert.True(ui.Press(Key.ArrowRight));
        Assert.Equal(2, outline.Asked.Count);
        ui.Press(Key.End);
        Assert.Equal(2, selected.Value);
        ui.Press(Key.ArrowDown);
        Assert.Equal(2, selected.Value);
        ui.Press(Key.Home);
        Assert.Equal(0, selected.Value);
        // With a modifier the keys aren't the tree's.
        Assert.False(ui.Press(Key.ArrowDown, KeyModifiers.Shift));
        // One stop for Tab: on past the tree.
        ui.Press(Key.Tab);
        Assert.True(tree.IsFocused);
        ui.Frames();
    }

    [Fact]
    public void A_press_selects_the_row_and_focuses_the_tree_and_the_app_moves_the_selection()
    {
        var (ui, tree, _, selected) = Open();
        using var _ = ui;
        var rows = Shown(tree);
        ui.Click(Middle(rows[2]).X, Middle(rows[2]).Y);
        Assert.Equal(2, selected.Value);
        Assert.True(tree.IsFocused);
        Assert.True(rows[2].IsAccessibilitySelected);
        selected.Value = 1;
        Assert.Equal(1, tree.SelectedIndex);
        Assert.False(rows[2].IsAccessibilitySelected);
        Assert.True(rows[1].IsAccessibilitySelected);
        ui.Frames();
    }

    [Fact]
    public void Selecting_by_key_scrolls_the_item_into_view()
    {
        var items = Enumerable.Range(0, 100).Select(i => new Item($"Item {i}")).ToArray();
        var (ui, tree, _, selected) = Open(new Outline(items), size: new Size(240, 120));
        using var _ = ui;
        ui.Press(Key.Tab);
        ui.Press(Key.End);
        ui.Frames();
        Assert.Equal(99, selected.Value);
        Assert.Contains("Item 99", Shown(tree).Where(r => tree.BoundsInWindow.Contains(r.BoundsInWindow.Center)).Select(Text));
        ui.Press(Key.Home);
        ui.Frames();
        Assert.Equal(0, tree.Offset.Y);
    }

    /// <summary>
    /// The app moving the selection to another item (one found elsewhere) shows it, once the rows are laid out with the
    /// items that hold it; the same item at another index, as items expanded above it, leaves the scroll as it is.
    /// </summary>
    [Fact]
    public void The_app_selecting_another_item_scrolls_to_it_but_the_same_item_moving_down_doesnt()
    {
        var group = new Item("Group", Enumerable.Range(0, 50).Select(i => new Item($"Child {i}")).ToArray());
        var items = Enumerable.Range(0, 100).Select(i => new Item($"Item {i}")).Prepend(group).ToArray();
        var outline = new Outline(items);
        var (ui, tree, _, selected) = Open(outline, size: new Size(240, 120));
        using var _ = ui;
        bool InView(string name) => Shown(tree).Any(r => Text(r) == name && tree.BoundsInWindow.Contains(r.BoundsInWindow.Center));

        selected.Value = 81;
        ui.Frames();
        Assert.True(InView("Item 80"));

        tree.Offset = Point.Zero;
        ui.Frames();
        Assert.False(InView("Item 80"));
        // Expanded above it, the item selected moves 50 rows down, and the app moves the selection with it.
        outline.Open("Group");
        selected.Value = 131;
        ui.Frames();
        Assert.Equal(0, tree.Offset.Y);
        Assert.True(InView("Group"));

        // Another item, with the items that hold it given at once: shown.
        outline.Expand(0, false);
        selected.Value = 61;
        ui.Frames();
        Assert.True(InView("Item 60"));
    }

    [Fact]
    public void The_tree_tells_which_items_row_the_pointer_is_over_as_it_moves_and_as_the_rows_scroll()
    {
        var (ui, tree, outline, _) = Open();
        using (ui)
        {
            var rows = Shown(tree);
            ui.Move(Middle(rows[0]).X, Middle(rows[0]).Y);
            ui.Move(Middle(rows[2]).X, Middle(rows[2]).Y);
            ui.Frames();
            Assert.Equal(2, tree.HoveredIndex);
            // Below the rows, in the tree: over none.
            ui.Move(100, 190);
            ui.Frames();
            Assert.Equal(-1, tree.HoveredIndex);
            Assert.Equal([0, 2], outline.Hovered.Where(h => h >= 0));
            Assert.Equal(-1, outline.Hovered[^1]);
        }

        var items = Enumerable.Range(0, 100).Select(i => new Item($"Item {i}")).ToArray();
        (ui, tree, outline, _) = Open(new Outline(items), size: new Size(240, 120));
        using (ui)
        {
            var row = Shown(tree)[3];
            ui.Move(Middle(row).X, Middle(row).Y);
            ui.Frames();
            Assert.Equal(3, tree.HoveredIndex);
            // The pointer stays where it is while the rows under it show other items.
            tree.ScrollBy(0, 10 * tree.RowHeight);
            ui.Frames();
            Assert.Equal(13, tree.HoveredIndex);
            Assert.Equal(13, outline.Hovered[^1]);
        }
    }

    /// <summary>
    /// The tree is a tree of items to assistive technology, each with its level and whether it is expanded, which it
    /// expands and collapses as the app does. A row that keeps its index but shows another item (one expanded above it)
    /// is a new node, with the new item's label, level and states (the harness checks every change was told).
    /// </summary>
    [Fact]
    public void Assistive_technology_reads_a_tree_of_items_with_their_levels_and_expands_them()
    {
        var (ui, _, outline, _) = Open();
        using var _ = ui;
        var top = new List<IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(top);
        var tree = Assert.Single(top);
        Assert.Equal(AccessibilityRole.Tree, tree.Role);
        Assert.Equal("Elements", tree.Label);
        Assert.Equal(3, tree.ItemCount);
        var items = new List<IAccessibilityNode>();
        tree.GetChildren(items);
        Assert.All(items, item => Assert.Equal(AccessibilityRole.TreeItem, item.Role));
        Assert.Equal([0, 1, 2], items.Select(i => i.ItemIndex));
        Assert.Equal([0, 0, 0], items.Select(i => i.Level));
        Assert.Equal(AccessibilityStates.Expandable, items[0].States & (AccessibilityStates.Expandable | AccessibilityStates.Expanded));
        Assert.Equal(AccessibilityStates.None, items[1].States & AccessibilityStates.Expandable);
        Assert.Equal(AccessibilityActions.Expand, items[0].Actions & (AccessibilityActions.Expand | AccessibilityActions.Collapse));
        Assert.Equal(AccessibilityActions.None, items[1].Actions & (AccessibilityActions.Expand | AccessibilityActions.Collapse));
        var toolbar = items[1];

        Assert.True(items[0].Perform(AccessibilityActions.Expand));
        Assert.Equal([(0, true)], outline.Asked);
        ui.Frames();
        Assert.Equal(AccessibilityStates.Expandable | AccessibilityStates.Expanded, items[0].States & (AccessibilityStates.Expandable | AccessibilityStates.Expanded));
        Assert.Equal(AccessibilityActions.Collapse, items[0].Actions & (AccessibilityActions.Expand | AccessibilityActions.Collapse));
        Assert.Equal(5, tree.ItemCount);
        // The row at index 1 shows Sidebar now: the node that was Toolbar's ended.
        Assert.False(toolbar.IsAlive);
        items.Clear();
        tree.GetChildren(items);
        // An item reads as what its row shows.
        Assert.Equal(["Window", "Sidebar", "Content", "Toolbar", "Menu"], items.Select(LabelOf));
        Assert.Equal([0, 1, 1, 0, 0], items.Select(i => i.Level));
        Assert.False(items[1].Perform(AccessibilityActions.Collapse));
        Assert.True(items[0].Perform(AccessibilityActions.Collapse));
        ui.Frames();
        Assert.Equal(3, tree.ItemCount);
    }

    private static string? LabelOf(IAccessibilityNode item)
    {
        var children = new List<IAccessibilityNode>();
        item.GetChildren(children);
        return Assert.Single(children).Label;
    }

    /// <summary>Without keys, a row keeps its node while it shows another item: its level and states are told as they change.</summary>
    [Fact]
    public void Without_keys_a_row_tells_the_level_and_states_of_the_item_it_shows_now()
    {
        var outline = Sample();
        TreeView? tree = null;
        using var ui = new UIHarness(Window("Test", size: new Size(240, 200), content: () =>
            tree = TreeView(Bind(() => outline.Rows.Value.Count),
                template: index => Label(() => outline.At(index.Value)?.Name ?? ""),
                level: outline.LevelAt,
                expanded: outline.ExpandedAt,
                onExpand: outline.Expand,
                accessibilityLabel: "Elements")));
        ui.Frames();
        var top = new List<IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(top);
        var items = new List<IAccessibilityNode>();
        top[0].GetChildren(items);
        var second = items[1];
        outline.Open("Window");
        ui.Frames();
        Assert.True(second.IsAlive);
        Assert.Equal(1, second.Level);
        Assert.Equal("Sidebar", LabelOf(second));
    }

    [Fact]
    public void A_disabled_tree_ignores_the_user()
    {
        var (ui, tree, outline, selected) = Open();
        using var _ = ui;
        tree.IsEnabled = false;
        var rows = Shown(tree);
        ui.Click(Middle(rows[1]).X, Middle(rows[1]).Y);
        ui.Click(Triangle(rows[0]).X, Triangle(rows[0]).Y);
        ui.Press(Key.Tab);
        ui.Press(Key.ArrowDown);
        Assert.Equal(-1, selected.Value);
        Assert.Empty(outline.Asked);
        ui.Frames();
    }

    [Fact]
    public void Trees_show_levels_triangles_and_the_selection_with_and_without_focus_in_both_themes()
    {
        static Outline Opened()
        {
            var outline = Sample();
            outline.Open("Window");
            outline.Open("Sidebar");
            return outline;
        }
        var light = Opened();
        var dark = Opened();
        var (ui, tree, _, selected) = Open(light, size: new Size(200, 180));
        using var _ = ui;
        selected.Value = 2;
        ui.Press(Key.Tab);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "tree-focused");
        Assert.True(tree.IsFocused);

        var (darkUi, darkTree, _, darkSelected) = Open(dark, size: new Size(200, 180));
        using var __ = darkUi;
        darkUi.Window.Theme = Theme.Dark;
        darkUi.Window.Content!.Background = Theme.Dark.Background;
        darkSelected.Value = 1;
        darkUi.Frames();
        Assert.False(darkTree.IsFocused);
        Snapshot.Match(darkUi.View.Pixels, darkUi.View.PixelWidth, darkUi.View.PixelHeight, "tree-dark-unfocused");
    }

    [Fact]
    public void Scrolling_a_tree_allocates_nothing()
    {
        var items = Enumerable.Range(0, 2000).Select(i => new Item($"Item {i}", i % 3 == 0 ? [new Item("Child")] : [])).ToArray();
        var (ui, tree, _, _) = Open(new Outline(items), checkFrames: false);
        using var _ = ui;
        void Scroll()
        {
            for (var i = 0; i < 30; i++)
            {
                tree.ScrollBy(0, i % 2 == 0 ? 47 : -13);
                ui.Platform.RenderFrames();
            }
        }
        Scroll();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Scroll));
    }
}
