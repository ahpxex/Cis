using Cis.Graphics;
using Cis.Threading;

namespace Cis.Platform.Windows;

/// <summary>
/// A menu the shell shows for the app, kept in memory: its commands on its taskbar button (<see cref="IAppTile.Menu"/>),
/// which the jump list is written from (<see cref="WinAppTile"/>) after each change, and a notification icon's
/// (<see cref="IStatusItem.Menu"/>), made into a popup menu as it opens (<see cref="WinStatusMenu"/>). Each entry has
/// an id of its own for the process's run, which a jump list entry names to choose it.
/// </summary>
internal sealed class WinShellMenu : INativeMenu
{
    private readonly Dispatcher _dispatcher;
    private readonly Action _changed;
    private readonly List<WinShellMenuItem> _items = [];

    internal WinShellMenu(Dispatcher dispatcher, Action changed)
    {
        _dispatcher = dispatcher;
        _changed = changed;
    }

    public int Count => _items.Count;

    /// <summary>The entries, in order, hidden ones included.</summary>
    public IReadOnlyList<WinShellMenuItem> Items => _items;

    public INativeMenuItem this[int index] => _items[index];

    public INativeMenuItem Insert(int index, NativeMenuItemKind kind, Action? chosen = null)
    {
        _dispatcher.VerifyAccess();
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, _items.Count);
        if (kind is NativeMenuItemKind.EditMenu or NativeMenuItemKind.WindowMenu)
            throw new ArgumentException($"The platform's {kind} goes only among the menu bar's menus.", nameof(kind));
        var item = new WinShellMenuItem(this, kind, chosen);
        _items.Insert(index, item);
        Changed();
        return item;
    }

    public void RemoveAt(int index)
    {
        _dispatcher.VerifyAccess();
        _items.RemoveAt(index);
        Changed();
    }

    public void Move(int from, int to)
    {
        _dispatcher.VerifyAccess();
        ArgumentOutOfRangeException.ThrowIfNegative(from);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(from, _items.Count);
        ArgumentOutOfRangeException.ThrowIfNegative(to);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(to, _items.Count);
        var item = _items[from];
        _items.RemoveAt(from);
        _items.Insert(to, item);
        Changed();
    }

    internal Dispatcher Dispatcher => _dispatcher;

    internal void Changed() => _changed();

    /// <summary>The command with <paramref name="id"/> in this menu or its submenus, shown and enabled, as the shell shows them; null if none is.</summary>
    internal WinShellMenuItem? Find(int id)
    {
        foreach (var item in _items)
        {
            // As the jump list shows them: neither hidden entries nor disabled ones, nor a disabled submenu's.
            if (!item.IsVisible || !item.IsEnabled) continue;
            if (item.Kind == NativeMenuItemKind.Command && item.Id == id) return item;
            if (item.Submenu is WinShellMenu submenu && submenu.Find(id) is { } found) return found;
        }
        return null;
    }
}

/// <summary>An entry of a <see cref="WinShellMenu"/>.</summary>
internal sealed class WinShellMenuItem : INativeMenuItem
{
    private static int s_lastId;
    private readonly WinShellMenu _menu;
    private readonly Action? _chosen;
    private string _text = "";
    private string _subtitle = "";
    private string _toolTip = "";
    private Bitmap? _icon;
    private bool _isEnabled = true;
    private bool _isVisible = true;
    private bool _isChecked;
    private MenuShortcut? _shortcut;

    internal WinShellMenuItem(WinShellMenu menu, NativeMenuItemKind kind, Action? chosen)
    {
        _menu = menu;
        Kind = kind;
        _chosen = chosen;
        Id = Interlocked.Increment(ref s_lastId);
        if (kind == NativeMenuItemKind.Submenu) Submenu = new WinShellMenu(menu.Dispatcher, menu.Changed);
    }

    /// <summary>The entry's id for the process's run, which the jump list's entry for it names.</summary>
    internal int Id { get; }

    public NativeMenuItemKind Kind { get; }

    public string Text
    {
        get => _text;
        set => Set(ref _text, value ?? "");
    }

    /// <summary>Kept, but the shell's menus have no place for a second line.</summary>
    public string Subtitle
    {
        get => _subtitle;
        set
        {
            _menu.Dispatcher.VerifyAccess();
            _subtitle = value ?? "";
        }
    }

    /// <summary>Shown by a notification icon's menu; a jump list's entries take theirs from a file, the app's executable.</summary>
    public Bitmap? Icon
    {
        get => _icon;
        set
        {
            _menu.Dispatcher.VerifyAccess();
            _icon = value;
        }
    }

    /// <summary>Shown by the jump list for its tasks; a popup menu of the system shows none.</summary>
    public string ToolTip
    {
        get => _toolTip;
        set => Set(ref _toolTip, value ?? "");
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set => Set(ref _isEnabled, value);
    }

    public bool IsVisible
    {
        get => _isVisible;
        set => Set(ref _isVisible, value);
    }

    /// <summary>Shown by a notification icon's menu; a jump list shows no checks.</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            _menu.Dispatcher.VerifyAccess();
            _isChecked = value;
        }
    }

    /// <summary>Kept, but the shell's menus have no shortcuts: the app's keys work in its windows.</summary>
    public MenuShortcut? Shortcut
    {
        get => _shortcut;
        set
        {
            _menu.Dispatcher.VerifyAccess();
            _shortcut = value;
        }
    }

    public INativeMenu? Submenu { get; }

    /// <summary>Chooses the command, as its entry in the shell's menu does.</summary>
    internal void Choose() => _chosen?.Invoke();

    private void Set<T>(ref T field, T value)
    {
        _menu.Dispatcher.VerifyAccess();
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        _menu.Changed();
    }
}
