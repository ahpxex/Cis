using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// The item the keys act on in a control that is one stop for Tab and moves among what it holds: assistive technology
/// that follows focus reads it as the one with focus, so each move must be told, and a move only once.
/// </summary>
public class AccessibilityFocusedItemTests
{
    /// <summary>
    /// A window holding what <paramref name="content"/> makes, focused with Tab, and what a screen reader following
    /// focus heard since: after each focus notice, the item's name, or the focused control's when it has none.
    /// </summary>
    private static (UIHarness Ui, List<string?> Heard) Open(Content content)
    {
        var ui = new UIHarness(Window("Items", size: new Size(320, 360), content: () => StackPanel(padding: 10, content: content)),
            new HeadlessOptions { StartTime = new DateTimeOffset(2026, 3, 18, 9, 30, 0, TimeSpan.Zero) });
        ui.Frames();
        var tree = ui.View.Accessibility!;
        var heard = new List<string?>();
        ui.View.AccessibilityChanged += (_, changes) =>
        {
            if ((changes & AccessibilityChanges.Focus) != 0) heard.Add(NameOf(tree.FocusedItem ?? tree.Focused));
        };
        Assert.True(ui.Press(Key.Tab));
        ui.Frames();
        return (ui, heard);
    }

    private static string? NameOf(IAccessibilityNode? node)
    {
        if (node is null) return null;
        if (node.Label is { } label) return label;
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        return string.Join(' ', children.Select(NameOf));
    }

    private static void Press(UIHarness ui, params ReadOnlySpan<Key> keys)
    {
        foreach (var key in keys)
        {
            Assert.True(ui.Press(key));
            // A segmented control's pill slides.
            ui.Settle();
        }
    }

    [Fact]
    public void A_list_tells_each_row_the_keys_go_to_even_one_made_by_the_scroll_to_it()
    {
        var items = new ReactiveList<string>(Enumerable.Range(0, 100).Select(i => $"Item {i}"));
        var (ui, heard) = Open(() => ListBox(items, item => Label(() => item.Value), rowHeight: 28, height: 200, accessibilityLabel: "Items"));
        using var _ = ui;
        // Nothing is current yet: the list itself.
        Assert.Equal(["Items"], heard);
        Press(ui, Key.ArrowDown, Key.ArrowDown, Key.End, Key.ArrowUp, Key.Home);
        Assert.Equal(["Items", "Item 0", "Item 1", "Item 99", "Item 98", "Item 0"], heard);

        // The list keeps the focus; the row is an item of it, selected.
        var tree = ui.View.Accessibility!;
        Assert.Equal("Items", tree.Focused?.Label);
        Assert.Same(tree.Focused, tree.FocusedItem?.Parent);
        Assert.Equal(0, tree.FocusedItem?.ItemIndex);
        Assert.Equal(AccessibilityStates.Selected, tree.FocusedItem?.States);

        // A key that goes nowhere tells nothing.
        heard.Clear();
        Press(ui, Key.ArrowUp);
        Assert.Empty(heard);

        // An item coming before it makes the row another node, which the keys act on now.
        items.Insert(0, "First");
        ui.Frames();
        Assert.Equal(["Item 0"], heard);
        Assert.Equal(1, tree.FocusedItem?.ItemIndex);

        // Gone, and the list is what is left.
        heard.Clear();
        items.RemoveAt(1);
        ui.Frames();
        Assert.Equal(["Items"], heard);
        Assert.Null(tree.FocusedItem);
    }

    [Fact]
    public void A_table_tells_its_rows_and_its_column_headers_take_focus_themselves()
    {
        var files = new ReactiveList<string>(["a.txt", "b.txt", "c.txt"]);
        var (ui, heard) = Open(() => Table(files, [Column<string>("Name", text: f => f, fill: true)], height: 200, accessibilityLabel: "Files"));
        using var _ = ui;
        Press(ui, Key.ArrowDown, Key.ArrowDown, Key.ArrowUp, Key.ArrowUp);
        Assert.Equal(["Files", "a.txt", "b.txt", "a.txt", "Name"], heard);
        Assert.Null(ui.View.Accessibility!.FocusedItem);
    }

