using Cis.Graphics;

namespace Cis.Platform.Headless;

/// <summary>
/// A menu kept in memory (<see cref="INativeMenu"/>): its entries hold what the app set on them, for a test to read,
/// and a command can be chosen as the user would (<see cref="HeadlessMenuItem.Choose"/>).
/// </summary>
public sealed class HeadlessMenu : INativeMenu
{
    private readonly HeadlessPlatform _platform;
    private readonly List<HeadlessMenuItem> _items = [];
    private readonly bool _isMenuBar;

    internal HeadlessMenu(HeadlessPlatform platform, bool isMenuBar = false)
    {
        _platform = platform;
        _isMenuBar = isMenuBar;
    }

    public int Count => _items.Count;

    /// <summary>The entries, in order, hidden ones included.</summary>
    public IReadOnlyList<HeadlessMenuItem> Items => _items;

    public HeadlessMenuItem this[int index] => _items[index];

    INativeMenuItem INativeMenu.this[int index] => _items[index];

    public INativeMenuItem Insert(int index, NativeMenuItemKind kind, Action? chosen = null)
    {
        _platform.Dispatcher.VerifyAccess();
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, _items.Count);
        if (kind is NativeMenuItemKind.EditMenu or NativeMenuItemKind.WindowMenu)
        {
            if (!_isMenuBar) throw new ArgumentException($"The platform's {kind} goes only among the menu bar's menus.", nameof(kind));
            if (_items.Exists(i => i.Kind == kind)) throw new ArgumentException($"The menu bar has its {kind} already.", nameof(kind));
        }
        var item = new HeadlessMenuItem(_platform, kind, chosen);
        _items.Insert(index, item);
        return item;
    }

    public void RemoveAt(int index)
    {
        _platform.Dispatcher.VerifyAccess();
        _items.RemoveAt(index);
    }

    public void Move(int from, int to)
    {
        _platform.Dispatcher.VerifyAccess();
        ArgumentOutOfRangeException.ThrowIfNegative(from);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(from, _items.Count);
        ArgumentOutOfRangeException.ThrowIfNegative(to);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(to, _items.Count);
        var item = _items[from];
        _items.RemoveAt(from);
        _items.Insert(to, item);
    }

    /// <summary>
    /// The entry reached through the entries named <paramref name="path"/>, one menu after another (a menu of the bar,
    /// then its command: <c>Find("File", "New")</c>), shown or not; null if there is none.
    /// </summary>
    public HeadlessMenuItem? Find(params string[] path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length == 0) throw new ArgumentException("Name at least one entry.", nameof(path));
        var menu = this;
        HeadlessMenuItem? found = null;
        foreach (var text in path)
        {
            if (menu is null) return null;
            found = menu._items.Find(i => i.Text == text);
            if (found is null) return null;
            menu = found.Submenu;
        }
        return found;
    }

    /// <summary>
    /// The shown, enabled command in this menu or its shown submenus whose shortcut <paramref name="e"/> is, as the
    /// platform looks for one when the app leaves a key.
    /// </summary>
    internal HeadlessMenuItem? FindShortcut(in KeyEvent e)
    {
        foreach (var item in _items)
        {
            if (!item.IsVisible) continue;
            if (item.Submenu is { } submenu)
            {
                if (submenu.FindShortcut(e) is { } found) return found;
                continue;
            }
            if (item.Kind == NativeMenuItemKind.Command && item.IsEnabled && item.Shortcut is { } shortcut &&
                shortcut.Key == e.Key && shortcut.Modifiers == e.Modifiers)
            {
                return item;
            }
        }
        return null;
    }

    /// <summary>The menu written out an entry a line, submenus indented: for a failure message.</summary>
    public string Describe()
    {
        var text = new System.Text.StringBuilder();
        Describe(text, 0);
        return text.ToString();
    }

    private void Describe(System.Text.StringBuilder text, int depth)
    {
        foreach (var item in _items)
        {
            text.Append(' ', depth * 2).Append(item).Append('\n');
            item.Submenu?.Describe(text, depth + 1);
        }
    }
}

