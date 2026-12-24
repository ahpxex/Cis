using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Menus: the commands a menu button or a context opens, their keys, submenus and what assistive technology reads.</summary>
public class MenuTests
{
    /// <summary>
    /// A window with an Edit menu button (undo, a disabled redo, the clipboard, a checked setting and a submenu) and a
    /// text box after it, logging what the menu does in <paramref name="log"/>.
    /// </summary>
    private static (UIHarness Ui, MenuButton Button) Edit(List<string> log, Signal<bool>? wrap = null, Theme? theme = null, bool checkFrames = true)
    {
        wrap ??= new Signal<bool>(true);
        MenuButton? button = null;
        var ui = new UIHarness(Window("Menus", size: new Size(420, 360), content: () =>
            StackPanel(padding: 20, spacing: 10, background: (theme ?? Theme.Light).Background, theme: theme ?? Theme.Light, content: () =>
            {
                button = MenuButton(text: "Edit", horizontalAlignment: Alignment.Start, menu: () =>
                {
                    log.Add("built");
                    OnCleanup(() => log.Add("cleaned up"));
                    MenuItem("Undo", onClick: () => log.Add($"undo, focus on {Describe(button!.Window!.FocusedElement)}"),
                        shortcut: KeyGesture.Shortcut(Key.Z));
                    MenuItem("Redo", enabled: false, shortcut: KeyGesture.Shortcut(Key.Z, KeyModifiers.Shift));
                    MenuSeparator();
                    MenuItem("Cut", icon: Icons.Copy, onClick: () => log.Add("cut"), shortcut: KeyGesture.Shortcut(Key.X));
                    MenuItem("Copy", onClick: () => log.Add("copy"), shortcut: KeyGesture.Shortcut(Key.C));
                    MenuItem("Paste", onClick: () => log.Add("paste"), shortcut: KeyGesture.Shortcut(Key.V));
                    MenuSeparator();
                    MenuItem("Wrap Lines", isChecked: wrap, onClick: () => wrap.Value = !wrap.Value);
                    MenuItem("Transform", submenu: () =>
                    {
                        log.Add("submenu built");
                        OnCleanup(() => log.Add("submenu cleaned up"));
                        MenuItem("Uppercase", onClick: () => log.Add("uppercase"));
                        MenuItem("Lowercase", onClick: () => log.Add("lowercase"));
                    });
                });
                TextBox("", accessibilityLabel: "Notes");
            })), TestSystemFonts.With(new HeadlessOptions { Scale = 2 }, TestSystemFonts.SansWeights), checkFrames);
        ui.Frames();
        return (ui, button!);
    }

    private static string Describe(Element? element) => element switch
    {
        null => "nothing",
        MenuItem item => item.Text,
        MenuButton => "the button",
        _ => element.GetType().Name,
    };

    private static Menu OpenMenu(MenuButton button) => Assert.IsType<Menu>(button.OpenMenu);

    private static MenuItem Item(Menu menu, string text) =>
        menu.Entries.Children.ToArray().OfType<MenuItem>().Single(item => item.Text == text);

    private static Point Center(Element element) => element.BoundsInWindow.Center;

