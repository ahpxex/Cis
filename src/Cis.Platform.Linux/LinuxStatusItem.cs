using Cis.Graphics;
using Cis.Interop.Linux;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// A status item as a StatusNotifierItem (<c>org.kde.StatusNotifierItem</c>), which the tray of the user's panel shows:
/// KDE Plasma's system tray, GNOME's AppIndicator extension (on by default in Ubuntu), and the trays of other panels
/// (waybar, the XFCE panel). Its menu is exported as <c>com.canonical.dbusmenu</c> (<see cref="DBusMenuExport"/>).
/// </summary>
/// <remarks>
/// <para>
/// Each item has a connection to the session bus of its own, which owns the name
/// <c>org.kde.StatusNotifierItem-&lt;pid&gt;-&lt;n&gt;</c> and serves the item at <c>/StatusNotifierItem</c> and its
/// menu at <c>/MenuBar</c>; the item is registered with the tray's <c>org.kde.StatusNotifierWatcher</c> by that name,
/// again whenever a watcher appears (the panel started again), and goes from the tray as the connection closes, which
/// disposing does: the watcher drops an item whose name is gone, and has no method to drop one otherwise. A sandbox
/// refuses the app such a name, so there the item registers by its connection's unique name, as Qt's do; a Flatpak
/// reaches the tray where its manifest lets it talk to the watcher (<c>--talk-name=org.kde.StatusNotifierWatcher</c>).
/// </para>
/// <para>
/// The label is told again a moment after each registration (<see cref="s_labelSettles"/>), as a new one: GNOME's
/// AppIndicator extension starts showing an item before it can take its label, and from then on takes only a label that
/// differs from the one it read, so one it read too early would never show.
/// </para>
/// <para>
/// The icon is drawn as a template (its alpha) in the color the panel's own icons have, at the sizes trays ask for:
/// white on GNOME, whose top bar is dark whatever the user's appearance; elsewhere, white in the user's dark appearance
/// and black in the light one (KDE's panel follows it), again when that changes. An item without an icon shows the
/// app's (its icon name is the app id, its desktop entry's). The text is the item's label where the tray shows one
/// (<c>XAyatanaLabel</c>: GNOME's AppIndicator extension), and is in its tooltip as on Windows: after the tooltip
/// given, or as it when none is.
/// </para>
/// <para>
/// Pressing it (<c>Activate</c>, <c>SecondaryActivate</c>, or <c>ContextMenu</c> where the tray asks the app for its
/// menu) opens its menu while that has entries (<c>ItemIsMenu</c>: the tray opens it itself), and otherwise tells the
/// app. A token the tray hands over first (KDE's <c>ProvideXdgActivationToken</c>) lets a window the app shows for it
/// come forward.
/// </para>
/// </remarks>
internal sealed class LinuxStatusItem : IStatusItem
{
    public const string ItemInterface = "org.kde.StatusNotifierItem";
    public const string ItemPath = "/StatusNotifierItem";
    public const string MenuPath = "/MenuBar";
    public const string WatcherName = "org.kde.StatusNotifierWatcher";
    public const string WatcherPath = "/StatusNotifierWatcher";
    public const string WatcherInterface = "org.kde.StatusNotifierWatcher";

    /// <summary>The sizes, in pixels, the icon is given at: a tray picks the one it needs.</summary>
    internal static readonly int[] IconSizes = [16, 22, 24, 32, 48, 64];

    /// <summary>How long after registering the tray has long made what shows the item, so its label is told again.</summary>
    private static readonly TimeSpan s_labelSettles = TimeSpan.FromSeconds(1);

