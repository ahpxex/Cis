using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// An entry of a menu the app keeps in AppKit (<see cref="INativeMenuItem"/>): an <c>NSMenuItem</c> held by the item,
/// whose action is the application delegate's <c>cisMenuItemChosen:</c>, which finds the item by its handle
/// (<see cref="MacPlatform.MenuItemFor"/>). Its menus don't enable their items themselves (<c>autoenablesItems</c> is
/// off), so what the app sets is what shows, and the delegate validates by it too (<c>validateMenuItem:</c>).
/// </summary>
internal sealed class MacMenuItem : INativeMenuItem
{
    private readonly MacPlatform _platform;
    private readonly Action? _chosen;
    // Whether the item's NSMenuItem is the platform's own (the Edit or Window menu's), which it doesn't release.
    private readonly bool _shared;
    private string _text = "";
    private string _subtitle = "";
    private string _toolTip = "";
    private Bitmap? _icon;
    private bool _isEnabled = true;
    private bool _isVisible = true;
    private bool _isChecked;
    private MenuShortcut? _shortcut;

    /// <summary>How large the menus show an icon, in points on a side.</summary>
    private const double IconPoints = 16;

    private MacMenuItem(MacPlatform platform, NativeMenuItemKind kind, nint handle, Action? chosen, bool shared)
    {
        _platform = platform;
        Kind = kind;
        Handle = handle;
        _chosen = chosen;
        _shared = shared;
    }

    /// <summary>The <c>NSMenuItem</c> (+1 reference, unless it is the platform's own).</summary>
    public nint Handle { get; private set; }

    public NativeMenuItemKind Kind { get; }

