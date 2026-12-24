using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// Posts notifications the system shows outside the app's windows (on macOS, in Notification Center), with the user's
/// permission (<see cref="IPlatform.Notifications"/>). The user's responses reach the app through
/// <see cref="Application.NotificationResponded"/>, including one that launched it. Where the app can't post any
/// (<see cref="IsAvailable"/> false: on macOS, outside an app bundle), permission reads as denied and posting shows
/// nothing. Used on the UI thread.
/// </summary>
public sealed class NotificationCenter
{
    private readonly Application _app;

    internal NotificationCenter(Application app) => _app = app;

    private INotifications? Platform => _app.LaunchedPlatform?.Notifications;

    /// <summary>Whether the app can post notifications here; false before it launched.</summary>
    public bool IsAvailable => Platform is not null;

    /// <summary>Whether the user lets the app post notifications, as the system says now: denied where it can't post any.</summary>
    public Task<NotificationAccess> GetAccessAsync() =>
        Platform?.GetAccessAsync() ?? Task.FromResult(NotificationAccess.Denied);

    /// <summary>
    /// Asks the user to let the app post notifications, if they haven't been asked (the system asks once), and gives
    /// the answer: best asked when the user does something a notification follows (sets a reminder), not at launch.
    /// </summary>
    public Task<NotificationAccess> RequestAccessAsync() =>
        Platform?.RequestAccessAsync() ?? Task.FromResult(NotificationAccess.Denied);

    /// <summary>
    /// Posts <paramref name="notification"/>, replacing one posted with the same id: shown at once or at its
    /// <see cref="Notification.DeliverAt"/>, while the user lets the app post them; nothing where it can't.
    /// </summary>
    /// <exception cref="ArgumentException">It isn't one the systems can show (<see cref="Notification.Validate"/>).</exception>
    public Task PostAsync(Notification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        notification.Validate();
        return Platform?.PostAsync(notification) ?? Task.CompletedTask;
    }

    /// <summary>Removes the notification with <paramref name="id"/>, shown or still to show.</summary>
    public void Remove(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        Platform?.Remove(id);
    }
}
