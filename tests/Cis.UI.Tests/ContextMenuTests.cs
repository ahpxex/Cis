using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Context menus: the commands for an element, shown by a secondary press, the keyboard or assistive technology.</summary>
public class ContextMenuTests
{
    /// <summary>
    /// A window with a chapter row (a card with a context menu) holding a label and an Open button, a Bookmark button
    /// with a menu of its own, and a Done button with none; what the menus do goes into <paramref name="log"/>.
    /// </summary>
    private static UIHarness Chapters(List<string> log, KeyBindingStyle keys = KeyBindingStyle.Pc, Action<PointerEventArgs>? onRowPointerDown = null,
        Action<PointerEventArgs>? onRowPointerUp = null)
    {
        var ui = new UIHarness(Window("Chapters", size: new Size(400, 300), content: () => StackPanel(padding: 20, spacing: 10, content: () =>
        {
            Card(accessibilityRole: AccessibilityRole.Group, accessibilityLabel: "Chapter 1", onPointerDown: onRowPointerDown, onPointerUp: onRowPointerUp, contextMenu: () =>
            {
                log.Add("row menu built");
                OnCleanup(() => log.Add("row menu cleaned up"));
                MenuItem("Rename", onClick: () => log.Add("rename"));
                MenuItem("Delete", onClick: () => log.Add("delete"));
            }, content: () => StackPanel(orientation: Orientation.Horizontal, spacing: 8, content: () =>
            {
                Label("Chapter 1");
                Button("Open", onClick: () => log.Add("open"));
                Button("Bookmark", onClick: () => log.Add("bookmark"), contextMenu: () => MenuItem("Remove Bookmark", onClick: () => log.Add("remove")));
            }));
            Button("Done", onClick: () => log.Add("done"));
        })), new HeadlessOptions { KeyBindings = keys });
        ui.Frames();
        return ui;
    }

    private static Menu OpenMenu(UIHarness ui) => Assert.IsType<Menu>(Assert.Single(ui.Window.Popups).Content);

    private static List<string> Items(Menu menu) => [.. menu.Entries.Children.ToArray().OfType<MenuItem>().Select(item => item.Text)];

    private static Point Center(UIHarness ui, string label, AccessibilityRole role = AccessibilityRole.Button) =>
        ui.Driver.PointOn(ui.Driver.Find(label, role));

    [Fact]
    public void A_secondary_press_shows_the_menu_where_it_pressed_and_Escape_gives_focus_back()
    {
        var log = new List<string>();
        using var ui = Chapters(log);
        var done = ui.Driver.Find("Done", AccessibilityRole.Button);
        ui.Driver.Click(done);
        ui.Frames();
        Assert.Equal(["done"], log);
        log.Clear();

        var label = ui.Driver.Find("Chapter 1", AccessibilityRole.Text);
        var at = ui.Driver.PointOn(label);
        ui.Driver.Click(at, button: PointerButtons.Secondary);
        ui.Frames();
        var menu = OpenMenu(ui);
        Assert.Equal(["Rename", "Delete"], Items(menu));
        // Its corner where the pointer pressed; nothing highlighted, focus in it.
        Assert.Equal(at.X, menu.BoundsInWindow.X, 0.5f);
        Assert.Equal(at.Y, menu.BoundsInWindow.Y, 0.5f);
        Assert.Null(menu.Highlighted);
        Assert.Same(menu, ui.Window.FocusedElement);
        Assert.Equal(["row menu built"], log);

        Assert.True(ui.Press(Key.Escape));
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.True(menu.IsDisposed);
        Assert.Equal(["row menu built", "row menu cleaned up"], log);
        Assert.Equal("Done", ui.Driver.Focused()?.Label);
    }