    /// <summary>A new entry of <paramref name="kind"/> (not one of the platform's own menus).</summary>
    public static MacMenuItem Create(MacPlatform platform, NativeMenuItemKind kind, Action? chosen)
    {
        using var pool = AutoreleasePool.Push();
        nint handle;
        if (kind == NativeMenuItemKind.Separator)
        {
            handle = ObjCRuntime.objc_retain(Msg.Send(ObjCRuntime.GetClass("NSMenuItem"), Sel.Get("separatorItem")));
        }
        else
        {
            handle = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSMenuItem"), Sel.Get("alloc")), Sel.Get("initWithTitle:action:keyEquivalent:"),
                NSString.Create(""), kind == NativeMenuItemKind.Command ? Sel.Get("cisMenuItemChosen:") : 0, NSString.Create(""));
            if (kind == NativeMenuItemKind.Command) Msg.SendVoid(handle, Sel.Get("setTarget:"), platform.DelegateHandle);
        }
        var item = new MacMenuItem(platform, kind, handle, chosen, shared: false);
        if (kind == NativeMenuItemKind.Submenu)
        {
            var menu = MacMenu.NewNSMenu("");
            Msg.SendVoid(handle, Sel.Get("setSubmenu:"), menu);
            item.Submenu = new MacMenu(platform, menu, owned: true);
        }
        if (kind == NativeMenuItemKind.Command) platform.RegisterMenuItem(item);
        return item;
    }

    /// <summary>An entry standing for one of the platform's own menus, whose <c>NSMenuItem</c> it is.</summary>
    public static MacMenuItem ForPlatformMenu(MacPlatform platform, NativeMenuItemKind kind, nint handle) =>
        new(platform, kind, handle, null, shared: true);

    public string Text
    {
        get => _text;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _platform.Dispatcher.VerifyAccess();
            if (_text == value) return;
            _text = value;
            if (!HasText) return;
            using var pool = AutoreleasePool.Push();
            Msg.SendVoid(Handle, Sel.Get("setTitle:"), NSString.Create(value));
            // The menu bar shows a menu by its submenu's title.
            if (Submenu is { } submenu) Msg.SendVoid(submenu.Handle, Sel.Get("setTitle:"), NSString.Create(value));
        }
    }

    /// <remarks>AppKit has a place for it from macOS 14.4 on (<c>-[NSMenuItem setSubtitle:]</c>); before, it doesn't show.</remarks>
    public string Subtitle
    {
        get => _subtitle;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _platform.Dispatcher.VerifyAccess();
            if (_subtitle == value) return;
            _subtitle = value;
            if (!HasText || !Msg.SendBool(Handle, Sel.Get("respondsToSelector:"), Sel.Get("setSubtitle:"))) return;
            using var pool = AutoreleasePool.Push();
            Msg.SendVoid(Handle, Sel.Get("setSubtitle:"), value.Length > 0 ? NSString.Create(value) : 0);
        }
    }

    public Bitmap? Icon
    {
        get => _icon;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            if (ReferenceEquals(_icon, value)) return;
            _icon = value;
            if (!HasText) return;
            using var pool = AutoreleasePool.Push();
            nint image = 0;
            if (value is not null)
            {
                image = Images.CreateNSImage(value, value.Width / IconPoints);
                Msg.SendVoid(image, Sel.Get("setTemplate:"), true);
            }
            Msg.SendVoid(Handle, Sel.Get("setImage:"), image);
            if (image != 0) ObjCRuntime.objc_release(image);
        }
    }

    public string ToolTip
    {
        get => _toolTip;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _platform.Dispatcher.VerifyAccess();
            if (_toolTip == value) return;
            _toolTip = value;
            if (!HasText) return;
            using var pool = AutoreleasePool.Push();
            Msg.SendVoid(Handle, Sel.Get("setToolTip:"), value.Length > 0 ? NSString.Create(value) : 0);
        }
    }

    /// <summary>Whether it is an entry with a text and what goes with one: a command or a submenu of the app's.</summary>
    private bool HasText => Kind is NativeMenuItemKind.Command or NativeMenuItemKind.Submenu;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            if (_isEnabled == value) return;
            _isEnabled = value;
            if (!_shared) Msg.SendVoid(Handle, Sel.Get("setEnabled:"), value);
        }
    }

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            if (_isVisible == value) return;
            _isVisible = value;
            Msg.SendVoid(Handle, Sel.Get("setHidden:"), !value);
        }
    }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            if (_isChecked == value) return;
            _isChecked = value;
            // NSControlStateValueOn, Off.
            if (Kind == NativeMenuItemKind.Command) Msg.SendVoid(Handle, Sel.Get("setState:"), value ? 1 : 0);
        }
    }

    public MenuShortcut? Shortcut
    {
        get => _shortcut;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            if (_shortcut == value) return;
            _shortcut = value;
            if (Kind != NativeMenuItemKind.Command) return;
            using var pool = AutoreleasePool.Push();
            var (equivalent, mask) = value is { } s ? MenuKeys.Equivalent(s) : ("", 0);
            Msg.SendVoid(Handle, Sel.Get("setKeyEquivalent:"), NSString.Create(equivalent));
            Msg.SendVoid(Handle, Sel.Get("setKeyEquivalentModifierMask:"), mask);
        }
    }

    public MacMenu? Submenu { get; private set; }

    INativeMenu? INativeMenuItem.Submenu => Submenu;

    /// <summary>The user chose it (or pressed its shortcut): what it was inserted with runs, if it can be chosen.</summary>
    public void OnChosen()
    {
        if (!_isEnabled || !_isVisible) return;
        _chosen?.Invoke();
    }

    /// <summary>Lets go of the item, once out of its menu: its submenu's entries with it. Released after the AppKit callback running now, which may be its own action.</summary>
    public void Release()
    {
        if (Handle == 0) return;
        Submenu?.ReleaseAll();
        Submenu = null;
        if (Kind == NativeMenuItemKind.Command) _platform.UnregisterMenuItem(this);
        if (!_shared) _platform.ReleaseLater(Handle);
        Handle = 0;
    }
}

/// <summary>
/// A menu the app keeps in AppKit (<see cref="INativeMenu"/>): its entries in an <c>NSMenu</c>, from
/// <c>offset</c> on (the application menu has the platform's own About item before the app's). With a
/// <c>trailer</c>, that separator follows the entries while there are some (the line between the app's
/// commands and the platform's Hide and Quit).
/// </summary>
internal sealed class MacMenu : INativeMenu
{
    private readonly MacPlatform _platform;
    private readonly List<MacMenuItem> _items = [];
    private readonly int _offset;
    private readonly nint _trailer;
    private readonly bool _owned;
    private readonly Action? _changed;
    private bool _trailerShown;