/// <summary>An entry of a <see cref="HeadlessMenu"/>, with what the app set on it.</summary>
public sealed class HeadlessMenuItem : INativeMenuItem
{
    private readonly HeadlessPlatform _platform;
    private readonly Action? _chosen;
    private string _text = "";
    private string _subtitle = "";
    private string _toolTip = "";
    private Bitmap? _icon;
    private bool _isEnabled = true;
    private bool _isVisible = true;
    private bool _isChecked;
    private MenuShortcut? _shortcut;

    internal HeadlessMenuItem(HeadlessPlatform platform, NativeMenuItemKind kind, Action? chosen)
    {
        _platform = platform;
        Kind = kind;
        _chosen = chosen;
        if (kind == NativeMenuItemKind.Submenu) Submenu = new HeadlessMenu(platform);
    }

    public NativeMenuItemKind Kind { get; }

    public string Text
    {
        get => _text;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _platform.Dispatcher.VerifyAccess();
            _text = value;
        }
    }

    public string Subtitle
    {
        get => _subtitle;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _platform.Dispatcher.VerifyAccess();
            _subtitle = value;
        }
    }

    public Bitmap? Icon
    {
        get => _icon;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            _icon = value;
        }
    }

    public string ToolTip
    {
        get => _toolTip;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _platform.Dispatcher.VerifyAccess();
            _toolTip = value;
        }
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            _isEnabled = value;
        }
    }

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            _isVisible = value;
        }
    }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            _isChecked = value;
        }
    }

    public MenuShortcut? Shortcut
    {
        get => _shortcut;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            _shortcut = value;
        }
    }

    /// <summary>The menu a submenu entry opens; null for the other kinds.</summary>
    public HeadlessMenu? Submenu { get; }

    INativeMenu? INativeMenuItem.Submenu => Submenu;

    /// <summary>Chooses the command as the user would: calls what it was inserted with.</summary>
    /// <exception cref="InvalidOperationException">It isn't a command, or is hidden or disabled, so the user couldn't choose it.</exception>
    public void Choose()
    {
        if (Kind != NativeMenuItemKind.Command) throw new InvalidOperationException($"\"{_text}\" is a {Kind}, not a command to choose.");
        if (!_isVisible) throw new InvalidOperationException($"\"{_text}\" is hidden: the user can't choose it.");
        if (!_isEnabled) throw new InvalidOperationException($"\"{_text}\" is disabled: the user can't choose it.");
        using var app = _platform.EnterAppCode();
        _chosen?.Invoke();
    }

    public override string ToString()
    {
        var text = Kind switch
        {
            NativeMenuItemKind.Separator => "---",
            NativeMenuItemKind.EditMenu => "[Edit menu]",
            NativeMenuItemKind.WindowMenu => "[Window menu]",
            _ => $"\"{_text}\"",
        };
        if (_isChecked) text = "✓ " + text;
        if (_subtitle.Length > 0) text += $" / \"{_subtitle}\"";
        if (_shortcut is { } s) text += $" {s.Modifiers}+{s.Key}";
        if (_icon is not null) text += " (icon)";
        if (_toolTip.Length > 0) text += $" (tooltip \"{_toolTip}\")";
        if (!_isEnabled) text += " (disabled)";
        if (!_isVisible) text += " (hidden)";
        return text;
    }
}

/// <summary>The menu bar, in memory (<see cref="INativeMenuBar"/>).</summary>
public sealed class HeadlessMenuBar : INativeMenuBar
{
    internal HeadlessMenuBar(HeadlessPlatform platform)
    {
        Menus = new HeadlessMenu(platform, isMenuBar: true);
        ApplicationItems = new HeadlessMenu(platform);
    }

