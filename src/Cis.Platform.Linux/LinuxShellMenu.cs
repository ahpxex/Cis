using Cis.Graphics;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// A menu the desktop shows for the app, kept in memory and exported over D-Bus as <c>com.canonical.dbusmenu</c>
/// (<see cref="DBusMenuExport"/>): a status item's (<see cref="IStatusItem.Menu"/>), which the panel's tray draws, and
/// the commands on the app's icon in the dock (<see cref="IAppTile.Menu"/>), the Unity launcher API's quicklist. A menu
/// and its submenus are one <see cref="LinuxShellMenuTree"/>: each entry has an id in it, which the desktop names to
/// read and choose it.
/// </summary>
internal sealed class LinuxShellMenu : INativeMenu
{
    private readonly List<LinuxShellMenuItem> _items = [];

    internal LinuxShellMenu(LinuxShellMenuTree tree) => Tree = tree;

    /// <summary>The tree the menu belongs to: the root menu's, which its submenus share.</summary>
    internal LinuxShellMenuTree Tree { get; }

    public int Count => _items.Count;

    /// <summary>The entries, in order, hidden ones included.</summary>
    public IReadOnlyList<LinuxShellMenuItem> Items => _items;

    public INativeMenuItem this[int index] => _items[index];

    public INativeMenuItem Insert(int index, NativeMenuItemKind kind, Action? chosen = null)
    {
        Tree.Dispatcher.VerifyAccess();
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, _items.Count);
        if (kind is NativeMenuItemKind.EditMenu or NativeMenuItemKind.WindowMenu)
            throw new ArgumentException($"The platform's {kind} goes only among the menu bar's menus.", nameof(kind));
        var item = new LinuxShellMenuItem(this, kind, chosen);
        _items.Insert(index, item);
        Tree.Add(item);
        Tree.Changed();
        return item;
    }

    public void RemoveAt(int index)
    {
        Tree.Dispatcher.VerifyAccess();
        var item = _items[index];
        _items.RemoveAt(index);
        Tree.Remove(item);
        Tree.Changed();
    }

    public void Move(int from, int to)
    {
        Tree.Dispatcher.VerifyAccess();
        ArgumentOutOfRangeException.ThrowIfNegative(from);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(from, _items.Count);
        ArgumentOutOfRangeException.ThrowIfNegative(to);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(to, _items.Count);
        var item = _items[from];
        _items.RemoveAt(from);
        _items.Insert(to, item);
        Tree.Changed();
    }

    /// <summary>Whether the menu shows anything: an entry that is visible and not a separator.</summary>
    internal bool HasVisibleEntries
    {
        get
        {
            foreach (var item in _items)
            {
                if (item.IsVisible && item.Kind != NativeMenuItemKind.Separator) return true;
            }
            return false;
        }
    }
}

/// <summary>An entry of a <see cref="LinuxShellMenu"/>.</summary>
internal sealed class LinuxShellMenuItem : INativeMenuItem
{
    private readonly LinuxShellMenu _menu;
    private readonly Action? _chosen;
    private string _text = "";
    private string _subtitle = "";
    private string _toolTip = "";
    private Bitmap? _icon;
    private byte[]? _iconData;
    private bool _iconDataIsLight;
    private bool _isEnabled = true;
    private bool _isVisible = true;
    private bool _isChecked;
    private MenuShortcut? _shortcut;

    internal LinuxShellMenuItem(LinuxShellMenu menu, NativeMenuItemKind kind, Action? chosen)
    {
        _menu = menu;
        Kind = kind;
        _chosen = kind == NativeMenuItemKind.Command ? chosen : null;
        Id = menu.Tree.NextId();
        if (kind == NativeMenuItemKind.Submenu) Submenu = new LinuxShellMenu(menu.Tree);
    }

    /// <summary>The entry's id in its tree (never 0, the root's), which the desktop names it by.</summary>
    internal int Id { get; }

    public NativeMenuItemKind Kind { get; }

    public string Text
    {
        get => _text;
        set => Set(ref _text, value ?? "");
    }

    /// <summary>Kept, but dbusmenu has no second line.</summary>
    public string Subtitle
    {
        get => _subtitle;
        set
        {
            _menu.Tree.Dispatcher.VerifyAccess();
            _subtitle = value ?? "";
        }
    }

    public Bitmap? Icon
    {
        get => _icon;
        set
        {
            _iconData = null;
            Set(ref _icon, value);
        }
    }