    /// <param name="handle">The <c>NSMenu</c>: +1 reference the menu takes over when <paramref name="owned"/>.</param>
    /// <param name="changed">Called after an entry came or went.</param>
    public MacMenu(MacPlatform platform, nint handle, bool owned, int offset = 0, nint trailer = 0, Action? changed = null)
    {
        _platform = platform;
        Handle = handle;
        _owned = owned;
        _offset = offset;
        _trailer = trailer;
        _changed = changed;
        Msg.SendVoid(handle, Sel.Get("setAutoenablesItems:"), false);
    }

    public nint Handle { get; private set; }

    public int Count => _items.Count;

    public INativeMenuItem this[int index] => _items[index];

    /// <summary>A new <c>NSMenu</c> (+1 reference).</summary>
    public static nint NewNSMenu(string title)
    {
        using var pool = AutoreleasePool.Push();
        return Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSMenu"), Sel.Get("alloc")), Sel.Get("initWithTitle:"), NSString.Create(title));
    }

    public INativeMenuItem Insert(int index, NativeMenuItemKind kind, Action? chosen = null)
    {
        _platform.Dispatcher.VerifyAccess();
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, _items.Count);
        if (kind is NativeMenuItemKind.EditMenu or NativeMenuItemKind.WindowMenu)
        {
            throw new ArgumentException($"The platform's {kind} goes only among the menu bar's menus.", nameof(kind));
        }
        var item = MacMenuItem.Create(_platform, kind, chosen);
        _items.Insert(index, item);
        Msg.SendVoid(Handle, Sel.Get("insertItem:atIndex:"), item.Handle, _offset + index);
        UpdateTrailer();
        _changed?.Invoke();
        return item;
    }

    public void RemoveAt(int index)
    {
        _platform.Dispatcher.VerifyAccess();
        var item = _items[index];
        _items.RemoveAt(index);
        Msg.SendVoid(Handle, Sel.Get("removeItemAtIndex:"), _offset + index);
        item.Release();
        UpdateTrailer();
        _changed?.Invoke();
    }

    public void Move(int from, int to)
    {
        _platform.Dispatcher.VerifyAccess();
        ArgumentOutOfRangeException.ThrowIfNegative(from);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(from, _items.Count);
        ArgumentOutOfRangeException.ThrowIfNegative(to);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(to, _items.Count);
        if (from == to) return;
        var item = _items[from];
        _items.RemoveAt(from);
        _items.Insert(to, item);
        // The menu keeps its own reference while the item moves.
        Msg.SendVoid(Handle, Sel.Get("removeItemAtIndex:"), _offset + from);
        Msg.SendVoid(Handle, Sel.Get("insertItem:atIndex:"), item.Handle, _offset + to);
    }

    private void UpdateTrailer()
    {
        if (_trailer == 0) return;
        var show = _items.Count > 0;
        if (show == _trailerShown) return;
        _trailerShown = show;
        if (show) Msg.SendVoid(Handle, Sel.Get("insertItem:atIndex:"), _trailer, _offset + _items.Count);
        else Msg.SendVoid(Handle, Sel.Get("removeItem:"), _trailer);
    }

    /// <summary>Takes the app's entries out and lets go of them (the menu itself too, if it is the menu's own).</summary>
    public void ReleaseAll()
    {
        if (Handle == 0) return;
        for (var i = _items.Count - 1; i >= 0; i--)
        {
            Msg.SendVoid(Handle, Sel.Get("removeItemAtIndex:"), _offset + i);
            _items[i].Release();
        }
        _items.Clear();
        UpdateTrailer();
        _changed?.Invoke();
        if (_owned) _platform.ReleaseLater(Handle);
        Handle = 0;
    }
}

/// <summary>
/// The menu bar (<see cref="INativeMenuBar"/>): the main menu's application menu, then the app's menus and the
/// platform's Edit and Window menus in the order <see cref="Arrange"/> works out, kept in the main menu as the app
/// changes them.
/// </summary>
internal sealed class MacMenuBar : INativeMenuBar
{
    private readonly BarMenus _menus;

