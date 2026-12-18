using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// Builds the menus a window's menu bar opens (<see cref="MenuBarStrip"/>) from the app's menu bar as the window draws
/// it (<see cref="MenuBarModel"/>): each time one opens, as a menu button's are. What an entry shows (its text, check,
/// keys, whether it is enabled and shown) follows the app's changes while the menu is open; the entries themselves are
/// those there when it opened.
/// </summary>
/// <remarks>
/// <para>
/// The app's commands in the application menu (<c>ApplicationMenu(...)</c>, on macOS the menu named after the app) go at
/// the end of the app's first menu, after a line, as Windows apps keep such commands in their first menu. There is no
/// Exit: Windows closes a window from its title bar and with Alt+F4, and an app ends as its last window closes.
/// </para>
/// <para>
/// The platform's own Edit menu (<c>EditMenu()</c>) is drawn here, as Windows draws none: Undo, Redo, Cut, Copy, Paste
/// and Select All for what has focus, each enabled as the text being edited allows it (Cut and Copy with a selection,
/// Paste with a clipboard, Select All with text), or as the focused element answers (<see cref="Element.OnEditCommand"/>)
/// where no text is. The platform's own Window menu (<c>WindowMenu()</c>) has no counterpart on Windows, where the
/// taskbar lists the windows: it isn't shown.
/// </para>
/// </remarks>
internal static class WindowMenus
{
    /// <summary>The menu <paramref name="title"/> opens, one of <paramref name="model"/>'s menus; null for an entry that opens none (a command, chosen at once).</summary>
    public static Menu? Build(MenuBarModel model, MenuBarModel.Item title, Window window)
    {
        switch (title.Kind)
        {
            case NativeMenuItemKind.Submenu:
                {
                    var menu = new Menu();
                    Add(menu, title.Submenu!, window);
                    if (IsFirstMenu(model, title) && HasShown(model.ApplicationItems))
                    {
                        menu.Add(new MenuSeparator());
                        Add(menu, model.ApplicationItems, window);
                    }
                    return menu;
                }
            case NativeMenuItemKind.EditMenu:
                {
                    var menu = new Menu();
                    AddEditCommands(menu, window);
                    return menu;
                }
            default:
                return null;
        }
    }

    /// <summary>The text the title of <paramref name="item"/> shows, one of the bar's menus: the app's, or the Edit menu's, which the platform names.</summary>
    public static string TitleOf(MenuBarModel.Item item) => item.Kind == NativeMenuItemKind.EditMenu ? "Edit" : item.Text;

    /// <summary>Whether the bar shows a title for <paramref name="item"/>: a menu, the Edit menu, or a command; not a line or the Window menu.</summary>
    public static bool HasTitle(MenuBarModel.Item item) =>
        item.Kind is NativeMenuItemKind.Submenu or NativeMenuItemKind.EditMenu or NativeMenuItemKind.Command;

    private static bool IsFirstMenu(MenuBarModel model, MenuBarModel.Item title)
    {
        foreach (var item in model.Menus.Items.Peek())
        {
            if (item.Kind == NativeMenuItemKind.Submenu) return ReferenceEquals(item, title);
        }
        return false;
    }

    private static bool HasShown(MenuBarModel.Menu menu)
    {
        foreach (var item in menu.Items.Peek())
        {
            if (item.IsVisible && item.Kind != NativeMenuItemKind.Separator) return true;
        }
        return false;
    }

    /// <summary>Adds an entry to <paramref name="menu"/> for each of <paramref name="source"/>'s.</summary>
    private static void Add(Menu menu, MenuBarModel.Menu source, Window window)
    {
        foreach (var item in source.Items.Peek())
        {
            switch (item.Kind)
            {
                case NativeMenuItemKind.Separator:
                    {
                        var separator = new MenuSeparator();
                        separator.Bind(() => item.IsVisible, shown => separator.IsVisible = shown);
                        menu.Add(separator);
                        break;
                    }
                case NativeMenuItemKind.Command:
                    {
                        var entry = Entry(item);
                        entry.Bind(() => item.IsChecked, isChecked => entry.IsChecked = isChecked);
                        entry.Bind(() => item.Shortcut, shortcut => entry.Shortcut = shortcut is { } keys ? new KeyGesture(keys.Key, keys.Modifiers) : null);
                        entry.Click += () => item.Chosen?.Invoke();
                        menu.Add(entry);
                        break;
                    }
                case NativeMenuItemKind.Submenu:
                    {
                        var entry = Entry(item);
                        var submenu = item.Submenu!;
                        entry.Submenu = () =>
                        {
                            var built = new Menu();
                            Add(built, submenu, window);
                            return built;
                        };
                        menu.Add(entry);
                        break;
                    }
                case NativeMenuItemKind.EditMenu:
                    {
                        // Only the bar's own menus are the platform's Edit menu; one further in is a submenu of it.
                        var entry = new MenuItem("Edit")
                        {
                            Submenu = () =>
                            {
                                var built = new Menu();
                                AddEditCommands(built, window);
                                return built;
                            },
                        };
                        menu.Add(entry);
                        break;
                    }
            }
        }
    }

    /// <summary>An entry for <paramref name="item"/>, showing its text and enabled and shown as it is.</summary>
    private static MenuItem Entry(MenuBarModel.Item item)
    {
        var entry = new MenuItem();
        entry.Bind(() => item.Text, text => entry.Text = text);
        entry.Bind(() => item.IsEnabled, enabled => entry.IsEnabled = enabled);
        entry.Bind(() => item.IsVisible, shown => entry.IsVisible = shown);
        return entry;
    }

    /// <summary>The Edit menu's commands, for what has focus in <paramref name="window"/> as the menu opens.</summary>
    private static void AddEditCommands(Menu menu, Window window)
    {
        var apple = window.KeyBindings == KeyBindingStyle.Apple;
        menu.Add(EditCommandEntry(window, EditCommand.Undo, "Undo", KeyGesture.Shortcut(Key.Z)));
        menu.Add(EditCommandEntry(window, EditCommand.Redo, "Redo", apple ? KeyGesture.Shortcut(Key.Z, KeyModifiers.Shift) : KeyGesture.Shortcut(Key.Y)));
        menu.Add(new MenuSeparator());
        menu.Add(EditCommandEntry(window, EditCommand.Cut, "Cut", KeyGesture.Shortcut(Key.X)));
        menu.Add(EditCommandEntry(window, EditCommand.Copy, "Copy", KeyGesture.Shortcut(Key.C)));
        menu.Add(EditCommandEntry(window, EditCommand.Paste, "Paste", KeyGesture.Shortcut(Key.V)));
        menu.Add(new MenuSeparator());
        menu.Add(EditCommandEntry(window, EditCommand.SelectAll, "Select All", KeyGesture.Shortcut(Key.A)));
    }

    private static MenuItem EditCommandEntry(Window window, EditCommand command, string text, KeyGesture keys)
    {
        // Asked now, while what has focus still has it: the menu takes focus once it opens.
        var entry = new MenuItem(text) { Shortcut = keys, IsEnabled = window.CanPerformEditCommand(command) };
        // Chosen, the menu has closed and focus is back where it was.
        entry.Click += () => window.PerformEditCommand(command);
        return entry;
    }
}
