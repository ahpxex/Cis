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

/// <summary>How pressing a notification is (<see cref="Notification.Urgency"/>).</summary>
public enum NotificationUrgency : byte
{
    /// <summary>Of no hurry: it goes to the system's list of notifications without a banner, the screen stays dark, and no sound plays.</summary>
    Low,

    /// <summary>As the user's settings have the app's notifications show.</summary>
    Normal,

    /// <summary>
    /// The user should see it now: it stays on screen until they answer it, or shows through their Do Not Disturb, as far as the
    /// system and their settings let the app (see <see cref="Notification.Urgency"/>).
    /// </summary>
    High,
}

/// <summary>A field in a notification the user can type an answer into (<see cref="Notification.Reply"/>).</summary>
/// <param name="Id">Which it is, as the app is told with the answer (<see cref="NotificationResponse.ActionId"/>): unlike any of the notification's buttons'.</param>
/// <param name="Title">What the button that sends the answer says (Reply), and the one that opens the field where the system hides it until then.</param>
/// <param name="Placeholder">What the field shows while empty; empty for nothing.</param>
public sealed record NotificationReply(string Id, string Title, string Placeholder = "");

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

    /// <summary>
    /// A field to answer in, before the buttons; null for none. Shown on macOS and Windows, and on Linux by desktops whose
    /// notifications have one (KDE Plasma). Where they don't (GNOME), it is a button: pressed, the app is told its id with
    /// no text (<see cref="NotificationResponse.Text"/> null), and asks for the answer in a window of its own.
    /// </summary>
    public NotificationReply? Reply { get; init; }

    /// <summary>
    /// The full path of a picture shown with the message, a PNG or JPEG file; null for none. The system reads it as the
    /// notification is posted or shown, so it stays there until then. One that can't be read leaves the notification
    /// without its picture. The system scales it down; Windows shows none of more than 3 MB. Not shown in a Linux sandbox.
    /// </summary>
    public string? ImagePath { get; init; }

    /// <summary>
    /// How pressing it is; <see cref="NotificationUrgency.Normal"/> by default. High is a time-sensitive notification on
    /// macOS, which only an app signed with that entitlement may post (for another it is a normal one); an urgent one on
    /// Windows 11 (a normal one before); and a critical one on Linux, which stays until the user dismisses it.
    /// </summary>
    public NotificationUrgency Urgency { get; init; } = NotificationUrgency.Normal;

    /// <summary>Checks what the platforms count on: the picture's path is a full one, and the ids of its buttons and reply differ and aren't empty.</summary>
    /// <exception cref="ArgumentException">They don't hold.</exception>
    public void Validate()
    {
        if (ImagePath is { } path && !Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" isn't a full path to a picture.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var action in Actions) Check(action.Id);
        if (Reply is { } reply) Check(reply.Id);

        void Check(string id)
        {
            if (string.IsNullOrEmpty(id)) throw new ArgumentException($"A button or reply of notification \"{Id}\" has no id.");
            if (!ids.Add(id)) throw new ArgumentException($"Notification \"{Id}\" has two buttons with the id \"{id}\".");
        }
    }
}

/// <summary>The user responded to one of the app's notifications: pressed it or one of its buttons, or answered it in its field.</summary>
/// <param name="NotificationId">The notification's <see cref="Notification.Id"/>.</param>
/// <param name="ActionId">
/// The <see cref="NotificationAction.Id"/> of the button pressed, or the <see cref="NotificationReply.Id"/> of the field
/// answered; null when the user pressed the notification itself.
/// </param>
/// <param name="Text">
/// What the user typed into the notification's field; null for any other response, and where the system has no field and
/// the reply was a button (<see cref="Notification.Reply"/>).
/// </param>
public sealed record NotificationResponse(string NotificationId, string? ActionId, string? Text = null);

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
    /// <exception cref="ArgumentException">It isn't one the system can show (<see cref="Notification.Validate"/>).</exception>
    /// <exception cref="InvalidOperationException">The system refused it (the task faults with it, saying why).</exception>
    Task PostAsync(Notification notification);

    /// <summary>Removes the notification with <paramref name="id"/>: from what the system shows, and from what it would show later.</summary>
    void Remove(string id);
}