    /// <param name="mainMenu">The main menu: its first item is the application menu.</param>
    /// <param name="editMenu">The Edit menu's item in the main menu, and the Window menu's: the platform's own.</param>
    /// <param name="applicationMenu">The application menu, whose app commands go after its first <paramref name="applicationOffset"/> items.</param>
    public MacMenuBar(MacPlatform platform, nint mainMenu, nint editMenu, nint windowMenu, nint applicationMenu, int applicationOffset, nint applicationTrailer)
    {
        _menus = new BarMenus(platform, mainMenu, editMenu, windowMenu);
        ApplicationItems = new MacMenu(platform, applicationMenu, owned: false, applicationOffset, applicationTrailer);
    }

    public INativeMenu Menus => _menus;

    public MacMenu ApplicationItems { get; }

    INativeMenu INativeMenuBar.ApplicationItems => ApplicationItems;

    /// <summary>Takes the app's menus and commands out, leaving the platform's own.</summary>
    public void ReleaseAll()
    {
        _menus.ReleaseAll();
        ApplicationItems.ReleaseAll();
    }

    /// <summary>
    /// Where the menus go after the application menu: the app's in its order, with the platform's Edit menu after the
    /// app's first menu (where File is, by convention) and its Window menu after the last, unless the app placed them.
    /// </summary>
    internal static List<T> Arrange<T>(IReadOnlyList<T> entries, Func<T, NativeMenuItemKind> kind, T edit, T window)
    {
        var order = new List<T>(entries.Count + 2);
        var editPlaced = false;
        var windowPlaced = false;
        foreach (var entry in entries)
        {
            editPlaced |= kind(entry) == NativeMenuItemKind.EditMenu;
            windowPlaced |= kind(entry) == NativeMenuItemKind.WindowMenu;
        }
        var editPending = !editPlaced;
        foreach (var entry in entries)
        {
            var k = kind(entry);
            order.Add(k == NativeMenuItemKind.EditMenu ? edit : k == NativeMenuItemKind.WindowMenu ? window : entry);
            if (editPending && k == NativeMenuItemKind.Submenu)
            {
                order.Add(edit);
                editPending = false;
            }
        }
        if (editPending) order.Insert(0, edit);
        if (!windowPlaced) order.Add(window);
        return order;
    }

    /// <summary>The bar's menus as the app has them, kept in the main menu in the order <see cref="Arrange"/> gives.</summary>
    private sealed class BarMenus(MacPlatform platform, nint mainMenu, nint editMenu, nint windowMenu) : INativeMenu
    {
        private readonly List<MacMenuItem> _items = [];

        public int Count => _items.Count;

        public INativeMenuItem this[int index] => _items[index];

        public INativeMenuItem Insert(int index, NativeMenuItemKind kind, Action? chosen = null)
        {
            platform.Dispatcher.VerifyAccess();
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(index, _items.Count);
            MacMenuItem item;
            if (kind is NativeMenuItemKind.EditMenu or NativeMenuItemKind.WindowMenu)
            {
                if (_items.Exists(i => i.Kind == kind)) throw new ArgumentException($"The menu bar has its {kind} already.", nameof(kind));
                item = MacMenuItem.ForPlatformMenu(platform, kind, kind == NativeMenuItemKind.EditMenu ? editMenu : windowMenu);
            }
            else
            {
                item = MacMenuItem.Create(platform, kind, chosen);
            }
            _items.Insert(index, item);
            Rebuild();
            return item;
        }

        public void RemoveAt(int index)
        {
            platform.Dispatcher.VerifyAccess();
            var item = _items[index];
            _items.RemoveAt(index);
            Rebuild();
            item.Release();
        }

        public void Move(int from, int to)
        {
            platform.Dispatcher.VerifyAccess();
            ArgumentOutOfRangeException.ThrowIfNegative(from);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(from, _items.Count);
            ArgumentOutOfRangeException.ThrowIfNegative(to);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(to, _items.Count);
            var item = _items[from];
            _items.RemoveAt(from);
            _items.Insert(to, item);
            Rebuild();
        }

