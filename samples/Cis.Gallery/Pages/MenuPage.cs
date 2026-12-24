using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Menus: a menu button's menu with icons, shortcuts, ticks, a submenu and a disabled item; a context menu; and the app's menu bar, placed in the page.</summary>
public static class MenuPage
{
    /// <summary>The menu button's text and name, which the walk and the tests find it by.</summary>
    public const string EditName = "Edit";

    /// <summary>
    /// How the words on the area whose context menu the page shows start, which the walk and the tests press them by:
    /// on a Mac they go on to name the Control-click, which is a secondary press only there.
    /// </summary>
    public const string AreaText = "Right-click";

    public static void Build() =>
        Page(GalleryPage.Menu, () =>
        {
            Example("A menu button", () =>
            {
                var last = new Signal<string>("Nothing chosen yet.");
                var wrap = new Signal<bool>(true);
                var zoom = new Signal<int>(100);
                StackPanel(spacing: 10, content: () =>
                {
                    Flex(wrap: true, spacing: 8, lineSpacing: 8, content: () =>
                    {
                        MenuButton(text: EditName, menu: () =>
                        {
                            MenuItem("Cut", shortcut: new KeyGesture(Key.X, WithShortcutModifier: true), onClick: () => last.Value = "Cut.");
                            MenuItem("Copy", icon: Icons.Copy, shortcut: new KeyGesture(Key.C, WithShortcutModifier: true), onClick: () => last.Value = "Copied.");
                            MenuItem("Paste", shortcut: new KeyGesture(Key.V, WithShortcutModifier: true), onClick: () => last.Value = "Pasted.");
                            // Disabled: the keys pass it by, and it reads as dimmed.
                            MenuItem("Paste and Match Style", enabled: false);
                            MenuSeparator();
                            MenuItem("Wrap Lines", isChecked: wrap, onClick: () => wrap.Value = !wrap.Peek());
                            MenuItem("Zoom", submenu: () =>
                            {
                                foreach (var percent in (int[])[50, 100, 200])
                                {
                                    MenuItem($"{percent}%", isChecked: Bind(() => zoom.Value == percent), onClick: () => zoom.Value = percent);
                                }
                            });
                        });
                        // A menu button that looks like an icon button: a name for screen readers, a tip for the pointer.
                        MenuButton(style: ButtonStyle.Borderless, chevron: false, accessibilityLabel: "More actions", toolTip: "More actions",
                            content: () => Icon(Icons.More), menu: () =>
                            {
                                MenuItem("Duplicate", subtitle: "With its comments", onClick: () => last.Value = "Duplicated.");
                                MenuItem("Rename…", icon: Icons.Edit, onClick: () => last.Value = "Renaming.");
                                MenuSeparator();
                                MenuItem("Move to Trash", icon: Icons.Trash, onClick: () => last.Value = "Moved to the trash.");
                            });
                    });
                    Note(() => $"{last.Value} Lines {(wrap.Value ? "wrap" : "don't wrap")}; zoomed to {zoom.Value}%.");
                });
            });
            Example("Second lines", () =>
            {
                // A line under an item's text, smaller, for what the choice means; the app's menus outside its windows have them too, on macOS.
                MenuButton(text: "Share", horizontalAlignment: Alignment.Start, menu: () =>
                {
                    MenuItem("Copy Link", icon: Icons.Copy, subtitle: "Anyone with the link can read");
                    MenuItem("Send a Copy", subtitle: "Changes to it don't come back");
                });
            });
            Example("A context menu", () =>
            {
                var rating = new Signal<int>(0);
                var last = new Signal<string>("");
                StackPanel(spacing: 10, content: () =>
                {
                    // The menu belongs to the area: a right click (or on a Mac a Control-click) anywhere on it opens it where pressed.
                    Box(height: 120, cornerRadius: 8, background: Themed(t => t.Background), borderBrush: Themed(t => t.Border), borderWidth: 1,
                        contextMenu: () =>
                        {
                            MenuItem("Open", onClick: () => last.Value = "Opened.");
                            MenuItem("Copy", shortcut: new KeyGesture(Key.C, WithShortcutModifier: true), onClick: () => last.Value = "Copied.");
                            MenuSeparator();
                            MenuItem("Rate", submenu: () =>
                            {
                                for (var stars = 1; stars <= 5; stars++)
                                {
                                    var count = stars;
                                    MenuItem(new string('★', count), isChecked: Bind(() => rating.Value == count), onClick: () => rating.Value = count);
                                }
                            });
                        },
                        content: () => Label(UsesCtrl() ? $"{AreaText} here" : $"{AreaText} or Control-click here", style: LabelStyle.Secondary,
                            horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center));
                    Note(() => $"{last.Value} {(rating.Value == 0 ? "Not rated." : $"Rated {rating.Value} of 5.")}".TrimStart());
                });
            });
            Example("The app's menu bar", () =>
            {
                StackPanel(spacing: 10, content: () =>
                {
                    // The gallery's own menu bar, placed here: on Windows its titles open its menus; where the menu bar
                    // is one button beside the window's (Linux) or the system's, along the top of the screen (macOS), it
                    // is hidden and takes no room.
                    AppMenuBar();
                    Note(MenusInWindow() switch
                    {
                        WindowMenuStyle.Titles => "The gallery's menu bar, placed here by the app. Its window draws none of its own, since its title bar is the app's: " +
                            "an app puts the menu bar where it wants it, or leaves it out and its commands' shortcuts still work.",
                        WindowMenuStyle.Button => "Here the app's menus are one button in the title bar, beside the window's own: the app declares the same menu bar " +
                            "everywhere, and the bar placed here is hidden. On Windows it shows here, as a row of titles.",
                        _ => "Where the app's menu bar is the system's, along the top of the screen (on a Mac), the bar placed here is hidden. " +
                            "On Windows it shows here, its titles opening the gallery's menus; on Linux the menus are one button in the title bar.",
                    });
                });
            });
            Keyboard(
                ("Space, Enter or Down", "On a menu button, opens its menu on its first item."),
                ("Up, Down, Home, End", "Move through the menu, passing separators and disabled items by."),
                ("Right, Left", "Open a submenu, and go back from it."),
                ("A letter", "Goes to the next item starting with it."),
                ("Enter or Space", "Runs the item: the menu closes, the keyboard goes back where it was, then the item runs."),
                ("Shift+F10 or the Menu key", "Opens the context menu of what has the keyboard, under it."),
                MenusInWindow() == WindowMenuStyle.Button
                    ? ("F10", "Opens the app's main menu, in the title bar.")
                    : ("Alt or F10 (Windows)", "Moves the keyboard to the app's menu bar; Alt and a title's underlined letter opens its menu."));
            ScreenReader("A menu button reads as a menu button; the menu reads as a menu of menu items, " +
                "ticked ones as ticked, with their shortcuts. VoiceOver's Show Menu opens an element's context menu.",
                windows: "A menu button reads as a button that is collapsed or expanded; the menu reads as a menu of menu " +
                    "items, checked ones as checked, with their shortcuts. Shift+F10 opens the focused element's " +
                    "context menu, and so do tools that ask for it through UI Automation.",
                linux: "A menu button reads as a button that opens a menu; the menu reads as a menu of menu items, ticked " +
                    "ones as check menu items, checked. Shift+F10 or the Menu key opens the focused element's context " +
                    "menu, and so does the show-menu action tools call through AT-SPI.");
        });

    /// <summary>How the app's menu bar shows in its windows on the system the gallery runs on.</summary>
    private static WindowMenuStyle MenusInWindow() => UseWindow().Application?.Platform?.MenusInWindows ?? WindowMenuStyle.None;
}
