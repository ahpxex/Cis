using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// Keeps a menu the system draws (<see cref="INativeMenu"/>) in step with a <see cref="Menu"/> of elements built from
/// a block: each <see cref="MenuItem"/>, <see cref="MenuSeparator"/> and menu bar entry (<see cref="StandardMenuEntry"/>,
/// <see cref="ApplicationMenuEntry"/>) has an entry there, set from its properties and changed as each one changes,
/// so the app writes its menu bar as it writes a context menu, with the same functions, signals and <c>Show</c> and
/// <c>For</c> blocks. Other elements in the menu have none.
/// </summary>
/// <remarks>
/// A submenu is made once, when its item comes (not each time it opens, as in a window), so its commands' shortcuts
/// work before it was ever opened; the mirror disposes it with the item, or when the item's submenu changes.
/// </remarks>
internal sealed class NativeMenuMirror : IDisposable
{
    private readonly Menu _menu;
    private readonly INativeMenu _native;
    private readonly KeyBindingStyle _keys;
    // The menu bar's: where its application menu entry puts its commands; null for any other menu.
    private readonly INativeMenu? _applicationItems;
    // One per entry of the menu, in the same order.
    private readonly List<Entry> _entries = [];
    private bool _disposed;

    /// <summary>The size the system's menus show an icon at, in points, and the pixels it is drawn at: twice as many.</summary>
    private const int IconPoints = 16;

    private const int IconPixels = 32;

    /// <param name="applicationItems">For the menu bar's menu, the application menu's commands, where its <c>ApplicationMenu</c> entry goes.</param>
    public NativeMenuMirror(Menu menu, INativeMenu native, KeyBindingStyle keys, INativeMenu? applicationItems = null)
    {
        _menu = menu;
        _native = native;
        _keys = keys;
        _applicationItems = applicationItems;
        if (menu.Mirror is not null) throw new InvalidOperationException("The menu is shown by the system already.");
        menu.Mirror = this;
        var entries = menu.Entries;
        for (var i = 0; i < entries.ChildCount; i++) OnEntryAdded(i, entries.GetChild(i));
    }

    private bool IsMenuBar => _applicationItems is not null;

    private sealed class Entry(Element element)
    {
        public Element Element { get; } = element;

        // Its entry in the native menu; null for an element that has none there, or one that has its items elsewhere.
        public INativeMenuItem? Native { get; set; }

        // For an item with a submenu: the factory the submenu was made with, the menu made, and its mirror.
        public Func<Menu>? Maker { get; set; }

        public Menu? Submenu { get; set; }

        public NativeMenuMirror? SubmenuMirror { get; set; }

        // The icon its native entry shows, drawn once for as long as it stays the same.
        public VectorIcon? Icon { get; set; }
    }

    /// <summary>An entry came at <paramref name="index"/> among the menu's.</summary>
    public void OnEntryAdded(int index, Element element)
    {
        if (_disposed) return;
        var entry = new Entry(element);
        _entries.Insert(index, entry);
        Mirror(entry, NativeIndex(index));
    }

    /// <summary>The entry at <paramref name="index"/> went.</summary>
    public void OnEntryRemoved(int index)
    {
        if (_disposed) return;
        var entry = _entries[index];
        Unmirror(entry, NativeIndex(index));
        _entries.RemoveAt(index);
    }

    /// <summary>Something an entry shows changed: sets it on its native entry, or makes that again where its kind changed.</summary>
    public void OnEntryChanged(Element element)
    {
        if (_disposed) return;
        var index = _entries.FindIndex(e => e.Element == element);
        if (index < 0) return;
        var entry = _entries[index];
        if (element is MenuItem item && (item.Submenu != entry.Maker || KindOf(item) != entry.Native?.Kind))
        {
            // A command became a submenu or the other way round, or its submenu is made another way: made again.
            var at = NativeIndex(index);
            Unmirror(entry, at);
            Mirror(entry, at);
            return;
        }
        Update(entry);
    }

    /// <summary>Where the native entry of the entry at <paramref name="index"/> goes: after those of the entries before it.</summary>
    private int NativeIndex(int index)
    {
        var at = 0;
        for (var i = 0; i < index; i++)
        {
            if (_entries[i].Native is not null) at++;
        }
        return at;
    }

    private static NativeMenuItemKind KindOf(MenuItem item) => item.HasSubmenu ? NativeMenuItemKind.Submenu : NativeMenuItemKind.Command;