    [Fact]
    public void Gestures_are_written_as_each_platform_writes_them()
    {
        Assert.Equal("⌘N", KeyGesture.Shortcut(Key.N).Describe(KeyBindingStyle.Apple));
        Assert.Equal("Ctrl+N", KeyGesture.Shortcut(Key.N).Describe(KeyBindingStyle.Pc));
        Assert.Equal("⇧⌘Z", KeyGesture.Shortcut(Key.Z, KeyModifiers.Shift).Describe(KeyBindingStyle.Apple));
        Assert.Equal("Ctrl+Shift+Z", KeyGesture.Shortcut(Key.Z, KeyModifiers.Shift).Describe(KeyBindingStyle.Pc));
        Assert.Equal("⌃⌥⌘↩", KeyGesture.Shortcut(Key.Enter, KeyModifiers.Control | KeyModifiers.Alt).Describe(KeyBindingStyle.Apple));
        Assert.Equal("Alt+Enter", new KeyGesture(Key.Enter, KeyModifiers.Alt).Describe(KeyBindingStyle.Pc));
        Assert.Equal("⌫", new KeyGesture(Key.Backspace).Describe(KeyBindingStyle.Apple));
        Assert.Equal("Del", new KeyGesture(Key.Delete).Describe(KeyBindingStyle.Pc));
        Assert.Equal("⌘,", KeyGesture.Shortcut(Key.Comma).Describe(KeyBindingStyle.Apple));
        Assert.Equal("Ctrl+1", KeyGesture.Shortcut(Key.Digit1).Describe(KeyBindingStyle.Pc));
        Assert.Equal("F5", new KeyGesture(Key.F5).Describe(KeyBindingStyle.Pc));
        Assert.Equal(KeyModifiers.Meta | KeyModifiers.Shift, KeyGesture.Shortcut(Key.Z, KeyModifiers.Shift).ModifiersFor(KeyBindingStyle.Apple));
        Assert.Equal(KeyModifiers.Control | KeyModifiers.Shift, KeyGesture.Shortcut(Key.Z, KeyModifiers.Shift).ModifiersFor(KeyBindingStyle.Pc));
    }

    [Fact]
    public void A_gesture_matches_its_keys_going_down_on_the_platform_and_no_others()
    {
        var undo = KeyGesture.Shortcut(Key.Z);
        var redo = KeyGesture.Shortcut(Key.Z, KeyModifiers.Shift);
        var log = new List<string>();
        using var ui = new UIHarness(Window("Keys", content: () => StackPanel(onKeyDown: e =>
        {
            if (undo.Matches(e)) log.Add("undo");
            if (redo.Matches(e)) log.Add("redo");
        }, content: () => Button("Focus"))));
        ui.Frames();
        Assert.True(ui.Press(Key.Tab));
        ui.Driver.PressShortcut(Key.Z);
        ui.Driver.PressShortcut(Key.Z, KeyModifiers.Shift);
        ui.Press(Key.Z);
        ui.Press(Key.Z, KeyModifiers.Alt | ui.Window.KeyBindings.ShortcutModifier());
        Assert.Equal(["undo", "redo"], log);
    }

    [Fact]
    public void A_press_opens_the_menu_below_with_nothing_highlighted_and_choosing_closes_it_and_acts_with_focus_back_on_the_button()
    {
        var log = new List<string>();
        var (ui, button) = Edit(log);
        using var _ = ui;
        ui.Click(Center(button).X, Center(button).Y);
        ui.Frames();
        var menu = OpenMenu(button);
        Assert.True(button.IsMenuOpen);
        Assert.Equal(button.BoundsInWindow.Bottom + Menu.Gap, menu.BoundsInWindow.Y, 0.5f);
        Assert.Equal(button.BoundsInWindow.X, menu.BoundsInWindow.X, 0.5f);
        Assert.Null(menu.Highlighted);
        Assert.Equal(["built"], log);
        // The shortcuts are written as the platform writes them.
        Assert.Equal(KeyGesture.Shortcut(Key.Z).Describe(ui.Window.KeyBindings), Item(menu, "Undo").Shortcut!.Value.Describe(ui.Window.KeyBindings));

        // The pointer moving onto an item highlights it; a click chooses it.
        var undo = Item(menu, "Undo");
        ui.Move(Center(undo).X, Center(undo).Y);
        ui.Frames();
        Assert.Same(undo, menu.Highlighted);
        ui.Click(Center(undo).X, Center(undo).Y);
        ui.Frames();
        Assert.False(button.IsMenuOpen);
        Assert.Empty(ui.Window.Popups);
        Assert.Equal(["built", "undo, focus on the button", "cleaned up"], log);
        Assert.Same(button, ui.Window.FocusedElement);
        Assert.True(menu.IsDisposed);
    }

