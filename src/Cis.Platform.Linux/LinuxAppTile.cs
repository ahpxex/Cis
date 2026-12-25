using System.Globalization;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The app's icon in the dock (<see cref="IAppTile"/>), through the Unity launcher API that the docks of GNOME and
/// Ubuntu (Dash to Dock, Ubuntu Dock) and KDE Plasma's task manager follow: the signal
/// <c>com.canonical.Unity.LauncherEntry.Update</c> for the app's desktop entry (<c>application://&lt;app id&gt;.desktop</c>),
/// with its badge as <c>count</c>, its progress, its <c>urgent</c> while it asks for attention, and its commands as the
/// <c>quicklist</c>, a <c>com.canonical.dbusmenu</c> menu (<see cref="DBusMenuExport"/>) the dock shows in the icon's
/// menu (Dash to Dock and Ubuntu Dock do; Plasma shows the badge, progress and attention only).
/// </summary>
/// <remarks>
/// <para>
/// The docks show a count, not text: a badge that is a whole number (<c>12</c>) shows; one with other text (<c>!</c>,
/// <c>New</c>) shows nothing there, and is kept for the platforms that draw it. A dock that starts after the app hears
/// its state as the app's entry answers <c>Query</c>, and the next change; every change sends the whole state. A dock
/// knows the app's windows by its desktop entry, which the app's id names (<see cref="LinuxApp.Id"/>): the app
/// registers one for itself as it starts, or comes with one installed.
/// </para>
/// <para>
/// Asking for attention also asks the compositor through xdg-activation for one of the app's windows (the active one
/// last, else the newest): with no input event of the user's behind it, a compositor marks the window as demanding
/// attention (GNOME says it's ready, KDE and sway mark it urgent) rather than bringing it forward. The request ends when
/// the app comes forward or it is disposed; the compositor's mark ends as the user goes to the window. Both kinds of
/// request look the same: a dock has one way to show it.
/// </para>
/// </remarks>
internal sealed class LinuxAppTile : IAppTile, IDisposable
{
    public const string EntryInterface = "com.canonical.Unity.LauncherEntry";

    /// <summary>Where the app's entry is served (and its signals come from): one path per app, as libunity names it.</summary>
    public const string EntryPath = "/com/canonical/unity/launcherentry/cis";

    /// <summary>Where the quicklist menu is served.</summary>
    public const string QuicklistPath = "/com/canonical/unity/launcherentry/cis/quicklist";

    private static readonly DBusInterfaceInfo s_info = new(EntryInterface,
        methods: [new("Query", outArgs: [new("app_uri", "s"), new("properties", "a{sv}")])],
        signals: [new("Update", [new("app_uri", "s"), new("properties", "a{sv}")])]);

    private readonly LinuxPlatform _platform;
    private readonly LinuxShellMenuTree _menu;
    private readonly List<Attention> _attention = [];
    private DBusConnection? _connection;
    private IDisposable? _registration;
    private DBusMenuExport? _quicklist;
    private string? _badge;
    private double? _progress;
    private bool _stopped;

    internal LinuxAppTile(LinuxPlatform platform)
    {
        _platform = platform;
        _menu = new LinuxShellMenuTree(platform.Dispatcher);
        _menu.IconsAreLight = platform.ColorScheme == ColorScheme.Dark;
        _menu.LayoutChanged += OnMenuChanged;
    }

    /// <summary>The user's appearance changed: the quicklist's icons are drawn for it.</summary>
    internal void OnColorSchemeChanged(ColorScheme scheme)
    {
        if (!_stopped) _menu.IconsAreLight = scheme == ColorScheme.Dark;
    }

    /// <summary>The app's entry as the docks name it: its desktop entry's URI.</summary>
    internal static string AppUri => "application://" + LinuxApp.DesktopFileId;

    /// <summary>How many updates were sent, for the tests.</summary>
    internal int UpdatesSent { get; private set; }