    /// <inheritdoc cref="INativeMenuBar.Menus"/>
    public HeadlessMenu Menus { get; }

    /// <inheritdoc cref="INativeMenuBar.ApplicationItems"/>
    public HeadlessMenu ApplicationItems { get; }

    /// <summary>The entry reached through <paramref name="path"/> from the bar's menus (<see cref="HeadlessMenu.Find"/>).</summary>
    public HeadlessMenuItem? Find(params string[] path) => Menus.Find(path);

    INativeMenu INativeMenuBar.Menus => Menus;

    INativeMenu INativeMenuBar.ApplicationItems => ApplicationItems;

    /// <summary>The shown, enabled command whose shortcut <paramref name="e"/> is, among the app's commands; null if none.</summary>
    internal HeadlessMenuItem? FindShortcut(in KeyEvent e) => ApplicationItems.FindShortcut(e) ?? Menus.FindShortcut(e);
}

/// <summary>The app's icon, in memory (<see cref="IAppTile"/>): what the app shows on it, and the attention it asks for.</summary>
public sealed class HeadlessAppTile : IAppTile
{
    private readonly HeadlessPlatform _platform;
    private readonly List<AttentionRequest> _attention = [];
    private string? _badge;
    private double? _progress;
    private TileProgressState _progressState;

    internal HeadlessAppTile(HeadlessPlatform platform)
    {
        _platform = platform;
        Menu = new HeadlessMenu(platform);
    }

    public string? Badge
    {
        get => _badge;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            _badge = string.IsNullOrEmpty(value) ? null : value;
        }
    }

    public double? Progress
    {
        get => _progress;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            if (value is { } v && double.IsNaN(v)) throw new ArgumentException("Progress is a number from 0 to 1, or null for none.", nameof(value));
            _progress = value is { } p ? Math.Clamp(p, 0, 1) : null;
        }
    }

    public TileProgressState ProgressState
    {
        get => _progressState;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            _progressState = value;
        }
    }

    /// <inheritdoc cref="IAppTile.Menu"/>
    public HeadlessMenu Menu { get; }

    INativeMenu IAppTile.Menu => Menu;

    /// <summary>The requests for attention not yet ended, in the order they were made.</summary>
    public IReadOnlyList<AttentionRequest> AttentionRequests => _attention;

    public IDisposable RequestAttention(AttentionRequest request)
    {
        _platform.Dispatcher.VerifyAccess();
        _attention.Add(request);
        return new Request(this, request);
    }

    private sealed class Request(HeadlessAppTile tile, AttentionRequest request) : IDisposable
    {
        private bool _ended;

        public void Dispose()
        {
            if (_ended) return;
            _ended = true;
            tile._attention.Remove(request);
        }
    }
}

/// <summary>A status item, in memory (<see cref="IStatusItem"/>), which a test can press as the user would.</summary>
public sealed class HeadlessStatusItem : IStatusItem
{
    private readonly HeadlessPlatform _platform;
    private readonly Action<StatusItemPress>? _pressed;
    private readonly Func<DragEvent, DropEffects>? _dragged;
    private StatusItemMenuPress _menuOpensOn;
    private string _text = "";
    private string _toolTip = "";
    private Bitmap? _icon;
    private float _iconScale = 1;

    internal HeadlessStatusItem(HeadlessPlatform platform, Action<StatusItemPress>? pressed, Func<DragEvent, DropEffects>? dragged)
    {
        _platform = platform;
        _pressed = pressed;
        _dragged = dragged;
        Menu = new HeadlessMenu(platform);
        var screen = platform.Options.MainScreen;
        Bounds = new Rect(screen.Right - 200, screen.Y, 30, 24);
    }

    /// <summary>Whether it was taken out of the bar.</summary>
    public bool IsDisposed { get; private set; }

