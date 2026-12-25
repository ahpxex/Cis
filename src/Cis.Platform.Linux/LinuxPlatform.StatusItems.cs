using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Status items in the panel's tray (<see cref="LinuxStatusItem"/>) and the watcher the tray keeps them with.
/// </summary>
/// <remarks>
/// <para>
/// A tray is there while some program owns <c>org.kde.StatusNotifierWatcher</c> on the session bus: KDE Plasma's
/// panel, GNOME's AppIndicator extension, waybar. The platform follows that name's owner from before the application is
/// launched, so <see cref="SupportsStatusItems"/> says at the launch whether there is a tray, and items register with a
/// watcher that appears later (a panel that started, or started again) and drop out of it with the watcher.
/// </para>
/// <para>
/// An item can be created while there is a session bus, with a tray or without one: it waits for one. Without a
/// session bus there is nowhere to show one, and <see cref="CreateStatusItem"/> throws.
/// </para>
/// </remarks>
public sealed partial class LinuxPlatform
{
    private readonly List<LinuxStatusItem> _statusItems = [];
    private int _statusItemsMade;
    private bool _hasStatusWatcher;
    private IDisposable? _statusWatcherMatch;
    private ColorScheme _statusIconScheme;

    /// <summary>Whether a tray's watcher owns its name on the session bus now.</summary>
    internal bool HasStatusWatcher => _hasStatusWatcher;

    /// <summary>
    /// Whether a status item may own a name on the session bus for the tray to know it by: not in a sandbox, which lets
    /// the app own none but its own. For the tests to set.
    /// </summary>
    internal bool NamesStatusItems { get; set; } = !LinuxSandbox.IsSandboxed;

    /// <summary>The items created and not disposed, for the tests.</summary>
    internal IReadOnlyList<LinuxStatusItem> StatusItems => _statusItems;

    /// <summary>Raised when the watcher appears or goes, for the tests.</summary>
    internal event Action? StatusWatcherChanged;

    /// <inheritdoc/>
    /// <remarks>Whether the panel has a tray now (see the remarks of the class): a watcher owns its name on the session bus.</remarks>
    public bool SupportsStatusItems
    {
        get
        {
            _dispatcher?.VerifyAccess();
            return _hasStatusWatcher;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Made while there is a session bus, whether or not a tray is there now: the item shows in the one there is, or the
    /// next to appear. The StatusNotifierItem protocol has no drops: <c>dragged</c> is never called.
    /// </remarks>
    /// <exception cref="NotSupportedException">There is no session bus.</exception>
    public IStatusItem CreateStatusItem(Action<StatusItemPress>? pressed, Func<DragEvent, DropEffects>? dragged = null)
    {
        Dispatcher.VerifyAccess();
        if (Failed) throw new InvalidOperationException("The application failed; no more status items show.");
        if (_sessionBus is not { IsConnected: true }) throw new NotSupportedException("There is no session bus, so no tray to show a status item in.");
        var item = new LinuxStatusItem(this, ++_statusItemsMade, pressed);
        _statusItems.Add(item);
        return item;
    }

    internal void OnStatusItemDisposed(LinuxStatusItem item) => _statusItems.Remove(item);

    /// <summary>Follows the watcher's name on <paramref name="bus"/>: subscribes to its owner's changes, then asks whether it has one.</summary>
    private async Task WatchStatusWatcherAsync(DBusConnection bus)
    {
        _statusIconScheme = ColorScheme;
        try
        {
            var rule = new DBusMatchRule
            {
                Sender = DBusConnection.BusName,
                Path = DBusConnection.BusPath,
                Interface = DBusConnection.BusInterface,
                Member = "NameOwnerChanged",
            };
            rule.Args[0] = LinuxStatusItem.WatcherName;
            var match = await bus.AddMatchAsync(rule, OnStatusWatcherOwnerChanged).ConfigureAwait(true);
            if (_stopping)
            {
                match.Dispose();
                return;
            }
            _statusWatcherMatch = match;
            var has = await bus.NameHasOwnerAsync(LinuxStatusItem.WatcherName).ConfigureAwait(true);
            // A change heard while asking is newer than the answer.
            if (!_stopping && has && !_hasStatusWatcher) SetStatusWatcher(true);
        }
        catch (DBusException e)
        {
            if (!_stopping) Log("The panel's tray can't be followed, so status items don't show", e);
        }
    }

    private void OnStatusWatcherOwnerChanged(DBusMessage signal)
    {
        if (_stopping || !signal.HasSignature("sss")) return;
        var reader = signal.GetReader();
        if (reader.ReadString() != LinuxStatusItem.WatcherName) return;
        _ = reader.ReadString();
        var owner = reader.ReadString();
        SetStatusWatcher(owner.Length > 0);
    }

    private void SetStatusWatcher(bool has)
    {
        // A watcher that changed owner went and came: its successor knows none of the items.
        foreach (var item in _statusItems) item.OnWatcherVanished();
        _hasStatusWatcher = has;
        if (has)
        {
            foreach (var item in _statusItems.ToArray()) item.OnWatcherAppeared();
        }
        StatusWatcherChanged?.Invoke();
    }

    /// <summary>The settings changed: the items draw their icons again for a panel that changed its look.</summary>
    private void UpdateStatusIcons()
    {
        var scheme = ColorScheme;
        if (scheme == _statusIconScheme) return;
        _statusIconScheme = scheme;
        foreach (var item in _statusItems.ToArray()) item.OnColorSchemeChanged(scheme);
        _appTile?.OnColorSchemeChanged(scheme);
    }

    private void StopStatusItems()
    {
        foreach (var item in _statusItems.ToArray()) item.Remove();
        _statusItems.Clear();
        _statusWatcherMatch?.Dispose();
        _statusWatcherMatch = null;
        _hasStatusWatcher = false;
    }
}