    [Fact]
    public void What_has_no_menu_of_its_own_shows_its_ancestors_and_what_has_one_shows_its_own()
    {
        var log = new List<string>();
        using var ui = Chapters(log);
        // Where they are, found before a menu takes over what assistive technology reads.
        var (open, bookmark, done) = (Center(ui, "Open"), Center(ui, "Bookmark"), Center(ui, "Done"));
        ui.Driver.Click(open, button: PointerButtons.Secondary);
        ui.Frames();
        Assert.Equal(["Rename", "Delete"], Items(OpenMenu(ui)));
        // The secondary press didn't press the button.
        Assert.DoesNotContain("open", log);
        // A secondary press outside closes it, and does only that.
        ui.Driver.Click(new Point(380, 280), button: PointerButtons.Secondary);
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        ui.Driver.Click(bookmark, button: PointerButtons.Secondary);
        ui.Frames();
        var menu = OpenMenu(ui);
        Assert.Equal(["Remove Bookmark"], Items(menu));
        ui.Click(menu.Entries.GetChild(0).BoundsInWindow.Center.X, menu.Entries.GetChild(0).BoundsInWindow.Center.Y);
        ui.Frames();
        Assert.Equal(["row menu built", "row menu cleaned up", "remove"], log);

        // Nothing above Done makes one: a secondary press there shows nothing.
        ui.Driver.Click(done, button: PointerButtons.Secondary);
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
    }

    [Fact]
    public void A_secondary_press_an_element_handles_shows_no_menu()
    {
        var log = new List<string>();
        using var ui = Chapters(log, onRowPointerDown: e =>
        {
            if (e.ChangedButton == PointerButtons.Secondary) e.Handled = true;
        });
        ui.Driver.Click(ui.Driver.PointOn(ui.Driver.Find("Chapter 1", AccessibilityRole.Text)), button: PointerButtons.Secondary);
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.Empty(log);
    }

    [Fact]
    public void A_Control_click_on_Apple_platforms_reaches_the_elements_as_a_secondary_press_without_taking_focus()
    {
        var log = new List<string>();
        var presses = new List<(PointerButtons Button, KeyModifiers Modifiers)>();
        var handle = true;
        var releases = 0;
        using var ui = Chapters(log, KeyBindingStyle.Apple, onRowPointerDown: e =>
        {
            presses.Add((e.ChangedButton, e.Modifiers));
            if (handle) e.Handled = true;
        }, onRowPointerUp: _ => releases++);
        var focused = ui.Window.FocusedElement;
        var at = Center(ui, "Chapter 1", AccessibilityRole.Text);
        ui.Driver.Click(at, KeyModifiers.Control);
        ui.Frames();
        // Handled: no menu. The release is the press's, and reaches nothing (not a primary release without its press).
        Assert.Equal([(PointerButtons.Secondary, KeyModifiers.None)], presses);
        Assert.Equal(0, releases);
        Assert.Empty(ui.Window.Popups);
        Assert.Same(focused, ui.Window.FocusedElement);
        handle = false;
        ui.Driver.Click(at, KeyModifiers.Control);
        ui.Frames();
        Assert.Equal(["Rename", "Delete"], Items(OpenMenu(ui)));
        Assert.Equal(2, presses.Count);
        Assert.Equal(0, releases);
        Assert.True(ui.Press(Key.Escape));
        ui.Frames();
        Assert.Same(focused, ui.Window.FocusedElement);
    }