    public string Text
    {
        get => _text;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _platform.Dispatcher.VerifyAccess();
            _text = value;
        }
    }

    public Bitmap? Icon
    {
        get => _icon;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            _icon = value;
        }
    }

    public float IconScale
    {
        get => _iconScale;
        set
        {
            if (!(value > 0)) throw new ArgumentOutOfRangeException(nameof(value), value, "A scale is positive.");
            _platform.Dispatcher.VerifyAccess();
            _iconScale = value;
        }
    }

    public string ToolTip
    {
        get => _toolTip;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _platform.Dispatcher.VerifyAccess();
            _toolTip = value;
        }
    }

    /// <inheritdoc cref="IStatusItem.Menu"/>
    public HeadlessMenu Menu { get; }

    INativeMenu IStatusItem.Menu => Menu;

    public StatusItemMenuPress MenuOpensOn
    {
        get => _menuOpensOn;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            _menuOpensOn = value;
        }
    }

    /// <inheritdoc cref="IStatusItem.Bounds"/>
    /// <remarks>
    /// At first in the bar along the top of the main screen (<see cref="HeadlessOptions.MainScreen"/>), toward its right end;
    /// a test sets it, to null for a system that doesn't say.
    /// </remarks>
    public Rect? Bounds { get; set; }

    /// <inheritdoc cref="IStatusItem.TakesDrops"/>
    /// <remarks>True unless a test says otherwise, as a system without such drops would.</remarks>
    public bool TakesDrops { get; set; } = true;

    /// <summary>
    /// Presses it as the user would, with <paramref name="button"/>: where that opens its menu
    /// (<see cref="MenuOpensOn"/>; choose an entry with <see cref="HeadlessMenuItem.Choose"/>) this says false; otherwise the
    /// app is told and this says true.
    /// </summary>
    public bool Press(PointerButtons button = PointerButtons.Primary, int clickCount = 1)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (Menu.Count > 0 && (_menuOpensOn == StatusItemMenuPress.Any || button == PointerButtons.Secondary)) return false;
        using var app = _platform.EnterAppCode();
        _pressed?.Invoke(new StatusItemPress(button, clickCount));
        return true;
    }

    /// <summary>
    /// Drags <paramref name="content"/> over it as the user would, and drops it there if the app takes it: what the drop did,
    /// none when the app (or the bar, <see cref="TakesDrops"/>) refused it, which it is then told left.
    /// </summary>
    public DropEffects Drop(ClipboardContent content, DropEffects allowed = DropEffects.Copy | DropEffects.Move | DropEffects.Link)
    {
        ArgumentNullException.ThrowIfNull(content);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (!TakesDrops || _dragged is null) return DropEffects.None;
        using var app = _platform.EnterAppCode();
        var at = Bounds is { } bounds ? new Point(bounds.Width / 2, bounds.Height / 2) : default;
        var types = content.Data.Keys.ToArray();
        if (_dragged(new DragEvent(DragEventKind.Over, at, allowed, KeyModifiers.None, content.Formats, types)) == DropEffects.None)
        {
            _ = _dragged(new DragEvent(DragEventKind.Leave, at, DropEffects.None, KeyModifiers.None, content.Formats, types));
            return DropEffects.None;
        }
        return _dragged(new DragEvent(DragEventKind.Drop, at, allowed, KeyModifiers.None, content.Formats, types, content));
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        _platform.RemoveStatusItem(this);
    }
}

/// <summary>
/// The notification center, in memory (<see cref="INotifications"/>): it keeps what the app posted, answers for the
/// user as <see cref="HeadlessOptions"/> says, and a test responds for them (<see cref="Respond"/>).
/// </summary>
public sealed class HeadlessNotifications : INotifications
{
    private readonly HeadlessPlatform _platform;
    private readonly List<Notification> _posted = [];

    internal HeadlessNotifications(HeadlessPlatform platform)
    {
        _platform = platform;
        Access = platform.Options.NotificationAccess;
    }