    [Fact]
    public void The_keys_open_it_with_the_first_item_highlighted_and_move_through_the_items_skipping_separators_and_disabled_ones()
    {
        var log = new List<string>();
        var (ui, button) = Edit(log);
        using var _ = ui;
        Assert.True(ui.Press(Key.Tab));
        Assert.Same(button, ui.Window.FocusedElement);
        Assert.True(ui.Press(Key.ArrowDown));
        ui.Frames();
        var menu = OpenMenu(button);
        Assert.Same(Item(menu, "Undo"), menu.Highlighted);
        // Past the disabled redo and the separator; no further than the ends.
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.Same(Item(menu, "Cut"), menu.Highlighted);
        Assert.True(ui.Press(Key.ArrowUp));
        Assert.Same(Item(menu, "Undo"), menu.Highlighted);
        Assert.True(ui.Press(Key.ArrowUp));
        Assert.Same(Item(menu, "Undo"), menu.Highlighted);
        Assert.True(ui.Press(Key.End));
        Assert.Same(Item(menu, "Transform"), menu.Highlighted);
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.Same(Item(menu, "Transform"), menu.Highlighted);
        Assert.True(ui.Press(Key.Home));
        Assert.Same(Item(menu, "Undo"), menu.Highlighted);
        // A letter goes to the next item starting with it, around the end.
        Assert.True(ui.Press(Key.C));
        Assert.Same(Item(menu, "Cut"), menu.Highlighted);
        Assert.True(ui.Press(Key.C));
        Assert.Same(Item(menu, "Copy"), menu.Highlighted);
        Assert.True(ui.Press(Key.C));
        Assert.Same(Item(menu, "Cut"), menu.Highlighted);
        // Tab stays.
        Assert.True(ui.Press(Key.Tab));
        Assert.Same(Item(menu, "Cut"), menu.Highlighted);
        Assert.True(button.IsMenuOpen);

        Assert.True(ui.Press(Key.Escape));
        ui.Frames();
        Assert.False(button.IsMenuOpen);
        Assert.Same(button, ui.Window.FocusedElement);
        Assert.Equal(["built", "cleaned up"], log);

        // Space opens it too, and Enter chooses.
        Assert.True(ui.Press(Key.Space));
        ui.Frames();
        menu = OpenMenu(button);
        Assert.Same(Item(menu, "Undo"), menu.Highlighted);
        Assert.True(ui.Press(Key.P));
        Assert.True(ui.Press(Key.Enter));
        ui.Frames();
        Assert.False(button.IsMenuOpen);
        Assert.Equal(["built", "cleaned up", "built", "paste", "cleaned up"], log);
        Assert.Same(button, ui.Window.FocusedElement);
    }

    [Fact]
    public void Right_opens_a_submenu_beside_its_item_Left_closes_it_and_choosing_in_it_closes_the_whole_menu()
    {
        var log = new List<string>();
        var (ui, button) = Edit(log);
        using var _ = ui;
        Assert.True(ui.Press(Key.Tab));
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.True(ui.Press(Key.End));
        var menu = OpenMenu(button);
        var transform = Item(menu, "Transform");
        // Right on an item without a submenu does nothing.
        Assert.True(ui.Press(Key.ArrowUp));
        Assert.True(ui.Press(Key.ArrowRight));
        Assert.Null(menu.OpenSubmenu);
        Assert.True(ui.Press(Key.ArrowDown));

        Assert.True(ui.Press(Key.ArrowRight));
        ui.Frames();
        var submenu = Assert.IsType<Menu>(menu.OpenSubmenu);
        Assert.Same(transform, submenu.ParentItem);
        Assert.Same(Item(submenu, "Uppercase"), submenu.Highlighted);
        // Beside the item, its first item level with it.
        Assert.True(submenu.BoundsInWindow.X >= transform.BoundsInWindow.Right - 0.5f, $"{submenu.BoundsInWindow} beside {transform.BoundsInWindow}");
        Assert.Equal(transform.BoundsInWindow.Y, Item(submenu, "Uppercase").BoundsInWindow.Y, 1f);
        Assert.Equal(["built", "submenu built"], log);

        Assert.True(ui.Press(Key.ArrowLeft));
        ui.Frames();
        Assert.Null(menu.OpenSubmenu);
        Assert.Same(transform, menu.Highlighted);
        Assert.True(submenu.IsDisposed);
        Assert.Equal(["built", "submenu built", "submenu cleaned up"], log);
        Assert.True(button.IsMenuOpen);

        // Enter opens it too; Escape in it closes it alone.
        Assert.True(ui.Press(Key.Enter));
        ui.Frames();
        submenu = Assert.IsType<Menu>(menu.OpenSubmenu);
        Assert.True(ui.Press(Key.Escape));
        ui.Frames();
        Assert.Null(menu.OpenSubmenu);
        Assert.True(button.IsMenuOpen);
        Assert.Same(transform, menu.Highlighted);

        Assert.True(ui.Press(Key.ArrowRight));
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.True(ui.Press(Key.Enter));
        ui.Frames();
        Assert.False(button.IsMenuOpen);
        Assert.Empty(ui.Window.Popups);
        Assert.Same(button, ui.Window.FocusedElement);
        Assert.Equal(["built", "submenu built", "submenu cleaned up", "submenu built", "submenu cleaned up", "submenu built", "lowercase",
            "cleaned up", "submenu cleaned up"], log);
    }

