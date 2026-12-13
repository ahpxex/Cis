namespace Cis.Platform;

/// <summary>Whether the user lets the app post notifications (<see cref="INotifications"/>).</summary>
public enum NotificationAccess : byte
{
    /// <summary>The user hasn't been asked yet: <see cref="INotifications.RequestAccessAsync"/> asks.</summary>
    NotDetermined,

    /// <summary>The user said no (or turned them off in the system's settings): notifications posted don't show.</summary>
    Denied,

    /// <summary>The user lets the app post them.</summary>
    Granted,
}

/// <summary>A button of a notification (<see cref="Notification.Actions"/>), which the user may press rather than the notification itself.</summary>
/// <param name="Id">Which it is, as the app is told when it is pressed (<see cref="NotificationResponse.ActionId"/>).</param>
/// <param name="Title">What the button says.</param>
/// <param name="IsDestructive">Whether it destroys something (Delete): shown as such where the system has a look for it.</param>
public sealed record NotificationAction(string Id, string Title, bool IsDestructive = false);

/// <summary>A notification the app posts (<see cref="INotifications.PostAsync"/>), shown by the system outside the app's windows.</summary>
public sealed record Notification
{
    /// <param name="id">
    /// Which notification it is: posting another with the same one replaces it, and the app is told it when the user
    /// responds (<see cref="NotificationResponse.NotificationId"/>), even in a later run of the app.
    /// </param>
    /// <param name="title">The first line, in bold.</param>
    /// <exception cref="ArgumentException">The id is empty.</exception>
    public Notification(string id, string title)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentNullException.ThrowIfNull(title);
        Id = id;
        Title = title;
    }

    public string Id { get; }

    public string Title { get; }

    /// <summary>A line under the title; empty for none.</summary>
    public string Subtitle { get; init; } = "";

    /// <summary>The message.</summary>
    public string Body { get; init; } = "";

    /// <summary>Whether the system's notification sound plays as it shows.</summary>
    public bool PlaysSound { get; init; }

    /// <summary>
    /// When it shows: null for at once. A time already past shows it at once too. The system shows it at that time
    /// whether or not the app still runs, until it is removed (<see cref="INotifications.Remove"/>).
    /// </summary>
    public DateTimeOffset? DeliverAt { get; init; }

    /// <summary>
    /// Groups the app's notifications that belong together (one conversation's messages), which the system may show
    /// stacked; empty for the app's one group.
    /// </summary>
    public string Group { get; init; } = "";

    /// <summary>The buttons it offers, in order; the system may show only the first few (on macOS, behind an Options button past one).</summary>
    public IReadOnlyList<NotificationAction> Actions { get; init; } = [];
}

/// <summary>The user responded to one of the app's notifications: pressed it, or one of its buttons.</summary>
/// <param name="NotificationId">The notification's <see cref="Notification.Id"/>.</param>
/// <param name="ActionId">The <see cref="NotificationAction.Id"/> of the button pressed; null when the user pressed the notification itself.</param>
public sealed record NotificationResponse(string NotificationId, string? ActionId);

/// <summary>
/// Posts notifications the system shows outside the app's windows (on macOS, in Notification Center), with the user's
/// permission. Responses reach the application (<see cref="IApplication.OnNotificationResponse"/>), including one that
/// launched it. Called on the UI thread; the tasks complete there.
/// </summary>
public interface INotifications
{
    /// <summary>Whether the user lets the app post notifications, as the system says now.</summary>
    Task<NotificationAccess> GetAccessAsync();

    /// <summary>
    /// Asks the user to let the app post notifications, if they haven't been asked (the system asks once; later the
    /// answer can only be changed in its settings), and gives the answer.
    /// </summary>
    Task<NotificationAccess> RequestAccessAsync();

    /// <summary>
    /// Posts <paramref name="notification"/>, replacing one posted with the same id. Shows nothing while the user
    /// doesn't let the app post them. The task completes once the system has it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The system refused it (the task faults with it, saying why).</exception>
    Task PostAsync(Notification notification);

    /// <summary>Removes the notification with <paramref name="id"/>: from what the system shows, and from what it would show later.</summary>
    void Remove(string id);
}