    [Fact]
    public void A_menu_given_or_taken_later_comes_and_goes_from_the_actions_of_the_nodes_in_its_element()
    {
        using var ui = new UIHarness(Window("Later", size: new Size(300, 200), content: () =>
            Card(accessibilityRole: AccessibilityRole.Group, accessibilityLabel: "Row", content: () =>
                StackPanel(content: () =>
                {
                    Label("Chapter");
                    Button("Open");
                }))));
        ui.Frames();
        var card = Assert.IsType<Card>(ui.Window.Content);
        var open = ui.Driver.Find("Open", AccessibilityRole.Button);
        Assert.Equal(AccessibilityActions.None, open.Actions & AccessibilityActions.ShowMenu);
        // The harness checks each frame that what assistive technology was told matches the tree.
        card.ContextMenu = () => new Menu { new MenuItem { Text = "Rename" } };
        ui.Frames();
        Assert.Equal(AccessibilityActions.ShowMenu, open.Actions & AccessibilityActions.ShowMenu);
        Assert.Equal(AccessibilityActions.ShowMenu, ui.Driver.Find("Row", AccessibilityRole.Group).Actions & AccessibilityActions.ShowMenu);
        card.ContextMenu = null;
        ui.Frames();
        Assert.Equal(AccessibilityActions.None, open.Actions & AccessibilityActions.ShowMenu);
    }

    [Fact]
    public void A_secondary_press_on_a_list_row_selects_it_unless_it_is_selected_and_shows_the_lists_menu()
    {
        var items = new ReactiveList<string>(["Apple", "Banana", "Cherry", "Damson"]);
        var selection = new ReactiveList<string>(["Apple", "Banana"]);
        var acted = new List<string>();
        using var ui = new UIHarness(Window("List", size: new Size(300, 240), content: () =>
            ListBox(items, item => Label(() => item.Value), selection: selection, multiple: true, rowHeight: 28, height: 200, accessibilityLabel: "Fruit",
                contextMenu: () => MenuItem("Delete", onClick: () => acted.AddRange(selection.Peek())))));
        ui.Frames();
        Point RowPoint(string text) => ui.Driver.PointOn(ui.Driver.Find(text, AccessibilityRole.Text));
        var banana = RowPoint("Banana");
        var damson = RowPoint("Damson");
        // In the selection: it stays as it is, and the menu acts on all of it.
        ui.Driver.Click(banana, button: PointerButtons.Secondary);
        ui.Frames();
        Assert.Equal(["Apple", "Banana"], selection.Peek());
        // Shown by the pointer, nothing highlighted: the first item is a key away.
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.True(ui.Press(Key.Enter));
        ui.Frames();
        Assert.Equal(["Apple", "Banana"], acted);
        acted.Clear();
        // Out of it: selected alone first.
        ui.Driver.Click(damson, button: PointerButtons.Secondary);
        ui.Frames();
        Assert.Equal(["Damson"], selection.Peek());
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.True(ui.Press(Key.Enter));
        ui.Frames();
        Assert.Equal(["Damson"], acted);
        acted.Clear();
        // Asked for by assistive technology on a row out of the selection: selected alone first, as by the pointer.
        var cherry = ui.Driver.Find("Cherry", AccessibilityRole.Text).Parent!;
        Assert.Equal(AccessibilityActions.ShowMenu, cherry.Actions & AccessibilityActions.ShowMenu);
        Assert.True(cherry.Perform(AccessibilityActions.ShowMenu));
        ui.Frames();
        Assert.Equal(["Cherry"], selection.Peek());
        Assert.True(ui.Press(Key.Enter));
        ui.Frames();
        Assert.Equal(["Cherry"], acted);
        // From the keyboard, with focus on the list: below its current row.
        var list = Assert.IsType<ListBox<string>>(ui.Window.Content);
        Assert.True(list.Focus());
        Assert.True(ui.Press(Key.ArrowDown));
        ui.Frames();
        // Found first: while a menu shows, only it is read.
        var damsonRow = ui.Driver.Find("Damson", AccessibilityRole.Text).Parent!.Bounds;
        Assert.True(ui.Press(Key.F10, KeyModifiers.Shift));
        ui.Frames();
        var menu = Assert.IsType<Menu>(Assert.Single(ui.Window.Popups).Content);
        Assert.Equal(damsonRow.X, menu.BoundsInWindow.X, 0.5f);
        Assert.Equal(damsonRow.Bottom, menu.BoundsInWindow.Y, 0.5f);
        Assert.True(ui.Press(Key.Escape));
        ui.Frames();
    }