    private void Mirror(Entry entry, int at)
    {
        switch (entry.Element)
        {
            case MenuItem item:
                if (IsMenuBar && !item.HasSubmenu)
                {
                    throw new InvalidOperationException(
                        $"The menu bar's entries are menus, but \"{item.Text}\" is a command: give its MenuItem a submenu: block with the commands.");
                }
                entry.Native = _native.Insert(at, KindOf(item), item.HasSubmenu ? null : item.ChooseFromSystemMenu);
                if (item.HasSubmenu)
                {
                    entry.Maker = item.Submenu;
                    entry.Submenu = item.MakeSubmenu();
                    if (entry.Submenu is { } submenu) entry.SubmenuMirror = new NativeMenuMirror(submenu, entry.Native.Submenu!, _keys);
                }
                break;
            case MenuSeparator:
                entry.Native = _native.Insert(at, NativeMenuItemKind.Separator);
                break;
            case StandardMenuEntry standard:
                if (!IsMenuBar) throw new InvalidOperationException($"The platform's {standard.Menu} menu goes only in the menu bar (Application.MenuBar).");
                entry.Native = _native.Insert(at, standard.Menu == StandardMenu.Edit ? NativeMenuItemKind.EditMenu : NativeMenuItemKind.WindowMenu);
                break;
            case ApplicationMenuEntry application:
                if (_applicationItems is not { } items) throw new InvalidOperationException("ApplicationMenu goes only in the menu bar (Application.MenuBar).");
                if (_entries.Exists(e => e != entry && e.Element is ApplicationMenuEntry))
                {
                    throw new InvalidOperationException("The menu bar has one ApplicationMenu: put all its commands in it.");
                }
                entry.SubmenuMirror = new NativeMenuMirror(application.Items, items, _keys);
                break;
        }
        Update(entry);
    }

    private void Unmirror(Entry entry, int at)
    {
        entry.SubmenuMirror?.Dispose();
        entry.SubmenuMirror = null;
        // The mirror made the submenu, so it disposes it (an element the app put in the menu is the app's to dispose).
        entry.Submenu?.Dispose();
        entry.Submenu = null;
        entry.Maker = null;
        if (entry.Native is not null) _native.RemoveAt(at);
        entry.Native = null;
        entry.Icon = null;
    }

    private void Update(Entry entry)
    {
        if (entry.Native is not { } native) return;
        native.IsVisible = entry.Element.IsVisible;
        if (entry.Element is not MenuItem item) return;
        native.Text = item.Text;
        native.Subtitle = item.Subtitle;
        native.ToolTip = item.ToolTip ?? "";
        if (!ReferenceEquals(entry.Icon, item.Icon))
        {
            entry.Icon = item.Icon;
            // The windows' own menus draw the icon itself; the system's take its pixels.
            if (native is MenuBarModel.Item own) own.VectorIcon = item.Icon;
            else native.Icon = item.Icon is { } icon ? IconBitmaps.Render(icon, IconPixels, IconPixels / (float)IconPoints) : null;
        }
        native.IsEnabled = item.IsEnabled;
        native.IsChecked = item.IsChecked;
        native.Shortcut = item.Shortcut is { } gesture ? new MenuShortcut(gesture.Key, gesture.ModifiersFor(_keys)) : null;
    }

    /// <summary>Stops mirroring: takes the menu's entries out of the native menu, and disposes the submenus it made.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        for (var i = _entries.Count - 1; i >= 0; i--) Unmirror(_entries[i], NativeIndex(i));
        _entries.Clear();
        _disposed = true;
        if (_menu.Mirror == this) _menu.Mirror = null;
    }
}

/// <summary>The platform's own menus the app places in its menu bar (<c>EditMenu()</c>, <c>WindowMenu()</c>).</summary>
public enum StandardMenu : byte
{
    /// <summary>Edit: the editing commands of whatever has focus (undo, cut, copy, paste, select all), and what the system adds (dictation, emoji).</summary>
    Edit,

    /// <summary>Window: minimize, zoom and close the window in front, and the list of the app's windows.</summary>
    Window,
}

/// <summary>
/// Where the platform's own Edit or Window menu goes in the app's menu bar: an entry of the bar's menu with nothing
/// of its own to show, which <see cref="Application.MenuBar"/> turns into the platform's menu.
/// </summary>
public sealed class StandardMenuEntry : Element
{
    public StandardMenuEntry(StandardMenu menu)
    {
        Menu = menu;
    }

    public StandardMenu Menu { get; }

    protected override Size MeasureOverride(Size available) => default;

    private protected override void OnShownChanged()
    {
        for (var e = Parent; e is not null; e = e.Parent)
        {
            if (e is Menu menu)
            {
                menu.OnEntryChanged(this);
                return;
            }
        }
    }
}

/// <summary>
/// The app's commands in the application menu of its menu bar (on macOS, the menu with the app's name: Settings, by
/// convention), which <see cref="Application.MenuBar"/> puts after the platform's About item and before its Hide and
/// Quit items. Its <see cref="Items"/> are built from a block, as a menu's are.
/// </summary>
public sealed class ApplicationMenuEntry : Element
{
    public ApplicationMenuEntry()
    {
        Items = new Menu();
        AddChild(Items);
    }

    /// <summary>The commands, as a menu of their own (never shown in a window).</summary>
    public Menu Items { get; }

    protected override Size MeasureOverride(Size available) => default;
}