    [Fact]
    public void The_pointer_resting_on_an_item_opens_its_submenu_and_resting_on_another_closes_it()
    {
        var log = new List<string>();
        var (ui, button) = Edit(log);
        using var _ = ui;
        ui.Click(Center(button).X, Center(button).Y);
        ui.Frames();
        var menu = OpenMenu(button);
        var transform = Item(menu, "Transform");
        ui.Move(Center(transform).X, Center(transform).Y);
        ui.Frames();
        Assert.Same(transform, menu.Highlighted);
        Assert.Null(menu.OpenSubmenu);
        ui.Platform.AdvanceTime(InputSettings.Default.SubmenuDelay);
        ui.Frames();
        var submenu = Assert.IsType<Menu>(menu.OpenSubmenu);
        // Nothing in it is highlighted until the pointer gets there.
        Assert.Null(submenu.Highlighted);
        var upper = Item(submenu, "Uppercase");
        ui.Move(Center(upper).X, Center(upper).Y);
        ui.Frames();
        Assert.Same(upper, submenu.Highlighted);
        Assert.Same(submenu, menu.OpenSubmenu);

        // Onto another item of the menu: the submenu stays until the pointer rests there.
        var copy = Item(menu, "Copy");
        ui.Move(Center(copy).X, Center(copy).Y);
        ui.Frames();
        Assert.Same(copy, menu.Highlighted);
        Assert.Same(submenu, menu.OpenSubmenu);
        ui.Platform.AdvanceTime(InputSettings.Default.SubmenuDelay);
        ui.Frames();
        Assert.Null(menu.OpenSubmenu);
        Assert.True(submenu.IsDisposed);
        Assert.True(button.IsMenuOpen);
    }