    public string? Badge
    {
        get => _badge;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            var badge = string.IsNullOrEmpty(value) ? null : value;
            if (badge == _badge) return;
            _badge = badge;
            SendUpdate();
        }
    }

    public double? Progress
    {
        get => _progress;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            if (value is { } v && double.IsNaN(v)) throw new ArgumentException("The progress is NaN.", nameof(value));
            var progress = value is { } p ? Math.Clamp(p, 0, 1) : (double?)null;
            if (progress == _progress) return;
            _progress = progress;
            SendUpdate();
        }
    }

    /// <inheritdoc/>
    /// <remarks>Kept and not shown: the docks' protocol has an amount alone.</remarks>
    public TileProgressState ProgressState
    {
        get;
        set
        {
            _platform.Dispatcher.VerifyAccess();
            field = value;
        }
    }

    public INativeMenu Menu => _menu.Root;

    internal LinuxShellMenuTree MenuTree => _menu;

    /// <summary>The count the badge shows: a whole number of no more than the docks show; null for any other text.</summary>
    internal static long? CountOf(string? badge) =>
        badge is not null && long.TryParse(badge, NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : null;

    /// <summary>Starts serving the app's entry on <paramref name="connection"/> (the platform's session bus): its state is sent from now on.</summary>
    internal void Start(DBusConnection connection)
    {
        if (_stopped || _connection is not null) return;
        _connection = connection;
        try
        {
            _registration = connection.RegisterObject(EntryPath, DBusObject.Of(new Interface(this)));
            _quicklist = new DBusMenuExport(connection, QuicklistPath, _menu, () => !_stopped && !_platform.Failed);
        }
        catch (InvalidOperationException e)
        {
            Console.Error.WriteLine($"cis: the dock's entry for the app can't be served: {e.Message}");
            return;
        }
        // Set before the bus was there: the docks hear it now.
        if (_badge is not null || _progress is not null || _attention.Count > 0 || _menu.Root.Count > 0) SendUpdate();
    }

    public IDisposable RequestAttention(AttentionRequest request)
    {
        _platform.Dispatcher.VerifyAccess();
        if (_stopped || _platform.IsActive) return Attention.None;
        var attention = new Attention(this);
        _attention.Add(attention);
        _platform.RequestWindowAttention();
        if (_attention.Count == 1) SendUpdate();
        return attention;
    }

    /// <summary>The app came forward: each request for attention ends.</summary>
    internal void OnAppActivated()
    {
        if (_attention.Count == 0) return;
        foreach (var attention in _attention.ToArray()) attention.Dispose();
    }

    private void EndAttention(Attention attention)
    {
        if (!_attention.Remove(attention) || _attention.Count > 0) return;
        SendUpdate();
    }

    private void OnMenuChanged() => SendUpdate();

    /// <summary>The platform stops: the dock is told the app shows nothing on its icon.</summary>
    public void Dispose()
    {
        if (_stopped) return;
        _badge = null;
        _progress = null;
        _attention.Clear();
        SendUpdate(cleared: true);
        _stopped = true;
        _menu.LayoutChanged -= OnMenuChanged;
        _quicklist?.Dispose();
        _registration?.Dispose();
    }

    private void SendUpdate(bool cleared = false)
    {
        if (_stopped || _connection is not { IsConnected: true } connection || _registration is null) return;
        var signal = DBusMessageWriter.Signal(EntryPath, EntryInterface, "Update", "sa{sv}");
        signal.WriteString(AppUri);
        WriteProperties(signal, cleared);
        if (connection.TrySend(signal)) UpdatesSent++;
    }

    /// <summary>The entry's state as the launcher API has it: every property, so a dock that missed a change has it all.</summary>
    private void WriteProperties(DBusMessageWriter writer, bool cleared)
    {
        var count = CountOf(_badge);
        writer.BeginArray();
        Write(writer, "count", DBusValue.Int64(count ?? 0));
        Write(writer, "count-visible", DBusValue.Boolean(count is not null));
        Write(writer, "progress", DBusValue.Double(_progress ?? 0));
        Write(writer, "progress-visible", DBusValue.Boolean(_progress is not null));
        Write(writer, "urgent", DBusValue.Boolean(_attention.Count > 0));
        // An object path, as the API's own libunity gives it, as a string; empty for none.
        Write(writer, "quicklist", DBusValue.String(!cleared && _quicklist is not null && _menu.Root.HasVisibleEntries ? QuicklistPath : ""));
        writer.EndArray();
    }

    private static void Write(DBusMessageWriter writer, string name, DBusValue value)
    {
        writer.BeginDictEntry();
        writer.WriteString(name);
        writer.WriteVariant(value);
        writer.EndDictEntry();
    }

    /// <summary>A request for the user's attention, ended once disposed or when the app comes forward.</summary>
    private sealed class Attention : IDisposable
    {
        public static readonly IDisposable None = new Attention(null);

        private LinuxAppTile? _tile;

        public Attention(LinuxAppTile? tile) => _tile = tile;

        public void Dispose()
        {
            var tile = _tile;
            _tile = null;
            tile?.EndAttention(this);
        }
    }

    private sealed class Interface(LinuxAppTile tile) : DBusInterface(s_info)
    {
        public override bool HandleCall(DBusMethodCall call)
        {
            if (call.Member != "Query") return false;
            var reply = call.CreateReply("sa{sv}");
            reply.WriteString(AppUri);
            tile.WriteProperties(reply, cleared: tile._stopped);
            call.Reply(reply);
            return true;
        }
    }
}
