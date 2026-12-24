using Cis.Graphics;

namespace Cis.Platform;

/// <summary>What an entry of a <see cref="INativeMenu"/> is.</summary>
public enum NativeMenuItemKind : byte
{
    /// <summary>A command: chosen, it calls the handler it was inserted with.</summary>
    Command,

    /// <summary>A line between groups of entries.</summary>
    Separator,

    /// <summary>An entry that opens a menu of its own (<see cref="INativeMenuItem.Submenu"/>): a menu of the menu bar, or a submenu.</summary>
    Submenu,

    /// <summary>
    /// The platform's own Edit menu, with the editing commands of whatever has focus (undo, cut, copy, paste, select
    /// all) and what the system adds to it (dictation, emoji): only among <see cref="INativeMenuBar.Menus"/>, where it
    /// takes the place given rather than the platform's default one. Its text is the platform's.
    /// </summary>
    EditMenu,

    /// <summary>
    /// The platform's own Window menu, with its commands for the window in front (minimize, zoom, close) and the list of
    /// the app's windows: only among <see cref="INativeMenuBar.Menus"/>, where it takes the place given rather than the
    /// platform's default one. Its text is the platform's.
    /// </summary>
    WindowMenu,
}

/// <summary>
/// The keys that choose a <see cref="INativeMenuItem"/> wherever the app is in front, which the system shows after the
/// item's text.
/// </summary>
/// <param name="Key">The key, by what it means in the active layout.</param>
/// <param name="Modifiers">
/// The modifiers held with it, resolved for the platform (Command, <see cref="KeyModifiers.Meta"/>, on a Mac): a
/// shortcut is chosen only with exactly these held.
/// </param>
public readonly record struct MenuShortcut(Key Key, KeyModifiers Modifiers);

/// <summary>
/// A menu the system draws and runs: one of the menu bar's (<see cref="INativeMenuBar"/>), a submenu, the menu of the
/// app's icon where the system shows it (<see cref="IAppTile.Menu"/>), or a status item's
/// (<see cref="IStatusItem.Menu"/>). The app keeps its entries up to date one change at a time, so a menu open on screen
/// changes as the app's state does. Called on the UI thread.
/// </summary>
/// <remarks>
/// What an entry shows and does is set on the <see cref="INativeMenuItem"/> returned when it is inserted; the menu
/// only holds them in order. A menu belongs to the item or the service it came from and goes with it.
/// </remarks>
public interface INativeMenu
{
    /// <summary>How many entries the menu has, hidden ones included.</summary>
    int Count { get; }

    /// <summary>The entry at <paramref name="index"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">There is none there.</exception>
    INativeMenuItem this[int index] { get; }

    /// <summary>
    /// Inserts an entry of <paramref name="kind"/> at <paramref name="index"/>, enabled, shown, without text: the app
    /// sets the rest on what it returns.
    /// </summary>
    /// <param name="chosen">
    /// What choosing a <see cref="NativeMenuItemKind.Command"/> calls, on the UI thread, once the menu has closed; null
    /// for the other kinds. What it throws is the app's failure, as from any other callback.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">The index is outside 0 to <see cref="Count"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="kind"/> is the platform's own Edit or Window menu outside the menu bar's menus, or a second one.
    /// </exception>
    INativeMenuItem Insert(int index, NativeMenuItemKind kind, Action? chosen = null);

    /// <summary>Removes the entry at <paramref name="index"/>; a submenu goes with it.</summary>
    /// <exception cref="ArgumentOutOfRangeException">There is none there.</exception>
    void RemoveAt(int index);

    /// <summary>Moves the entry at <paramref name="from"/> to <paramref name="to"/> (an index after the move), as it is.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Either index is outside the menu.</exception>
    void Move(int from, int to);
}

/// <summary>An entry of a <see cref="INativeMenu"/>: what it shows, and whether it can be chosen. Called on the UI thread.</summary>
public interface INativeMenuItem
{
    NativeMenuItemKind Kind { get; }

    /// <summary>
    /// What the entry says: a command's or a submenu's name (the menu bar shows a menu by it). Ignored for a separator
    /// and for the platform's own menus.
    /// </summary>
    string Text { get; set; }

    /// <summary>
    /// A second line under a command's or a submenu's text, smaller, saying more about it; empty for none. Shown on
    /// macOS 14.4 and later and in the menus the app draws; a menu of Windows' or a Linux desktop's own has no place for
    /// one and leaves it out, so an entry must be clear by its text alone.
    /// </summary>
    string Subtitle { get; set; }

    /// <summary>
    /// A square picture before a command's or a submenu's text, shown 16 points on a side whatever its pixels are; null
    /// for none. Drawn as a template: only its coverage counts (its alpha), in the color the menu draws its text in. 32
    /// pixels on a side are sharp on a screen of twice the density. A check shows with it on macOS and in its place
    /// elsewhere. The menu of the app's icon on Windows (the jump list) shows none.
    /// </summary>
    Bitmap? Icon { get; set; }

    /// <summary>
    /// A few words on what the entry does, shown beside it once the pointer has rested on it; empty for none. Shown on
    /// macOS, in the menus the app draws, and in the menu of the app's icon on Windows; Windows' other menus and the Linux
    /// desktops' show none.
    /// </summary>
    string ToolTip { get; set; }

    /// <summary>Whether the entry can be chosen; a disabled one shows dimmed, and its shortcut does nothing.</summary>
    bool IsEnabled { get; set; }

    /// <summary>Whether the entry is in the menu as it shows: a hidden one takes no room, and its shortcut does nothing.</summary>
    bool IsVisible { get; set; }

    /// <summary>Whether a command shows a check before its text, for a setting that is on. Choosing it doesn't change it.</summary>
    bool IsChecked { get; set; }

    /// <summary>
    /// The keys that choose a command wherever the app is in front, shown after its text; null for none. The app's
    /// focused element gets the keys first, and the menu only those it leaves (as on macOS, where a window's views see a
    /// key equivalent before the menu bar does).
    /// </summary>
    MenuShortcut? Shortcut { get; set; }

    /// <summary>The menu a <see cref="NativeMenuItemKind.Submenu"/> opens; null for the other kinds.</summary>
    INativeMenu? Submenu { get; }
}

/// <summary>
/// The menus along the top of the screen that the system shows for the app in front: on macOS, the application menu
/// (the app's name: About, Hide, Quit), then the app's own menus among the platform's Edit and Window menus.
/// </summary>
/// <remarks>
/// <para>
/// Until the app adds menus there, the bar has the platform's own: on macOS, the application menu, Edit and Window.
/// The app's menus are <see cref="NativeMenuItemKind.Submenu"/> entries of <see cref="Menus"/>; the platform's Edit and
/// Window menus are entries of their own kinds there, so the app says where they go (Edit after File, Window before
/// Help). One the app hasn't placed goes where the platform's convention puts it: on macOS, Edit after the app's first
/// menu (where File is, by convention), Window after the app's last.
/// </para>
/// <para>Called on the UI thread. What the app put there is taken out when the platform stops.</para>
/// </remarks>
public interface INativeMenuBar
{
    /// <summary>The menus of the bar after the application menu, in order: each entry a menu (<see cref="NativeMenuItemKind.Submenu"/>) or one of the platform's.</summary>
    INativeMenu Menus { get; }

    /// <summary>
    /// The app's own commands in the application menu, after the platform's About item and before its Hide and Quit
    /// items: Settings, by convention (<c>Settings…</c>, with the shortcut modifier and a comma).
    /// </summary>
    INativeMenu ApplicationItems { get; }
}
