using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>List boxes: virtual lists whose items are selected one or many, kept by item as the items change.</summary>
public class ListBoxTests
{
    private sealed record Fruit(int Id, string Name);

    private static ReactiveList<string> Names(int count) => new(Enumerable.Range(0, count).Select(i => $"Item {i}"));

    private static ListBox<string>? s_built;

    private static ListBox<string> Build(ReactiveList<string> items, Signal<string>? selected = null, ReactiveList<string>? selection = null,
        bool multiple = false, Action<string>? onActivate = null, float height = 200) =>
        s_built = ListBox(items, item => Label(() => item.Value), selected: selected, selection: selection, multiple: multiple, onActivate: onActivate,
            rowHeight: 28, height: height, accessibilityLabel: "Items");

    /// <summary>The row showing <paramref name="text"/>: the list item its text is in.</summary>
    private static IAccessibilityNode Row(UIHarness ui, string text)
    {
        var row = ui.Driver.Find(text, AccessibilityRole.Text).Parent;
        Assert.Equal(AccessibilityRole.ListItem, row?.Role);
        return row!;
    }

    private static Point RowPoint(UIHarness ui, string text) => ui.Driver.PointOn(Row(ui, text));

    /// <summary>A list focused from the keyboard with one row selected, and one many-selected without focus: in both themes at 2×.</summary>
    [Fact]
    public void List_boxes_draw_their_selection_in_both_themes()
    {
        var fruits = new ReactiveList<string>(["Apple", "Banana", "Cherry", "Damson", "Elderberry"]);
        void Sheet(Theme theme) => StackPanel(orientation: Orientation.Horizontal, spacing: 12, padding: 12, background: theme.Background, theme: theme, content: () =>
        {
            Card(padding: 4, width: 160, content: () =>
                ListBox(fruits, item => Label(() => item.Value), selected: new Signal<string>("Banana"), rowHeight: 28, height: 150, accessibilityLabel: "Focused"));
            Card(padding: 4, width: 160, content: () =>
                ListBox(fruits, item => Label(() => item.Value), selection: new ReactiveList<string>(["Apple", "Cherry", "Damson"]), multiple: true, rowHeight: 28,
                    height: 150, accessibilityLabel: "Unfocused"));
        });
        using var ui = new UIHarness(Window("Lists", size: new Size(372, 372), content: () => StackPanel(content: () =>
        {
            Sheet(Theme.Light);
            Sheet(Theme.Dark);
        })), TestSystemFonts.With(new HeadlessOptions { Scale = 2 }, TestSystemFonts.SansWeights));
        ui.Frames();
        Assert.True(ui.Press(Key.Tab));
        ui.Frames();
        Assert.IsType<ListBox<string>>(ui.Window.FocusedElement);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "list-boxes");
    }

    [Fact]
    public void The_keys_move_and_select_one_item_and_scroll_to_it_and_Enter_activates_it()
    {
        var items = Names(100);
        var selected = new Signal<string>("");
        var activated = new List<string>();
        ListBox<string>? list = null;
        using var ui = new UIHarness(Window("List", size: new Size(300, 260), content: () => StackPanel(padding: 10, spacing: 10, content: () =>
        {
            Button("Before");
            list = Build(items, selected, onActivate: activated.Add);
        })));
        ui.Frames();
        Assert.True(ui.Press(Key.Tab));
        Assert.True(ui.Press(Key.Tab));
        Assert.Same(list, ui.Window.FocusedElement);

        ui.Press(Key.ArrowDown);
        Assert.Equal("Item 0", selected.Value);
        ui.Press(Key.ArrowDown);
        ui.Press(Key.ArrowDown);
        Assert.Equal("Item 2", selected.Value);
        ui.Press(Key.ArrowUp);
        Assert.Equal("Item 1", selected.Value);
        ui.Press(Key.End);
        ui.Frames();
        Assert.Equal("Item 99", selected.Value);
        Assert.Equal(["Item 99"], list!.SelectedItems);
        // Scrolled to show it.
        Assert.True(ui.Driver.Has("Item 99", AccessibilityRole.Text));
        ui.Press(Key.PageUp);
        Assert.Equal("Item 93", selected.Value);
        ui.Press(Key.Home);
        Assert.Equal("Item 0", selected.Value);
        ui.Press(Key.Enter);
        Assert.Equal(["Item 0"], activated);

        // The app's choice shows, selected alone.
        selected.Value = "Item 5";
        ui.Frames();
        Assert.Equal(["Item 5"], list.SelectedItems);
        Assert.True(list.IsSelected("Item 5"));
        // Shift and the shortcut modifier do nothing more when one is selected at a time.
        ui.Press(Key.ArrowDown, KeyModifiers.Shift);
        Assert.Equal(["Item 5"], list.SelectedItems);
    }

    [Fact]
    public void Selecting_many_takes_runs_with_Shift_toggles_with_the_shortcut_and_selects_all()
    {
        var items = Names(20);
        var selection = new ReactiveList<string>();
        var selected = new Signal<string>("");
        ListBox<string>? list = null;
        using var ui = new UIHarness(Window("List", size: new Size(300, 300), content: () => StackPanel(padding: 10, content: () =>
            list = Build(items, selected, selection, multiple: true, height: 280))));
        ui.Frames();
        var shortcut = ui.Window.KeyBindings.ShortcutModifier();

        ui.Click(RowPoint(ui, "Item 2").X, RowPoint(ui, "Item 2").Y);
        Assert.Equal(["Item 2"], selection);
        ui.Press(Key.ArrowDown, KeyModifiers.Shift);
        ui.Press(Key.ArrowDown, KeyModifiers.Shift);
        Assert.Equal(["Item 2", "Item 3", "Item 4"], selection);
        Assert.Equal("Item 4", selected.Value);
        // Back past the anchor: the run turns round it.
        ui.Press(Key.ArrowUp, KeyModifiers.Shift);
        ui.Press(Key.ArrowUp, KeyModifiers.Shift);
        ui.Press(Key.ArrowUp, KeyModifiers.Shift);
        Assert.Equal(["Item 2", "Item 1"], selection);

        var six = RowPoint(ui, "Item 6");
        ui.Click(six.X, six.Y, shortcut);
        Assert.Equal(["Item 2", "Item 1", "Item 6"], selection);
        ui.Click(six.X, six.Y, shortcut);
        Assert.Equal(["Item 2", "Item 1"], selection);
        ui.Click(six.X, six.Y, shortcut);
        var eight = RowPoint(ui, "Item 8");
        ui.Click(eight.X, eight.Y, KeyModifiers.Shift);
        Assert.Equal(["Item 6", "Item 7", "Item 8"], selection);

        Assert.True(ui.Driver.PressShortcut(Key.A));
        Assert.Equal(20, selection.Count);
        // The app's selection shows.
        selection.Reset(["Item 3", "Item 9"]);
        ui.Frames();
        Assert.Equal(["Item 3", "Item 9"], list!.SelectedItems);
        Assert.Equal("Item 9", selected.Value);
        // A plain click selects one alone again.
        ui.Click(RowPoint(ui, "Item 1").X, RowPoint(ui, "Item 1").Y);
        Assert.Equal(["Item 1"], selection);
    }

    [Fact]
    public void The_selection_is_kept_by_item_as_items_come_and_go_and_leaves_with_its_items()
    {
        var items = new ReactiveList<Fruit>([new(1, "Apple"), new(2, "Banana"), new(3, "Cherry")]);
        var changes = 0;
        ListBox<Fruit>? list = null;
        using var ui = new UIHarness(Window("List", size: new Size(300, 300), content: () => StackPanel(padding: 10, content: () =>
            list = ListBox(items, item => Label(() => item.Value.Name), multiple: true, itemKey: f => f.Id, rowHeight: 28, height: 200))));
        ui.Frames();
        list!.SetSelection([items[1], items[2]]);
        list.SelectionChanged += () => changes++;

        items.Insert(0, new Fruit(0, "Apricot"));
        items.Move(3, 1);
        ui.Frames();
        Assert.Equal([2, 3], list.SelectedItems.Select(f => f.Id));
        Assert.Equal(0, changes);
        Assert.True(Row(ui, "Banana").States.HasFlag(AccessibilityStates.Selected));
        Assert.True(Row(ui, "Cherry").States.HasFlag(AccessibilityStates.Selected));
        Assert.False(Row(ui, "Apricot").States.HasFlag(AccessibilityStates.Selected));

        // Replaced by one with the same key, it stays selected.
        items[items.IndexOf(items.Peek().First(f => f.Id == 2))] = new Fruit(2, "Blueberry");
        ui.Frames();
        Assert.True(Row(ui, "Blueberry").States.HasFlag(AccessibilityStates.Selected));
        Assert.Equal(0, changes);

        // Removed, it leaves.
        items.RemoveAll(f => f.Id == 3);
        ui.Frames();
        Assert.Equal([2], list.SelectedItems.Select(f => f.Id));
        Assert.Equal(1, changes);
        items.Clear();
        ui.Frames();
        Assert.Empty(list.SelectedItems);
        Assert.False(list.HasCurrentItem);
    }

    [Fact]
    public void Told_of_items_going_from_the_selection_after_they_went_a_handler_may_change_the_items_or_remove_the_list()
    {
        var items = Names(5);
        var shown = new Signal<bool>(true);
        var told = new List<int>();
        ListBox<string>? list = null;
        using var ui = new UIHarness(Window("List", size: new Size(300, 300), content: () => StackPanel(padding: 10, content: () =>
            Show(() => shown.Value, () => list = Build(items)))));
        ui.Frames();
        list!.Select("Item 2");
        list.SelectionChanged += () =>
        {
            var count = items.Peek().Count;
            told.Add(count);
            // As an app might: put back an item where the one selected was; with none left, close the list.
            if (count == 4) items.Insert(2, "Item 2b");
            else if (count == 0) shown.Value = false;
        };

        items.RemoveAt(2);
        ui.Frames();
        Assert.Equal([4], told);
        Assert.Empty(list.SelectedItems);
        Assert.Equal(5, items.Peek().Count);

        list.Select("Item 2b");
        items.Clear();
        ui.Frames();
        // Told of the selection, then of its going with the items, which closed the list: it leaves the window.
        Assert.Equal([4, 5, 0], told);
        Assert.True(list.IsDisposed);
    }

    [Fact]
    public void It_reads_as_a_list_whose_items_assistive_technology_can_select()
    {
        var items = Names(5);
        var selected = new Signal<string>("Item 1");
        using var ui = new UIHarness(Window("List", size: new Size(300, 260), content: () => StackPanel(padding: 10, content: () => Build(items, selected))));
        ui.Frames();
        var list = ui.Driver.Find("Items", AccessibilityRole.List);
        Assert.Equal(5, list.ItemCount);
        Assert.True(Row(ui, "Item 1").States.HasFlag(AccessibilityStates.Selected));
        Assert.True(Row(ui, "Item 3").Perform(AccessibilityActions.Press));
        ui.Frames();
        Assert.Equal("Item 3", selected.Value);
        Assert.False(Row(ui, "Item 1").States.HasFlag(AccessibilityStates.Selected));
        Assert.True(Row(ui, "Item 3").States.HasFlag(AccessibilityStates.Selected));
    }

    [Fact]
    public void A_double_click_activates_the_item_and_selects_it()
    {
        var items = Names(5);
        var activated = new List<string>();
        using var ui = new UIHarness(Window("List", size: new Size(300, 260), content: () => StackPanel(padding: 10, content: () => Build(items, onActivate: activated.Add))));
        ui.Frames();
        ui.Driver.DoubleClick(Row(ui, "Item 2"));
        Assert.Equal(["Item 2"], activated);
        Assert.Equal(["Item 2"], s_built!.SelectedItems);
    }

    /// <summary>
    /// Scrolling a list with items selected, which gives rows new items and selection states, allocates nothing. (The
    /// rows show no text: a label taking text it hasn't shown before is measured apart, in the label's tests.)
    /// </summary>
    [Fact]
    public void Scrolling_with_a_selection_allocates_nothing()
    {
        var items = Names(10_000);
        ListBox<string>? list = null;
        using var ui = new UIHarness(Window("List", size: new Size(300, 300), content: () => StackPanel(padding: 10, content: () =>
            list = ListBox(items, item => Box(width: 20, height: 20), multiple: true, rowHeight: 28, height: 280))), checkFrames: false);
        ui.Frames();
        list!.SetSelection(Enumerable.Range(0, 10_000).Where(i => i % 3 == 0).Select(i => items[i]));
        ui.Frames();
        // Long enough that the recycled drawings the rows switch between (a selection's fill, or nothing) are all
        // made before measuring.
        void Scroll()
        {
            for (var i = 0; i < 120; i++)
            {
                list.ScrollBy(0, i % 2 == 0 ? 47 : -13);
                ui.Platform.RenderFrames();
            }
        }
        Scroll();
        Assert.Equal(0, Allocations.Measure(Scroll));
    }
}

