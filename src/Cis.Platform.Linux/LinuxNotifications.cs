using System.Globalization;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The app's notifications on Linux: through the desktop's notification server (<c>org.freedesktop.Notifications</c>,
/// which GNOME Shell, KDE Plasma, mako, dunst and others serve) when the app runs outside a sandbox, through the desktop
/// portal's Notification interface in one (Flatpak, Snap) or when there is no server but a portal (see the remarks).
/// </summary>
/// <remarks>
/// <para>
/// The server comes first outside a sandbox: it shows every app's notifications, while the portal shows those of an
/// app it can name (a sandboxed one, or one started by the desktop as a systemd unit of its app id) and may otherwise
/// drop the app's buttons or refuse it. In a sandbox the portal is the way to the server, the server's name not being
/// let through.
/// </para>
/// <para>
/// Access is <see cref="NotificationAccess.Granted"/> where either is there: neither asks the user first, who can turn
/// an app's notifications off in the desktop's settings (and the server then shows none, without telling the app).
/// Where neither is, it is <see cref="NotificationAccess.Denied"/> and what is posted shows nowhere, as the contract
/// has it for an app the user doesn't let post.
/// </para>
/// <para>
/// A notification to show later (<see cref="Notification.DeliverAt"/>) waits in the app for its time: neither the
/// server nor the portal holds one back, so it shows only if the app still runs then, unlike on macOS and Windows.
/// And the server tells only the connection that posted it which button was pressed: a response comes while the app
/// that posted runs, not to a later run.
/// </para>
/// <para>
/// With the server, the notification's buttons are its actions (<c>action-N</c>, the notification itself
/// <c>default</c>), shown where the server has the <c>actions</c> capability; the subtitle is the body's first line,
/// the server having no place for one; the sound is the theme's <c>message-new-instant</c>, or none
/// (<c>suppress-sound</c>); the desktop entry is <see cref="LinuxApp.Id"/>, for the app's name and icon. With the
/// portal, the actions are <c>app.cis-default</c> and <c>app.cis-action</c> with the button's index as target.
/// </para>
/// <para>
/// A reply (<see cref="Notification.Reply"/>) is a field where the server has KDE Plasma's <c>inline-reply</c>, and a
/// button before the others elsewhere and with the portal, which tells no text. The picture is the <c>image-path</c>
/// hint; a sandboxed app's file is none the portal could open by its path, so there is none there. The urgency is the
/// server's hint of that name, and the portal's priority. The server says when the user dismissed one; the portal doesn't.
/// </para>
/// </remarks>
internal sealed class LinuxNotifications : INotifications, IDisposable
{
    private const string DefaultKey = "default";
    private const string ActionKeyPrefix = "action-";
    private const string ReplyKey = "reply";
    private const string PortalDefaultAction = "app.cis-default";
    private const string PortalAction = "app.cis-action";

    private readonly DesktopHost _host;

    // The backend, opened as first needed; null where neither is.
    private Task<Backend?>? _backend;

    // What the server shows of the app's, by the app's id and by the server's.
    private readonly Dictionary<string, Shown> _shown = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, string> _byServerId = [];

    // What the portal shows of the app's, by its id.
    private readonly Dictionary<string, Notification> _shownByPortal = new(StringComparer.Ordinal);

    // Notifications waiting in the app for their time, by id.
    private readonly Dictionary<string, IDisposable> _scheduled = new(StringComparer.Ordinal);

    // The token the server handed for the action about to be told, by the server's id.
    private readonly Dictionary<uint, string> _tokens = [];

    // The server's ids the user responded to: servers close those as dismissed too.
    private readonly HashSet<uint> _responded = [];

    private bool _disposed;

    public LinuxNotifications(DesktopHost host) => _host = host;

    public async Task<NotificationAccess> GetAccessAsync()
    {
        _host.Dispatcher.VerifyAccess();
        return await BackendAsync().ConfigureAwait(true) is null ? NotificationAccess.Denied : NotificationAccess.Granted;
    }

    public Task<NotificationAccess> RequestAccessAsync() => GetAccessAsync();

    public async Task PostAsync(Notification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        notification.Validate();
        _host.Dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        Unschedule(notification.Id);
        if (notification.DeliverAt is { } at && at - _host.Dispatcher.Time.GetUtcNow() is { Ticks: > 0 } wait)
        {
            // Waits in the app (see the remarks): the task completes now, as the system's would once it has it.
            _scheduled[notification.Id] = _host.Dispatcher.PostDelayed(wait, () =>
            {
                _scheduled.Remove(notification.Id);
                if (_disposed) return;
                _host.Dispatcher.Observe(ShowLoggedAsync(notification));
            });
            return;
        }
        await ShowAsync(notification).ConfigureAwait(true);
    }

    public void Remove(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        _host.Dispatcher.VerifyAccess();
        Unschedule(id);
        if (_shown.Remove(id, out var shown))
        {
            _byServerId.Remove(shown.ServerId);
            if (_backend is { IsCompletedSuccessfully: true, Result.Server: { } server })
                _host.Dispatcher.Observe(Logged(server.CloseAsync(shown.ServerId), "The notification can't be closed"));
        }
        if (_shownByPortal.Remove(id) && _backend is { IsCompletedSuccessfully: true, Result.Portal: { } portal })
            _host.Dispatcher.Observe(Logged(portal.RemoveAsync(id), "The notification can't be removed"));
    }

    /// <summary>Stops listening and drops what waits for its time; what the server shows stays.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var scheduled in _scheduled.Values) scheduled.Dispose();
        _scheduled.Clear();
        if (_backend is { IsCompletedSuccessfully: true, Result: { } backend })
        {
            backend.Server?.Dispose();
            backend.Portal?.Dispose();
        }
    }

    private void Unschedule(string id)
    {
        if (_scheduled.Remove(id, out var scheduled)) scheduled.Dispose();
    }

    private async Task ShowLoggedAsync(Notification notification)
    {
        try
        {
            await ShowAsync(notification).ConfigureAwait(true);
        }
        catch (InvalidOperationException e)
        {
            _host.Log("A notification due now can't be shown", e);
        }
    }

    private async Task ShowAsync(Notification notification)
    {
        if (await BackendAsync().ConfigureAwait(true) is not { } backend || _disposed) return;
        try
        {
            if (backend.Server is { } server) await ShowWithServerAsync(server, notification).ConfigureAwait(true);
            else await ShowWithPortalAsync(backend.Portal!, notification).ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            throw new InvalidOperationException($"The desktop refused the notification: {e.ErrorMessage ?? e.ErrorName}", e);
        }
    }

    private async Task ShowWithServerAsync(FreedesktopNotifications server, Notification notification)
    {
        var actions = new List<(string, string)>();
        if (server.HasActions)
        {
            // The default action makes the notification itself pressable; servers don't show it as a button.
            actions.Add((DefaultKey, ""));
            if (notification.Reply is { } reply) actions.Add((server.HasInlineReply ? FreedesktopNotifications.InlineReplyKey : ReplyKey, reply.Title));
            for (var i = 0; i < notification.Actions.Count; i++)
                actions.Add((ActionKeyPrefix + i.ToString(CultureInfo.InvariantCulture), notification.Actions[i].Title));
        }
        var hints = new List<KeyValuePair<string, DBusValue>>
        {
            KeyValuePair.Create("desktop-entry", DBusValue.String(LinuxApp.Id)),
            PlaysSound(notification)
                ? KeyValuePair.Create("sound-name", DBusValue.String("message-new-instant"))
                : KeyValuePair.Create("suppress-sound", DBusValue.Boolean(true)),
            // 0, 1 and 2: low, normal and critical.
            KeyValuePair.Create("urgency", DBusValue.Byte((byte)notification.Urgency)),
        };
        if (notification.ImagePath is { } image) hints.Add(KeyValuePair.Create("image-path", DBusValue.String(new Uri(image).AbsoluteUri)));
        if (notification.Reply is { } field && server.HasInlineReply)
        {
            hints.Add(KeyValuePair.Create("x-kde-reply-submit-button-text", DBusValue.String(field.Title)));
            if (field.Placeholder.Length > 0) hints.Add(KeyValuePair.Create("x-kde-reply-placeholder-text", DBusValue.String(field.Placeholder)));
        }
        var replaces = _shown.TryGetValue(notification.Id, out var old) ? old.ServerId : 0;
        var body = notification.Subtitle.Length == 0 ? notification.Body
            : notification.Body.Length == 0 ? notification.Subtitle
            : notification.Subtitle + "\n" + notification.Body;
        var id = await server.NotifyAsync(new FreedesktopNotification
        {
            AppName = LinuxApp.Name,
            Summary = notification.Title,
            Body = body,
            ReplacesId = replaces,
            Actions = actions,
            Hints = hints,
        }).ConfigureAwait(true);
        if (_shown.Remove(notification.Id, out var replaced)) _byServerId.Remove(replaced.ServerId);
        // The same id may be another's now if the server reused it: that one is gone.
        if (_byServerId.Remove(id, out var previous)) _shown.Remove(previous);
        _shown[notification.Id] = new Shown(id, notification);
        _byServerId[id] = notification.Id;
        _responded.Remove(id);
    }

    private static bool PlaysSound(Notification notification) => notification.PlaysSound && notification.Urgency != NotificationUrgency.Low;

    private async Task ShowWithPortalAsync(PortalNotifications portal, Notification notification)
    {
        var body = notification.Subtitle.Length == 0 ? notification.Body
            : notification.Body.Length == 0 ? notification.Subtitle
            : notification.Subtitle + "\n" + notification.Body;
        var entries = new List<KeyValuePair<string, DBusValue>>
        {
            KeyValuePair.Create("title", DBusValue.String(notification.Title)),
            KeyValuePair.Create("body", DBusValue.String(body)),
            KeyValuePair.Create("default-action", DBusValue.String(PortalDefaultAction)),
            KeyValuePair.Create("priority", DBusValue.String(notification.Urgency switch
            {
                NotificationUrgency.Low => "low",
                NotificationUrgency.High => "urgent",
                _ => "normal",
            })),
        };
        var buttons = new List<DBusValue>();
        // The reply shows before the buttons, its index after theirs.
        if (notification.Reply is { } reply) buttons.Add(Button(reply.Title, notification.Actions.Count));
        for (var i = 0; i < notification.Actions.Count; i++) buttons.Add(Button(notification.Actions[i].Title, i));
        if (buttons.Count > 0) entries.Add(KeyValuePair.Create("buttons", DBusValue.Array("a{sv}", [.. buttons])));
        // The sound is said from version 2 on; version 1 plays the server's own, or none.
        if (portal.Version >= 2) entries.Add(KeyValuePair.Create("sound", PlaysSound(notification) ? DBusValue.String("default") : DBusValue.String("silent")));
        await portal.AddAsync(notification.Id, entries).ConfigureAwait(true);
        _shownByPortal[notification.Id] = notification;

        static DBusValue Button(string title, int index) => DBusValue.Dictionary(
            KeyValuePair.Create("label", DBusValue.String(title)),
            KeyValuePair.Create("action", DBusValue.String(PortalAction)),
            // The dictionary puts each value in its variant: the target is a u in one.
            KeyValuePair.Create("target", DBusValue.UInt32((uint)index)));
    }

    /// <summary>The backend, opened once: the server outside a sandbox where there is one, the portal otherwise (see the remarks).</summary>
    private Task<Backend?> BackendAsync() => _backend ??= OpenBackendAsync();

    private async Task<Backend?> OpenBackendAsync()
    {
        var services = await _host.ServicesAsync().ConfigureAwait(true);
        if (_host.Bus is not { } bus) return null;
        if (!_host.IsSandboxed && services.HasNotificationServer)
        {
            try
            {
                var server = await FreedesktopNotifications.OpenAsync(bus).ConfigureAwait(true);
                server.ActionInvoked += OnServerAction;
                server.ActivationToken += (id, token) => _tokens[id] = token;
                server.Closed += OnServerClosed;
                server.Replied += OnServerReplied;
                return new Backend(server, null);
            }
            catch (DBusException e)
            {
                _host.Log("The desktop's notification server can't be reached", e);
            }
        }
        if (services.Notification is null) return null;
        try
        {
            if (await PortalNotifications.OpenAsync(bus).ConfigureAwait(true) is not { } portal) return null;
            portal.ActionInvoked += OnPortalAction;
            return new Backend(null, portal);
        }
        catch (DBusException e)
        {
            _host.Log("The desktop portal's notifications can't be reached", e);
            return null;
        }
    }

    private void OnServerAction(uint serverId, string key)
    {
        if (_disposed || !_byServerId.TryGetValue(serverId, out var id) || !_shown.TryGetValue(id, out var shown)) return;
        _tokens.Remove(serverId, out var token);
        string? action;
        if (key == DefaultKey)
        {
            action = null;
        }
        else if (key == ReplyKey && shown.Notification.Reply is { } reply)
        {
            action = reply.Id;
        }
        else if (key.StartsWith(ActionKeyPrefix, StringComparison.Ordinal)
            && int.TryParse(key.AsSpan(ActionKeyPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            && index < shown.Notification.Actions.Count)
        {
            action = shown.Notification.Actions[index].Id;
        }
        else
        {
            return;
        }
        _responded.Add(serverId);
        _host.RespondToNotification(new NotificationResponse(id, action), token);
    }

    private void OnServerReplied(uint serverId, string text)
    {
        if (_disposed || !_byServerId.TryGetValue(serverId, out var id) || !_shown.TryGetValue(id, out var shown)
            || shown.Notification.Reply is not { } reply)
        {
            return;
        }
        _tokens.Remove(serverId, out var token);
        _responded.Add(serverId);
        _host.RespondToNotification(new NotificationResponse(id, reply.Id, text), token);
    }

    private void OnServerClosed(uint serverId, FreedesktopCloseReason reason)
    {
        _tokens.Remove(serverId);
        var responded = _responded.Remove(serverId);
        if (!_byServerId.Remove(serverId, out var id)) return;
        _shown.Remove(id);
        if (reason == FreedesktopCloseReason.Dismissed && !responded && !_disposed) _host.DismissNotification(id);
    }

    private void OnPortalAction(string id, string action, DBusValue parameter)
    {
        if (_disposed || !_shownByPortal.TryGetValue(id, out var notification)) return;
        string? actionId;
        if (action == PortalDefaultAction) actionId = null;
        else if (action == PortalAction && Index(parameter) is { } index && index < notification.Actions.Count) actionId = notification.Actions[index].Id;
        else if (action == PortalAction && Index(parameter) == notification.Actions.Count && notification.Reply is { } reply) actionId = reply.Id;
        else return;
        _host.RespondToNotification(new NotificationResponse(id, actionId), null);
    }

    /// <summary>The button's index from the action's parameter (its target; default for none).</summary>
    private static int? Index(DBusValue parameter)
    {
        if (parameter.IsDefault) return null;
        var target = parameter.WithoutVariants();
        return target.Signature == "u" && target.AsUInt32() <= int.MaxValue ? (int)target.AsUInt32() : null;
    }

    private async Task Logged(Task work, string what)
    {
        try
        {
            await work.ConfigureAwait(true);
        }
        catch (DBusException e)
        {
            _host.Log(what, e);
        }
    }

    private sealed record Backend(FreedesktopNotifications? Server, PortalNotifications? Portal);

    private sealed record Shown(uint ServerId, Notification Notification);
}