    [Fact]
    public void A_submenu_opens_after_the_users_menu_delay()
    {
        var log = new List<string>();
        var (ui, button) = Edit(log);
        using var _ = ui;
        ui.Platform.SetInputSettings(InputSettings.Default with { SubmenuDelay = TimeSpan.FromMilliseconds(900) });
        ui.Click(Center(button).X, Center(button).Y);
        ui.Frames();
        var menu = OpenMenu(button);
        var transform = Item(menu, "Transform");
        ui.Move(Center(transform).X, Center(transform).Y);
        ui.Frames();
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(899));
        ui.Frames();
        Assert.Null(menu.OpenSubmenu);
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(1));
        ui.Frames();
        Assert.IsType<Menu>(menu.OpenSubmenu);
    }

    [Fact]
    public void A_press_on_the_menu_a_submenu_hangs_from_chooses_the_item_and_a_press_outside_closes_them_all()
    {
        var log = new List<string>();
        var (ui, button) = Edit(log);
        using var _ = ui;
        Assert.True(ui.Press(Key.Tab));
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.True(ui.Press(Key.End));
        Assert.True(ui.Press(Key.ArrowRight));
        ui.Frames();
        var menu = OpenMenu(button);
        Assert.NotNull(menu.OpenSubmenu);
        var copy = Item(menu, "Copy");
        ui.Click(Center(copy).X, Center(copy).Y);
        ui.Frames();
        Assert.False(button.IsMenuOpen);
        Assert.Empty(ui.Window.Popups);
        Assert.Contains("copy", log);

        Assert.True(ui.Press(Key.ArrowDown));
        Assert.True(ui.Press(Key.End));
        Assert.True(ui.Press(Key.ArrowRight));
        ui.Frames();
        menu = OpenMenu(button);
        var submenu = Assert.IsType<Menu>(menu.OpenSubmenu);
        ui.Click(400, 340);
        ui.Frames();
        Assert.False(button.IsMenuOpen);
        Assert.Empty(ui.Window.Popups);
        Assert.True(submenu.IsDisposed);
        Assert.True(menu.IsDisposed);
        Assert.Same(button, ui.Window.FocusedElement);
        Assert.Equal(log.Count(e => e == "built"), log.Count(e => e == "cleaned up"));
        Assert.Equal(log.Count(e => e == "submenu built"), log.Count(e => e == "submenu cleaned up"));
    }

    [Fact]
    public void A_press_on_the_button_while_its_menu_is_open_only_closes_it()
    {
        var log = new List<string>();
        var (ui, button) = Edit(log);
        using var _ = ui;
        var at = Center(button);
        ui.Click(at.X, at.Y);
        ui.Frames();
        Assert.True(button.IsMenuOpen);
        ui.Click(at.X, at.Y);
        ui.Frames();
        Assert.False(button.IsMenuOpen);
        ui.Click(at.X, at.Y);
        ui.Frames();
        Assert.True(button.IsMenuOpen);
        Assert.Equal(["built", "cleaned up", "built"], log);
    }

    [Fact]
    public void It_reads_as_a_pop_up_button_expanded_while_its_menu_of_items_is_open()
    {
        var log = new List<string>();
        var wrap = new Signal<bool>(true);
        var (ui, button) = Edit(log, wrap);
        using var _ = ui;
        var node = ui.Driver.Find("Edit", AccessibilityRole.MenuButton);
        Assert.Equal(AccessibilityStates.Expandable, node.States & (AccessibilityStates.Expandable | AccessibilityStates.Expanded));
        Assert.True(node.Perform(AccessibilityActions.Press));
        ui.Frames();
        Assert.True(button.IsMenuOpen);
        // While open, the menu is all there is to read: it holds focus, as a dialog does.
        Assert.DoesNotContain(ui.Driver.Nodes(), n => n.Role == AccessibilityRole.MenuButton);
        Assert.NotNull(ui.Driver.FindAll(role: AccessibilityRole.Menu).SingleOrDefault());
        // The items by their texts alone, without the keys after them; the separators not at all.
        Assert.Equal(["Undo", "Redo", "Cut", "Copy", "Paste", "Wrap Lines", "Transform"], ui.Driver.Labels(AccessibilityRole.MenuItem));
        Assert.True((ui.Driver.Find("Wrap Lines", AccessibilityRole.MenuItem).States & AccessibilityStates.Checked) != 0);
        Assert.True((ui.Driver.Find("Redo", AccessibilityRole.MenuItem).States & AccessibilityStates.Disabled) != 0);
        Assert.Same(ui.Driver.Find("Undo", AccessibilityRole.MenuItem), ui.Driver.Focused());

        // Pressing an item through assistive technology chooses it.
        Assert.True(ui.Driver.Find("Wrap Lines", AccessibilityRole.MenuItem).Perform(AccessibilityActions.Press));
        ui.Frames();
        Assert.False(wrap.Value);
        Assert.False(button.IsMenuOpen);
        Assert.True((ui.Driver.Find("Edit", AccessibilityRole.MenuButton).States & AccessibilityStates.Expanded) == 0);
        ui.Driver.Click("Edit", AccessibilityRole.MenuButton);
        ui.Frames();
        Assert.True((ui.Driver.Find("Wrap Lines", AccessibilityRole.MenuItem).States & AccessibilityStates.Checked) == 0);
    }

    [Fact]
    public void A_menu_closed_by_what_opening_it_set_off_is_told_closed_before_Open_returns()
    {
        var reasons = new List<PopupCloseReason>();
        TextBox? box = null;
        using var ui = new UIHarness(Window("Menus", size: new Size(300, 200), content: () => StackPanel(padding: 20, content: () =>
            // Losing focus to the menu closes what popups there are, as an app's handler might.
            box = TextBox("", accessibilityLabel: "Notes", onLostFocus: () =>
            {
                foreach (var popup in box!.Window!.Popups.ToList()) popup.Close();
            }))));
        ui.Frames();
        Assert.True(box!.Focus());
        var menu = new Menu { new MenuItem("Undo"), new MenuItem("Redo") };
        menu.Closed += reasons.Add;
        var shown = menu.Open(box, at: new Point(10, 10), highlightFirst: true);
        Assert.False(shown.IsOpen);
        Assert.False(menu.IsOpen);
        Assert.Equal([PopupCloseReason.Closed], reasons);
        ui.Frames();
        menu.Dispose();
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Menus_draw_in_both_themes(string scheme)
    {
        var log = new List<string>();
        var (ui, button) = Edit(log, theme: scheme == "dark" ? Theme.Dark : Theme.Light);
        using var _ = ui;
        Assert.True(ui.Press(Key.Tab));
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.True(ui.Press(Key.End));
        Assert.True(ui.Press(Key.ArrowRight));
        ui.Settle();
        var menu = OpenMenu(button);
        Assert.NotNull(menu.OpenSubmenu);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"menus-{scheme}");
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Items_with_a_second_line_draw_it_smaller_under_their_text(string scheme)
    {
        MenuButton? button = null;
        using var ui = new UIHarness(Window("Menu", size: new Size(300, 260), theme: scheme == "dark" ? Theme.Dark : Theme.Light, content: () =>
            StackPanel(padding: 12, content: () => button = MenuButton(text: "Share", horizontalAlignment: Alignment.Start, menu: () =>
            {
                MenuItem("Copy Link", icon: Icons.Copy, subtitle: "Anyone with it can read", shortcut: new KeyGesture(Key.C, WithShortcutModifier: true));
                MenuItem("Send a Copy", subtitle: "Changes stay yours");
                MenuItem("Shared Folder", isChecked: true, subtitle: "Offline", enabled: false);
                MenuSeparator();
                MenuItem("Stop Sharing");
            }))), TestSystemFonts.With(new HeadlessOptions { Scale = 2 }, TestSystemFonts.SansWeights));
        ui.Frames();
        Assert.True(ui.Press(Key.Tab));
        Assert.True(ui.Press(Key.ArrowDown));
        ui.Settle();
        foreach (var name in (string[])["Copy Link, Anyone with it can read", "Send a Copy, Changes stay yours", "Shared Folder, Offline", "Stop Sharing"])
        {
            _ = ui.Driver.Find(name, AccessibilityRole.MenuItem);
        }
        Assert.NotNull(OpenMenu(button!));
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"menu-second-lines-{scheme}");
    }

    [Fact]
    public void Moving_the_highlight_with_the_arrow_keys_allocates_nothing()
    {
        var log = new List<string>();
        var (ui, button) = Edit(log, checkFrames: false);
        using var _ = ui;
        Assert.True(ui.Press(Key.Tab));
        Assert.True(ui.Press(Key.ArrowDown));
        ui.Frames();
        Assert.True(button.IsMenuOpen);
        void Move()
        {
            for (var i = 0; i < 8; i++)
            {
                ui.Press(i < 4 ? Key.ArrowDown : Key.ArrowUp);
                ui.Platform.RenderFrames();
            }
        }
        for (var i = 0; i < 40; i++) Move();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Move));
    }
}