        /// <summary>Puts the menus in the main menu after the application menu, in order (the main menu holds its own references meanwhile).</summary>
        private void Rebuild()
        {
            var order = Arrange(_items, i => i.Kind, MacMenuItem.ForPlatformMenu(platform, NativeMenuItemKind.EditMenu, editMenu),
                MacMenuItem.ForPlatformMenu(platform, NativeMenuItemKind.WindowMenu, windowMenu));
            var count = Msg.Send(mainMenu, Sel.Get("numberOfItems"));
            for (var i = count - 1; i >= 1; i--) Msg.SendVoid(mainMenu, Sel.Get("removeItemAtIndex:"), i);
            foreach (var item in order) Msg.SendVoid(mainMenu, Sel.Get("addItem:"), item.Handle);
        }

        public void ReleaseAll()
        {
            var items = _items.ToArray();
            _items.Clear();
            Rebuild();
            foreach (var item in items) item.Release();
        }
    }
}

/// <summary>What AppKit's menus take for a shortcut: the characters of the key, and the modifiers.</summary>
internal static class MenuKeys
{
    /// <summary>
    /// The key equivalent and modifier mask of <paramref name="shortcut"/>: the character a letter, digit or punctuation
    /// key types on a US layout, with Shift as it types with Shift held (N, +, {), or the character a key types on every
    /// layout (Delete, Return, the arrows, F1), with the modifiers in the mask, as AppKit's own menus write them.
    /// </summary>
    /// <remarks>
    /// AppKit matches a key equivalent against the characters a key event types ignoring every modifier but Shift
    /// (Shift+Command+N types N), and a letter's case or a punctuation key's shifted character is what says Shift is
    /// held: given n with Shift in the mask, an item answers Command+N and not Shift+Command+N. Written for a US layout,
    /// the equivalent is mapped by AppKit to the key that types it on the user's own (automatic key equivalent
    /// localization, on by default).
    /// </remarks>
    public static (string Equivalent, nint Mask) Equivalent(MenuShortcut shortcut)
    {
        var key = shortcut.Key;
        var equivalent = key switch
        {
            >= Key.A and <= Key.Z => ((char)('a' + (key - Key.A))).ToString(),
            >= Key.Digit0 and <= Key.Digit9 => ((char)('0' + (key - Key.Digit0))).ToString(),
            Key.Minus => "-",
            Key.Equal => "=",
            Key.BracketLeft => "[",
            Key.BracketRight => "]",
            Key.Backslash => "\\",
            Key.Semicolon => ";",
            Key.Quote => "'",
            Key.Backquote => "`",
            Key.Comma => ",",
            Key.Period => ".",
            Key.Slash => "/",
            // The Delete key (Backspace on a PC) included: its NSDeleteCharacter is what NSMenu matches the key against
            // (not NSBackspaceCharacter), and it shows ⌫ for it.
            _ => KeyCodes.FixedCharacters(key, out var characters, out _) ? characters : throw new ArgumentException(
                $"A Mac menu can't have {key} for a shortcut.", nameof(shortcut)),
        };
        var modifiers = shortcut.Modifiers;
        if ((modifiers & KeyModifiers.Shift) != 0 && equivalent.Length == 1 && Shifted(equivalent[0]) is var shifted && shifted != equivalent[0])
        {
            equivalent = shifted.ToString();
        }
        nint mask = 0;
        if ((modifiers & KeyModifiers.Shift) != 0) mask |= NS.ModifierShift;
        if ((modifiers & KeyModifiers.Control) != 0) mask |= NS.ModifierControl;
        if ((modifiers & KeyModifiers.Alt) != 0) mask |= NS.ModifierOption;
        if ((modifiers & KeyModifiers.Meta) != 0) mask |= NS.ModifierCommand;
        return (equivalent, mask);
    }

    /// <summary>What <paramref name="character"/>'s key types with Shift on a US layout; the character itself for a key Shift doesn't change.</summary>
    private static char Shifted(char character) => character switch
    {
        >= 'a' and <= 'z' => char.ToUpperInvariant(character),
        '1' => '!',
        '2' => '@',
        '3' => '#',
        '4' => '$',
        '5' => '%',
        '6' => '^',
        '7' => '&',
        '8' => '*',
        '9' => '(',
        '0' => ')',
        '-' => '_',
        '=' => '+',
        '[' => '{',
        ']' => '}',
        '\\' => '|',
        ';' => ':',
        '\'' => '"',
        '`' => '~',
        ',' => '<',
        '.' => '>',
        '/' => '?',
        _ => character,
    };
}