    [Fact]
    public void A_secondary_press_on_a_row_of_a_list_without_a_menu_leaves_the_selection_alone()
    {
        var items = new ReactiveList<string>(["Apple", "Banana", "Cherry"]);
        var selected = new Signal<string>("Apple");
        using var ui = new UIHarness(Window("List", size: new Size(300, 200), content: () =>
            ListBox(items, item => Label(() => item.Value), selected: selected, rowHeight: 28, height: 150, accessibilityLabel: "Fruit")));
        ui.Frames();
        ui.Driver.Click(ui.Driver.PointOn(ui.Driver.Find("Cherry", AccessibilityRole.Text)), button: PointerButtons.Secondary);
        ui.Frames();
        Assert.Equal("Apple", selected.Peek());
        Assert.Empty(ui.Window.Popups);
    }

    [Fact]
    public void A_secondary_press_on_a_tree_row_selects_it_and_shows_the_trees_menu()
    {
        var names = new[] { "Window", "Toolbar", "Menu" };
        var selected = new Signal<int>(0);
        var acted = new List<int>();
        using var ui = new UIHarness(Window("Tree", size: new Size(300, 200), content: () =>
            TreeView(names.Length, template: index => Label(() => names[index.Value]), selected: selected, accessibilityLabel: "Parts",
                contextMenu: () => MenuItem("Remove", onClick: () => acted.Add(selected.Peek())))));
        ui.Frames();
        ui.Driver.Click(ui.Driver.PointOn(ui.Driver.Find("Menu", AccessibilityRole.Text)), button: PointerButtons.Secondary);
        ui.Frames();
        Assert.Equal(2, selected.Peek());
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.True(ui.Press(Key.Enter));
        ui.Frames();
        Assert.Equal([2], acted);
        // Asked for by assistive technology on another row: it is selected first.
        Assert.True(ui.Driver.Find("Toolbar", AccessibilityRole.Text).Parent!.Perform(AccessibilityActions.ShowMenu));
        ui.Frames();
        Assert.Equal(1, selected.Peek());
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.True(ui.Press(Key.Enter));
        ui.Frames();
        Assert.Equal([2, 1], acted);
    }

    [Fact]
    public void A_Control_click_is_a_secondary_press_on_Apple_platforms_where_there_is_a_menu_and_a_click_elsewhere()
    {
        var log = new List<string>();
        using (var apple = Chapters(log, KeyBindingStyle.Apple))
        {
            apple.Driver.Click(Center(apple, "Open"), KeyModifiers.Control);
            apple.Frames();
            Assert.Equal(["Rename", "Delete"], Items(OpenMenu(apple)));
            Assert.Equal(["row menu built"], log);
            Assert.True(apple.Press(Key.Escape));
            apple.Frames();
            // Where there is none, it is a click.
            apple.Driver.Click(Center(apple, "Done"), KeyModifiers.Control);
            apple.Frames();
            Assert.Empty(apple.Window.Popups);
            Assert.Equal(["row menu built", "row menu cleaned up", "done"], log);
        }
        log.Clear();
        using var pc = Chapters(log);
        pc.Driver.Click(Center(pc, "Open"), KeyModifiers.Control);
        pc.Frames();
        Assert.Empty(pc.Window.Popups);
        Assert.Equal(["open"], log);
    }