    private static readonly DBusInterfaceInfo s_info = new(ItemInterface,
        methods:
        [
            new("ContextMenu", [new("x", "i"), new("y", "i")]),
            new("Activate", [new("x", "i"), new("y", "i")]),
            new("SecondaryActivate", [new("x", "i"), new("y", "i")]),
            new("Scroll", [new("delta", "i"), new("orientation", "s")]),
            new("ProvideXdgActivationToken", [new("token", "s")]),
        ],
        signals:
        [
            new("NewTitle"),
            new("NewIcon"),
            new("NewAttentionIcon"),
            new("NewOverlayIcon"),
            new("NewToolTip"),
            new("NewStatus", [new("status", "s")]),
            new("XAyatanaNewLabel", [new("label", "s"), new("guide", "s")]),
        ],
        properties:
        [
            new("Category", "s"),
            new("Id", "s"),
            new("Title", "s"),
            new("Status", "s"),
            new("WindowId", "i"),
            new("IconThemePath", "s"),
            new("IconName", "s"),
            new("IconPixmap", "a(iiay)"),
            new("OverlayIconName", "s"),
            new("OverlayIconPixmap", "a(iiay)"),
            new("AttentionIconName", "s"),
            new("AttentionIconPixmap", "a(iiay)"),
            new("AttentionMovieName", "s"),
            new("ToolTip", "(sa(iiay)ss)"),
            new("ItemIsMenu", "b"),
            new("Menu", "o"),
            new("XAyatanaLabel", "s"),
            new("XAyatanaLabelGuide", "s"),
        ]);

    private readonly LinuxPlatform _platform;
    private readonly Action<StatusItemPress>? _pressed;
    private StatusItemMenuPress _menuOpensOn;
    private readonly LinuxShellMenuTree _menu;
    private string _text = "";
    private string _toolTip = "";
    private Bitmap? _icon;
    private float _iconScale = 1;
    private Pixmap[] _pixmaps = [];
    private bool _iconIsLight;
    private bool _itemIsMenu;
    private DBusConnection? _connection;
    private IDisposable? _itemRegistration;
    private DBusMenuExport? _menuExport;
    private readonly DispatcherTimer _labelSettling;
    private bool _disposed;

    internal LinuxStatusItem(LinuxPlatform platform, int number, Action<StatusItemPress>? pressed)
    {
        _platform = platform;
        _pressed = pressed;
        ServiceName = $"org.kde.StatusNotifierItem-{Environment.ProcessId}-{number}";
        Id = number == 1 ? LinuxApp.Id : $"{LinuxApp.Id}-{number}";
        _menu = new LinuxShellMenuTree(platform.Dispatcher);
        _menu.IconsAreLight = platform.ColorScheme == ColorScheme.Dark;
        _menu.LayoutChanged += OnMenuChanged;
        _iconIsLight = IconIsLight(platform.ColorScheme);
        _labelSettling = platform.Dispatcher.CreateTimer(TellLabelAgain);
        platform.Dispatcher.Observe(ConnectAsync());
    }

    /// <summary>The name the item is served by and registered with the watcher as: a well-known one, or in a sandbox the connection's own.</summary>
    internal string ServiceName { get; private set; }

    /// <summary>The item's id among the tray's: the app id, with the item's number after the first.</summary>
    internal string Id { get; }

    /// <summary>Whether the item is registered with the watcher there is now, for the tests.</summary>
    internal bool IsRegistered { get; private set; }

    /// <summary>Raised once the item serves its objects and owns its name, for the tests; with whether it could.</summary>
    internal event Action<bool>? Served;

