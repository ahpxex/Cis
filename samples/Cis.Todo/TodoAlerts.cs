using Cis.Platform;
using Cis.Reactive;
using Cis.UI;

namespace Cis.Todo;

/// <summary>
/// The notifications the app leaves with the system: one for each reminder not done whose day is still to come (or is
/// today, before <see cref="AlertTime"/>), shown at that time on its day whether or not the app runs, with a button
/// that ticks it off (<see cref="DoneAction"/>). Kept in step with the reminders as they change: a title or day changed
/// posts it again (the system replaces one with the same id), one done, deleted or past is taken back. Permission is
/// asked once, the first time there is one to post.
/// </summary>
public sealed class TodoAlerts : IDisposable
{
    /// <summary>When on its day a reminder's notification shows.</summary>
    public static readonly TimeOnly AlertTime = new(9, 0);

    /// <summary>The id of the notification's button that marks its reminder completed.</summary>
    public const string DoneAction = "done";

    private const string IdPrefix = "reminder-";

    private readonly NotificationCenter _center;
    private readonly TodoStore _store;
    // What is posted, by id, as last posted.
    private readonly Dictionary<string, Notification> _posted = [];
    private readonly Effect _effect;
    private Task<NotificationAccess>? _access;

    public TodoAlerts(NotificationCenter center, TodoStore store)
    {
        _center = center;
        _store = store;
        _effect = new Effect(Update);
    }

    /// <summary>The notification's id for <paramref name="reminder"/>.</summary>
    public static string IdOf(Reminder reminder) => $"{IdPrefix}{reminder.Id}";

    /// <summary>The reminder a notification of these is for, if it is still in the store.</summary>
    public Reminder? ReminderOf(string notificationId)
    {
        if (!notificationId.StartsWith(IdPrefix, StringComparison.Ordinal)) return null;
        foreach (var reminder in _store.Reminders.Peek())
        {
            if (IdOf(reminder) == notificationId) return reminder;
        }
        return null;
    }

    /// <summary>When the notification for a reminder due on <paramref name="day"/> shows, in local time.</summary>
    public static DateTimeOffset AlertOn(DateOnly day)
    {
        var local = day.ToDateTime(AlertTime);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }

    private void Update()
    {
        // The day read so that a new one takes back the notifications whose time passed.
        _ = _store.Today.Value;
        var now = _store.Now;
        var wanted = new Dictionary<string, Notification>();
        foreach (var reminder in _store.Reminders)
        {
            if (reminder.IsDone || reminder.IsBlank || reminder.Due.Value is not { } due) continue;
            var at = AlertOn(due);
            if (at <= now) continue;
            var id = IdOf(reminder);
            wanted[id] = new Notification(id, reminder.Title.Value)
            {
                Body = reminder.List.Name.Value,
                DeliverAt = at,
                PlaysSound = true,
                Group = "reminders",
                Actions = [new NotificationAction(DoneAction, "Mark as Completed")],
            };
        }
        foreach (var id in _posted.Keys.Where(id => !wanted.ContainsKey(id)).ToList())
        {
            _posted.Remove(id);
            _center.Remove(id);
        }
        foreach (var (id, notification) in wanted)
        {
            if (_posted.TryGetValue(id, out var posted) && Same(posted, notification)) continue;
            _posted[id] = notification;
            _ = PostAsync(notification);
        }
    }

    private static bool Same(Notification a, Notification b) => (a.Title, a.Body, a.DeliverAt) == (b.Title, b.Body, b.DeliverAt);

    private async Task PostAsync(Notification notification)
    {
        try
        {
            _access ??= AskAsync();
            if (await _access != NotificationAccess.Granted) return;
            // Changed or taken back while permission was asked: what is wanted now is posted instead, or nothing.
            if (!_posted.TryGetValue(notification.Id, out var current) || current != notification) return;
            await _center.PostAsync(notification);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Couldn't schedule the notification for \"{notification.Title}\": {ex.Message}");
        }
    }

    private async Task<NotificationAccess> AskAsync()
    {
        var access = await _center.GetAccessAsync();
        return access == NotificationAccess.NotDetermined ? await _center.RequestAccessAsync() : access;
    }

    /// <summary>Stops following the reminders. What is posted stays with the system: it shows at its time all the same.</summary>
    public void Dispose() => _effect.Dispose();
}