    [Fact]
    public void Shift_F10_or_the_Menu_key_show_it_under_where_focus_is_with_the_first_item_highlighted()
    {
        var log = new List<string>();
        using var ui = Chapters(log);
        Assert.True(ui.Press(Key.Tab));
        var open = Assert.IsType<Button>(ui.Window.FocusedElement);
        Assert.True(ui.Press(Key.F10, KeyModifiers.Shift));
        ui.Frames();
        var menu = OpenMenu(ui);
        Assert.Equal("Rename", menu.Highlighted?.Text);
        Assert.Equal(open.BoundsInWindow.X, menu.BoundsInWindow.X, 0.5f);
        Assert.Equal(open.BoundsInWindow.Bottom, menu.BoundsInWindow.Y, 0.5f);
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.True(ui.Press(Key.Enter));
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.Same(open, ui.Window.FocusedElement);
        Assert.Equal(["row menu built", "delete", "row menu cleaned up"], log);

        Assert.True(ui.Press(Key.ContextMenu));
        ui.Frames();
        Assert.Equal("Rename", OpenMenu(ui).Highlighted?.Text);
        Assert.True(ui.Press(Key.Escape));
        ui.Frames();
        // Where focus is has no menu: the keys do nothing.
        Assert.True(ui.Press(Key.Tab));
        Assert.True(ui.Press(Key.Tab));
        Assert.False(ui.Press(Key.ContextMenu));
        Assert.Empty(ui.Window.Popups);
    }

    [Fact]
    public void Assistive_technology_shows_the_menu_of_an_element_that_has_one()
    {
        var log = new List<string>();
        using var ui = Chapters(log);
        var row = ui.Driver.Find("Chapter 1", AccessibilityRole.Group);
        Assert.True((row.Actions & AccessibilityActions.ShowMenu) != 0);
        Assert.True((ui.Driver.Find("Done", AccessibilityRole.Button).Actions & AccessibilityActions.ShowMenu) == 0);
        // What is in the row offers the row's menu, as a secondary press on it shows; what has one of its own, its own.
        var open = ui.Driver.Find("Open", AccessibilityRole.Button);
        Assert.Equal(AccessibilityActions.Press | AccessibilityActions.Focus | AccessibilityActions.ShowMenu, open.Actions);
        var openBounds = open.Bounds;
        Assert.True(ui.Driver.Find("Bookmark", AccessibilityRole.Button).Perform(AccessibilityActions.ShowMenu));
        ui.Frames();
        Assert.Equal(["Remove Bookmark"], ui.Driver.Labels(AccessibilityRole.MenuItem));
        Assert.True(ui.Press(Key.Escape));
        ui.Frames();
        // Found again: while a menu is shown, only it is read, and the nodes outside end.
        Assert.True(ui.Driver.Find("Open", AccessibilityRole.Button).Perform(AccessibilityActions.ShowMenu));
        ui.Frames();
        // Below the node it was asked on, as a menu button's menu is.
        var shown = OpenMenu(ui);
        Assert.Equal(openBounds.X, shown.BoundsInWindow.X, 0.5f);
        Assert.Equal(openBounds.Bottom + Menu.Gap, shown.BoundsInWindow.Y, 0.5f);
        Assert.Equal(["Rename", "Delete"], ui.Driver.Labels(AccessibilityRole.MenuItem));
        Assert.True(ui.Press(Key.Escape));
        ui.Frames();
        log.Clear();
        Assert.True(ui.Driver.Find("Chapter 1", AccessibilityRole.Group).Perform(AccessibilityActions.ShowMenu));
        ui.Frames();
        Assert.Equal(["Rename", "Delete"], ui.Driver.Labels(AccessibilityRole.MenuItem));
        Assert.Equal("Rename", ui.Driver.Focused()?.Label);
        Assert.True(ui.Driver.Find("Delete", AccessibilityRole.MenuItem).Perform(AccessibilityActions.Press));
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.Contains("delete", log);
    }

    [Fact]
    public void A_disabled_element_shows_no_menu()
    {
        var log = new List<string>();
        using var ui = new UIHarness(Window("Disabled", size: new Size(300, 200), content: () =>
            Button("Open", enabled: false, contextMenu: () => MenuItem("Rename", onClick: () => log.Add("rename")))));
        ui.Frames();
        ui.Driver.Click(new Point(150, 100), button: PointerButtons.Secondary);
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.Empty(log);
    }
}