    public string Text
    {
        get => _text;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            value ??= "";
            if (value == _text) return;
            _text = value;
            EmitLabel(_text);
            Emit("NewToolTip");
        }
    }

    public Bitmap? Icon
    {
        get => _icon;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            if (ReferenceEquals(value, _icon)) return;
            _icon = value;
            _pixmaps = [];
            Emit("NewIcon");
            Emit("NewToolTip");
        }
    }

    public float IconScale
    {
        get => _iconScale;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            // The tray is given the icon at the sizes it asks for, whatever it was drawn at.
            _iconScale = value > 0 ? value : 1;
        }
    }

    public string ToolTip
    {
        get => _toolTip;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            value ??= "";
            if (value == _toolTip) return;
            _toolTip = value;
            Emit("NewToolTip");
        }
    }

    public INativeMenu Menu => _menu.Root;

    public StatusItemMenuPress MenuOpensOn
    {
        get => _menuOpensOn;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            if (_menuOpensOn == value) return;
            _menuOpensOn = value;
            OnMenuChanged();
        }
    }

    /// <inheritdoc/>
    /// <remarks>Null: a tray doesn't say where it shows the item (the point it gives with a press is its own panel's).</remarks>
    public Rect? Bounds => null;

    /// <inheritdoc/>
    public bool TakesDrops => false;

    /// <summary>Whether every press opens the menu, which the tray then does itself (<c>ItemIsMenu</c>).</summary>
    private bool IsMenu => _menuOpensOn == StatusItemMenuPress.Any && _menu.Root.HasVisibleEntries;

    internal LinuxShellMenuTree MenuTree => _menu;

    /// <summary>
    /// The tooltip's title and description from the tooltip given and the text (see the remarks): the tooltip, and the
    /// text as its description where it says more; or the text alone; or the app's name for an item with neither.
    /// </summary>
    internal static (string Title, string Description) ToolTipOf(string toolTip, string text, string appName)
    {
        if (toolTip.Length == 0) return (text.Length > 0 ? text : appName, "");
        return (toolTip, text.Length == 0 || text == toolTip ? "" : text);
    }

    /// <summary>Whether the icon is drawn light (white) for the panel: always on GNOME, elsewhere in the dark appearance.</summary>
    internal static bool IconIsLight(ColorScheme scheme) => LinuxDesktop.IsGnome || scheme == ColorScheme.Dark;

    /// <summary>The user's appearance may have changed: the icon is drawn again if the panel's look did.</summary>
    internal void OnColorSchemeChanged(ColorScheme scheme)
    {
        if (_disposed) return;
        _menu.IconsAreLight = scheme == ColorScheme.Dark;
        var light = IconIsLight(scheme);
        if (light == _iconIsLight) return;
        _iconIsLight = light;
        _pixmaps = [];
        if (_icon is not null) Emit("NewIcon");
    }

    /// <summary>A watcher appeared (the panel started, or started again): the item registers with it.</summary>
    internal void OnWatcherAppeared()
    {
        if (_disposed || _connection is null) return;
        _platform.Dispatcher.Observe(RegisterAsync());
    }

    internal void OnWatcherVanished() => IsRegistered = false;

    /// <summary>
    /// <paramref name="template"/>'s alpha at <paramref name="size"/> pixels square as an icon pixmap of the
    /// StatusNotifierItem spec: 32-bit ARGB in network byte order, in white or black.
    /// </summary>
    internal static byte[] PixmapOf(Bitmap template, int size, bool light)
    {
        var coverage = BitmapScaler.FitAlpha(template, size);
        var value = light ? (byte)255 : (byte)0;
        var bytes = new byte[size * size * 4];
        for (var i = 0; i < coverage.Length; i++)
        {
            var alpha = coverage[i];
            if (alpha == 0) continue;
            bytes[i * 4] = alpha;
            bytes[(i * 4) + 1] = value;
            bytes[(i * 4) + 2] = value;
            bytes[(i * 4) + 3] = value;
        }
        return bytes;
    }

    private Pixmap[] Pixmaps()
    {
        if (_icon is not { Width: > 0, Height: > 0 } icon) return [];
        if (_pixmaps.Length > 0) return _pixmaps;
        _pixmaps = [.. IconSizes.Select(size => new Pixmap(size, PixmapOf(icon, size, _iconIsLight)))];
        return _pixmaps;
    }

    private async Task ConnectAsync()
    {
        DBusConnection connection;
        try
        {
            connection = await _platform.ConnectSessionBusAsync().ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            Console.Error.WriteLine($"cis: the status item can't be shown: {e.Message}");
            Served?.Invoke(false);
            return;
        }
        if (_disposed)
        {
            connection.Dispose();
            return;
        }
        _connection = connection;
        try
        {
            _itemRegistration = connection.RegisterObject(ItemPath, DBusObject.Of(new Interface(this)));
            _menuExport = new DBusMenuExport(connection, MenuPath, _menu, () => !_disposed && !_platform.Failed);
            _itemIsMenu = IsMenu;
            if (!_platform.NamesStatusItems && connection.UniqueName is { } unique)
            {
                ServiceName = unique;
            }
            else
            {
                var reply = await connection.RequestNameAsync(ServiceName).ConfigureAwait(true);
                if (reply is not (DBusRequestNameReply.PrimaryOwner or DBusRequestNameReply.AlreadyOwner))
                    throw new DBusException(DBusErrors.Failed, $"The name {ServiceName} is taken.");
            }
        }
        catch (DBusException e)
        {
            if (!_disposed) Console.Error.WriteLine($"cis: the status item can't be shown: {e.Message}");
            Served?.Invoke(false);
            return;
        }
        if (_disposed) return;
        Served?.Invoke(true);
        if (_platform.HasStatusWatcher) await RegisterAsync().ConfigureAwait(true);
    }

    /// <summary>Registers the item with the watcher by its name; a watcher that is gone or refuses it is said once in the log.</summary>
    private async Task RegisterAsync()
    {
        if (_disposed || _connection is not { } connection) return;
        var call = DBusMessageWriter.MethodCall(WatcherName, WatcherPath, WatcherInterface, "RegisterStatusNotifierItem", "s");
        call.WriteString(ServiceName);
        try
        {
            await connection.CallAsync(call).ConfigureAwait(true);
            if (_disposed) return;
            IsRegistered = true;
            _labelSettling.Start(s_labelSettles);
        }
        catch (DBusException e) when (e.ErrorName is DBusErrors.ServiceUnknown or DBusErrors.NameHasNoOwner or DBusErrors.Disconnected)
        {
            // The watcher went as it was called: it registers the item when it comes back.
        }
        catch (DBusException e)
        {
            if (!_disposed) Console.Error.WriteLine($"cis: the panel's tray refused the status item: {e.Message}");
        }
    }

    // See the remarks: an empty label between makes the same one a new one.
    private void TellLabelAgain()
    {
        if (_text.Length == 0) return;
        EmitLabel("");
        EmitLabel(_text);
    }

    private void EmitLabel(string label) => Emit("XAyatanaNewLabel", "ss", signal =>
    {
        signal.WriteString(label);
        signal.WriteString("");
    });

    private void OnMenuChanged()
    {
        var isMenu = IsMenu;
        if (isMenu == _itemIsMenu) return;
        _itemIsMenu = isMenu;
        // The spec has no signal of its own for ItemIsMenu; trays read every property again on any of the item's
        // signals (KDE's), so the status, unchanged, is told.
        Emit("NewStatus", "s", signal => signal.WriteString("Active"));
    }

    /// <summary>
    /// The tray says the item was pressed with <paramref name="button"/>: the app is told, unless that press opens the menu,
    /// which the tray does.
    /// </summary>
    internal void Press(PointerButtons button)
    {
        if (_disposed || _platform.Failed || IsMenu) return;
        if (button == PointerButtons.Secondary && _menu.Root.HasVisibleEntries) return;
        _pressed?.Invoke(new StatusItemPress(button));
        // A window the app showed or brings forward for the press comes forward with the tray's token, if it gave one.
        if (!_platform.Failed) _platform.UseActivationToken();
    }

    private void Emit(string member, string signature = "", Action<DBusMessageWriter>? write = null)
    {
        if (_disposed || _connection is not { IsConnected: true } connection || _itemRegistration is null) return;
        var signal = DBusMessageWriter.Signal(ItemPath, ItemInterface, member, signature);
        write?.Invoke(signal);
        connection.TrySend(signal);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _platform.Dispatcher.VerifyAccess();
        Remove();
        _platform.OnStatusItemDisposed(this);
    }

    /// <summary>Takes the item from the tray: its connection closes, its name with it.</summary>
    internal void Remove()
    {
        if (_disposed) return;
        _disposed = true;
        IsRegistered = false;
        _labelSettling.Dispose();
        _menu.LayoutChanged -= OnMenuChanged;
        _menuExport?.Dispose();
        _itemRegistration?.Dispose();
        _connection?.Dispose();
        _connection = null;
    }

    private readonly record struct Pixmap(int Size, byte[] Argb);

    private static void WritePixmaps(DBusMessageWriter writer, Pixmap[] pixmaps)
    {
        writer.BeginArray();
        foreach (var pixmap in pixmaps)
        {
            writer.BeginStruct();
            writer.WriteInt32(pixmap.Size);
            writer.WriteInt32(pixmap.Size);
            writer.WriteBytes(pixmap.Argb);
            writer.EndStruct();
        }
        writer.EndArray();
    }

    private sealed class Interface(LinuxStatusItem item) : DBusInterface(s_info)
    {
        public override bool HandleCall(DBusMethodCall call)
        {
            switch (call.Member)
            {
                case "Activate" or "SecondaryActivate" or "ContextMenu":
                    call.ReplyEmpty();
                    item.Press(call.Member switch
                    {
                        "SecondaryActivate" => PointerButtons.Middle,
                        "ContextMenu" => PointerButtons.Secondary,
                        _ => PointerButtons.Primary,
                    });
                    return true;
                case "Scroll":
                    call.ReplyEmpty();
                    return true;
                case "ProvideXdgActivationToken":
                    {
                        var reader = call.GetReader();
                        var token = reader.ReadString();
                        call.ReplyEmpty();
                        item._platform.KeepActivationToken(token);
                        return true;
                    }
                default:
                    return false;
            }
        }

        public override void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer)
        {
            switch (property.Name)
            {
                case "Category":
                    writer.WriteString("ApplicationStatus");
                    break;
                case "Id":
                    writer.WriteString(item.Id);
                    break;
                case "Title":
                    writer.WriteString(LinuxApp.Name);
                    break;
                case "Status":
                    writer.WriteString("Active");
                    break;
                case "WindowId":
                    writer.WriteInt32(0);
                    break;
                case "IconThemePath" or "OverlayIconName" or "AttentionIconName" or "AttentionMovieName" or "XAyatanaLabelGuide":
                    writer.WriteString("");
                    break;
                case "IconName":
                    // An item without an icon of its own shows the app's, by its desktop entry's icon name.
                    writer.WriteString(item._icon is null ? LinuxApp.Id : "");
                    break;
                case "IconPixmap":
                    WritePixmaps(writer, item.Pixmaps());
                    break;
                case "OverlayIconPixmap" or "AttentionIconPixmap":
                    WritePixmaps(writer, []);
                    break;
                case "ToolTip":
                    {
                        var (title, description) = ToolTipOf(item._toolTip, item._text, LinuxApp.Name);
                        writer.BeginStruct();
                        writer.WriteString("");
                        WritePixmaps(writer, []);
                        writer.WriteString(title);
                        writer.WriteString(description);
                        writer.EndStruct();
                        break;
                    }
                case "ItemIsMenu":
                    writer.WriteBoolean(item._itemIsMenu);
                    break;
                case "Menu":
                    writer.WriteObjectPath(MenuPath);
                    break;
                case "XAyatanaLabel":
                    writer.WriteString(item._text);
                    break;
                default:
                    base.GetProperty(path, property, writer);
                    break;
            }
        }
    }
}