    /// <summary>
    /// The icon as dbusmenu's <c>icon-data</c>: a PNG, its coverage in white where the tree's menus are drawn dark
    /// (<see cref="LinuxShellMenuTree.IconsAreLight"/>) and black otherwise, as the desktop draws it as it is. Null for none.
    /// </summary>
    internal byte[]? IconData()
    {
        if (_icon is not { Width: > 0, Height: > 0 } icon) return null;
        var light = _menu.Tree.IconsAreLight;
        if (_iconData is { } made && _iconDataIsLight == light) return made;
        // Straight alpha, as a PNG has it.
        var pixels = new byte[icon.Pixels.Length];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (light) pixels[i] = pixels[i + 1] = pixels[i + 2] = 255;
            pixels[i + 3] = icon.Pixels[i + 3];
        }
        _iconDataIsLight = light;
        return _iconData = PngEncoder.Encode(icon.Width, icon.Height, pixels);
    }

    /// <summary>Kept, but dbusmenu has no tooltips.</summary>
    public string ToolTip
    {
        get => _toolTip;
        set
        {
            _menu.Tree.Dispatcher.VerifyAccess();
            _toolTip = value ?? "";
        }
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

    public bool IsChecked
    {
        get => _isChecked;
        set => Set(ref _isChecked, value);
    }

    /// <summary>
    /// Kept, but not shown: a tray's or a dock's menu doesn't take the app's keys, which work in its windows (as on
    /// Windows, whose shell menus have none).
    /// </summary>
    public MenuShortcut? Shortcut
    {
        get => _shortcut;
        set
        {
            _menu.Tree.Dispatcher.VerifyAccess();
            _shortcut = value;
        }
    }

    public INativeMenu? Submenu { get; }

    /// <summary>The submenu, for a <see cref="NativeMenuItemKind.Submenu"/>.</summary>
    internal LinuxShellMenu? Children => (LinuxShellMenu?)Submenu;

    /// <summary>Chooses the command, as the desktop's menu does: on the UI thread, once the menu has closed.</summary>
    internal void Choose() => _chosen?.Invoke();

    private void Set<T>(ref T field, T value)
    {
        _menu.Tree.Dispatcher.VerifyAccess();
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        _menu.Tree.Changed();
    }
}

/// <summary>
/// A root <see cref="LinuxShellMenu"/> and its submenus: the ids of their entries, and the changes to them, told
/// together once the UI thread is done with the work at hand (<see cref="LayoutChanged"/>), with the layout's revision.
/// </summary>
internal sealed class LinuxShellMenuTree
{
    private readonly Dictionary<int, LinuxShellMenuItem> _items = [];
    private int _lastId;
    private bool _changePosted;
    private bool _iconsAreLight;

    internal LinuxShellMenuTree(Dispatcher dispatcher)
    {
        Dispatcher = dispatcher;
        Root = new LinuxShellMenu(this);
    }

    internal Dispatcher Dispatcher { get; }

    /// <summary>The menu itself (the entry with id 0).</summary>
    internal LinuxShellMenu Root { get; }

    /// <summary>The layout's revision: one more after each change told.</summary>
    internal uint Revision { get; private set; } = 1;

    /// <summary>
    /// Whether the menus are drawn dark, so their icons are light: as the user's appearance is, which the desktops' menus
    /// follow. Changed, the desktop reads the layout again.
    /// </summary>
    internal bool IconsAreLight
    {
        get => _iconsAreLight;
        set
        {
            if (_iconsAreLight == value) return;
            _iconsAreLight = value;
            Changed();
        }
    }

    /// <summary>Raised on the UI thread after the entries changed (once for the changes made together), the revision moved on.</summary>
    internal event Action? LayoutChanged;

    /// <summary>The entry with <paramref name="id"/>, in the tree now; null if none is.</summary>
    internal LinuxShellMenuItem? Find(int id) => _items.GetValueOrDefault(id);

    internal int NextId() => ++_lastId;

    internal void Add(LinuxShellMenuItem item) => _items[item.Id] = item;

    internal void Remove(LinuxShellMenuItem item)
    {
        _items.Remove(item.Id);
        if (item.Children is { } submenu)
        {
            foreach (var child in submenu.Items) Remove(child);
        }
    }

    internal void Changed()
    {
        if (_changePosted) return;
        _changePosted = true;
        Dispatcher.Post(() =>
        {
            _changePosted = false;
            Revision++;
            LayoutChanged?.Invoke();
        });
    }
}