    [Fact]
    public void A_tree_tells_the_item_selected()
    {
        var selected = new Signal<int>(1);
        var (ui, heard) = Open(() => TreeView(new Signal<int>(5), index => Label(() => $"Folder {index.Value}"), selected: selected, height: 200, accessibilityLabel: "Folders"));
        using var _ = ui;
        // Focused with one selected: that one, at once.
        Assert.Equal(["Folder 1"], heard);
        Press(ui, Key.ArrowDown, Key.End);
        Assert.Equal(["Folder 1", "Folder 2", "Folder 4"], heard);
        // The app selecting another is told as the user's keys are.
        selected.Value = 0;
        ui.Frames();
        Assert.Equal("Folder 0", heard[^1]);
    }

    [Fact]
    public void A_sidebar_a_tab_bar_a_segmented_control_and_swatches_tell_the_one_chosen()
    {
        var page = new Signal<int>(0);
        var (sidebar, places) = Open(() => NavigationList(accessibilityLabel: "Pages", content: () =>
        {
            NavigationHeader("Places");
            NavigationItem(page, 0, "Home");
            NavigationItem(page, 1, "Search", count: 3);
        }));
        using (sidebar)
        {
            Press(sidebar, Key.ArrowDown, Key.ArrowUp);
            Assert.Equal(["Home", "Search, 3", "Home"], places);
        }

        var tab = new Signal<int>(0);
        var (bar, tabs) = Open(() => TabBar(accessibilityLabel: "Panes", content: () =>
        {
            TabItem(tab, 0, "General");
            TabItem(tab, 1, "Advanced");
        }));
        using (bar)
        {
            Press(bar, Key.ArrowRight, Key.Home);
            Assert.Equal(["General", "Advanced", "General"], tabs);
        }

        var size = new Signal<int>(0);
        var (segments, sizes) = Open(() => SegmentedControl(size, [0, 1, 2], itemText: i => $"Size {i}", accessibilityLabel: "Size"));
        using (segments)
        {
            Press(segments, Key.ArrowRight, Key.End);
            Assert.Equal(["Size 0", "Size 1", "Size 2"], sizes);
        }

        var picker = new SwatchPicker { Colors = [Colors.Red, Colors.Green, Colors.Blue], Names = ["Red", "Green", "Blue"], AccessibilityLabel = "Tag" };
        using var ui = new UIHarness(picker);
        ui.Frames();
        var tree = ui.View.Accessibility!;
        Assert.True(ui.Press(Key.Tab));
        ui.Frames();
        // No color chosen: the picker itself.
        Assert.Null(tree.FocusedItem);
        Press(ui, Key.ArrowRight, Key.ArrowRight);
        Assert.Equal("Green", tree.FocusedItem?.Label);
        Assert.Equal("Tag", tree.Focused?.Label);
    }

    [Fact]
    public void A_calendar_tells_the_day_the_keys_go_to()
    {
        var date = new Signal<DateOnly?>(new DateOnly(2026, 3, 18));
        var (ui, heard) = Open(() => Calendar(date, accessibilityLabel: "Due"));
        using var _ = ui;
        // Past its month's buttons to the days.
        for (var i = 0; i < 4 && ui.Window.FocusedElement is not UI.Calendar; i++) ui.Press(Key.Tab);
        ui.Frames();
        heard.Clear();
        Press(ui, Key.ArrowRight, Key.ArrowDown);
        Assert.Equal(2, heard.Count);
        Assert.Contains("19", heard[0], StringComparison.Ordinal);
        Assert.Contains("26", heard[1], StringComparison.Ordinal);
    }

    /// <summary>The item is told only as a node of what is read: not one hidden, and none while focus is elsewhere.</summary>
    [Fact]
    public void An_item_hidden_or_a_control_without_focus_has_none()
    {
        var page = new Signal<int>(0);
        var shown = new Signal<bool>(true);
        var (ui, heard) = Open(() =>
        {
            NavigationList(accessibilityLabel: "Pages", content: () =>
            {
                NavigationItem(page, 0, "Home", visible: shown);
                NavigationItem(page, 1, "Search");
            });
            Button("After");
        });
        using var _ = ui;
        Assert.Equal(["Home"], heard);
        shown.Value = false;
        ui.Frames();
        Assert.Equal(["Home", "Pages"], heard);
        shown.Value = true;
        ui.Frames();
        Assert.Equal("Home", heard[^1]);
        Press(ui, Key.Tab);
        Assert.Equal("After", heard[^1]);
        heard.Clear();
        page.Value = 1;
        ui.Frames();
        Assert.Empty(heard);
        Assert.Null(ui.View.Accessibility!.FocusedItem);
    }
}