    /// <summary>Whether the user lets the app post notifications now: <see cref="HeadlessOptions.NotificationAccess"/> until asked.</summary>
    public NotificationAccess Access { get; set; }

    /// <summary>How many times the app asked for permission while the user hadn't been asked.</summary>
    public int AccessRequests { get; private set; }

    /// <summary>
    /// The notifications posted and not removed, in the order they were first posted, a replacement where the one it
    /// replaced was; while permission isn't granted, none (posting shows nothing).
    /// </summary>
    public IReadOnlyList<Notification> Posted => _posted;

    /// <summary>How many times the app posted a notification while permission was granted, replacements included.</summary>
    public int PostCount { get; private set; }

    public Task<NotificationAccess> GetAccessAsync()
    {
        _platform.Dispatcher.VerifyAccess();
        return Task.FromResult(Access);
    }

    public Task<NotificationAccess> RequestAccessAsync()
    {
        _platform.Dispatcher.VerifyAccess();
        if (Access == NotificationAccess.NotDetermined)
        {
            AccessRequests++;
            Access = _platform.Options.GrantsNotificationAccess ? NotificationAccess.Granted : NotificationAccess.Denied;
        }
        return Task.FromResult(Access);
    }

    public Task PostAsync(Notification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        notification.Validate();
        _platform.Dispatcher.VerifyAccess();
        if (Access != NotificationAccess.Granted) return Task.CompletedTask;
        PostCount++;
        var index = _posted.FindIndex(n => n.Id == notification.Id);
        if (index >= 0) _posted[index] = notification;
        else _posted.Add(notification);
        return Task.CompletedTask;
    }

    public void Remove(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        _platform.Dispatcher.VerifyAccess();
        _posted.RemoveAll(n => n.Id == id);
    }

    /// <summary>
    /// Responds to a posted notification as the user would (pressing it, or the button <paramref name="actionId"/>):
    /// the system takes it away, and the application is told.
    /// </summary>
    /// <exception cref="InvalidOperationException">No notification with <paramref name="id"/> is posted, or it has no such button.</exception>
    public void Respond(string id, string? actionId = null)
    {
        var notification = Find(id);
        if (actionId is not null && !notification.Actions.Any(a => a.Id == actionId))
        {
            throw new InvalidOperationException($"Notification \"{id}\" has no button \"{actionId}\"; it has {string.Join(", ", notification.Actions.Select(a => $"\"{a.Id}\""))}.");
        }
        _posted.Remove(notification);
        _platform.TellNotificationResponse(new NotificationResponse(id, actionId));
    }

    /// <summary>
    /// Types <paramref name="text"/> into a posted notification's field and sends it, as the user would: the system takes the
    /// notification away, and the application is told. Null for a system without such fields, whose user pressed the
    /// reply's button instead.
    /// </summary>
    /// <exception cref="InvalidOperationException">No notification with <paramref name="id"/> is posted, or it takes no reply.</exception>
    public void Reply(string id, string? text)
    {
        var notification = Find(id);
        if (notification.Reply is not { } reply) throw new InvalidOperationException($"Notification \"{id}\" takes no reply.");
        _posted.Remove(notification);
        _platform.TellNotificationResponse(new NotificationResponse(id, reply.Id, text));
    }

    /// <summary>Dismisses a posted notification as the user would, without responding: the system takes it away, and the application is told.</summary>
    /// <exception cref="InvalidOperationException">No notification with <paramref name="id"/> is posted.</exception>
    public void Dismiss(string id)
    {
        _posted.Remove(Find(id));
        _platform.TellNotificationDismissed(id);
    }

    private Notification Find(string id) => _posted.Find(n => n.Id == id)
        ?? throw new InvalidOperationException($"No notification \"{id}\" is posted; posted: {string.Join(", ", _posted.Select(n => $"\"{n.Id}\""))}.");
}
