using Cis.Platform;
using Cis.Reactive;
using Cis.Threading;
using Cis.UI;
using static Cis.Reactive.Reactive;

namespace Cis.Todo;

/// <summary>
/// The notifications the app leaves with the system: one for each reminder not done whose day is still to come (or is
/// today, before <see cref="AlertTime"/>), shown at that time on its day whether or not the app runs, with a button
/// that ticks it off (<see cref="DoneAction"/>). Kept in step with the reminders as they change: a title or day changed
/// posts it again (the system replaces one with the same id), one done, deleted or past is taken back. Permission is
/// asked once, the first time there is one to post.
/// </summary>
/// <remarks>
/// A change costs what it touched, however many reminders there are: each reminder has an effect of its own that only
/// notes the reminder changed, and what the notes name is settled together once changes stop for <see cref="Settle"/>
/// (typing a title posts once, with the title typed). Only reminders coming or going, and a new day, look through all
/// of them, as the store's own counts do.
/// </remarks>
public sealed class TodoAlerts : IDisposable
{
    /// <summary>When on its day a reminder's notification shows.</summary>
    public static readonly TimeOnly AlertTime = new(9, 0);

    /// <summary>How long after the last change the notifications it touched are posted or taken back.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    /// <summary>The id of the notification's button that marks its reminder completed.</summary>
    public const string DoneAction = "done";

    private const string IdPrefix = "reminder-";

    private readonly NotificationCenter _center;
    private readonly TodoStore _store;
    private readonly TimeProvider _time;
    private readonly DispatcherTimer _settle;
    private readonly IDisposable _following;
    private readonly Effect _day;
    // Each reminder in the store, with the effect that notes when what its notification shows changed.
    private readonly Dictionary<Reminder, Effect> _watched = [];
    // The reminders changed since the last settling, still to post or take back.
    private readonly HashSet<Reminder> _changed = [];
    // What is posted, by id, as last posted.
    private readonly Dictionary<string, Notification> _posted = [];
    // Kept for settling who came and went.
    private readonly HashSet<Reminder> _present = [];
    private readonly List<Reminder> _gone = [];
    private bool _comeOrGone = true;
    private Task<NotificationAccess>? _access;

    /// <param name="center">Where the notifications go.</param>
    /// <param name="store">The reminders.</param>
    /// <param name="dispatcher">Whose clock times the settling and says what time, and which time zone, it is.</param>
    public TodoAlerts(NotificationCenter center, TodoStore store, Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(center);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(dispatcher);
        _center = center;
        _store = store;
        _time = dispatcher.Time;
        _settle = dispatcher.CreateTimer(SettleChanges);
        _following = store.Reminders.Follow(OnRemindersChanged);
        // A new day takes back the notifications whose time passed.
        _day = new Effect(() =>
        {
            _ = _store.Today.Value;
            foreach (var reminder in _watched.Keys) _changed.Add(reminder);
            _settle.Start(Settle);
        });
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

    /// <summary>When the notification for a reminder due on <paramref name="day"/> shows, in the clock's local time.</summary>
    public DateTimeOffset AlertOn(DateOnly day)
    {
        var local = day.ToDateTime(AlertTime);
        return new DateTimeOffset(local, _time.LocalTimeZone.GetUtcOffset(local));
    }

    private void OnRemindersChanged(ListChange change)
    {
        // Told in the middle of the change: noted here, looked at once it settles.
        if (change.Kind == ListChangeKind.Moved) return;
        _comeOrGone = true;
        _settle.Start(Settle);
    }

    private void Watch(Reminder reminder) =>
        _watched.Add(reminder, new Effect(() =>
        {
            _ = reminder.Title.Value;
            _ = reminder.Due.Value;
            _ = reminder.Completed.Value;
            _ = reminder.List.Name.Value;
            _changed.Add(reminder);
            _settle.Start(Settle);
        }));

    private void SettleChanges()
    {
        // Effects made here belong to no block: they last until their reminder goes or the alerts are disposed.
        Detached(this, static self =>
        {
            if (self._comeOrGone) self.SettleWhoCameAndWent();
            var now = self._time.GetUtcNow();
            foreach (var reminder in self._changed) self.SettleOne(reminder, now);
            self._changed.Clear();
            // Watching the reminders that came noted them changed, and they were settled with the rest.
            self._settle.Stop();
        });
    }

    private void SettleWhoCameAndWent()
    {
        _comeOrGone = false;
        _present.Clear();
        foreach (var reminder in _store.Reminders.Peek())
        {
            _present.Add(reminder);
            if (!_watched.ContainsKey(reminder)) Watch(reminder);
        }
        foreach (var reminder in _watched.Keys)
        {
            if (!_present.Contains(reminder)) _gone.Add(reminder);
        }
        foreach (var reminder in _gone)
        {
            _watched.Remove(reminder, out var effect);
            effect!.Dispose();
            _changed.Remove(reminder);
            TakeBack(IdOf(reminder));
        }
        _gone.Clear();
        _present.Clear();
    }

    private void SettleOne(Reminder reminder, DateTimeOffset now)
    {
        var id = IdOf(reminder);
        var at = reminder.Due.Peek() is { } due ? AlertOn(due) : (DateTimeOffset?)null;
        if (at is null || at <= now || reminder.Completed.Peek() is not null || string.IsNullOrWhiteSpace(reminder.Title.Peek()))
        {
            TakeBack(id);
            return;
        }
        var notification = new Notification(id, reminder.Title.Peek())
        {
            Body = reminder.List.Name.Peek(),
            DeliverAt = at.Value,
            PlaysSound = true,
            Group = "reminders",
            Actions = [new NotificationAction(DoneAction, "Mark as Completed")],
        };
        if (_posted.TryGetValue(id, out var posted) && Same(posted, notification)) return;
        _posted[id] = notification;
        _ = PostAsync(notification);
    }

    private void TakeBack(string id)
    {
        if (_posted.Remove(id)) _center.Remove(id);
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

    /// <summary>
    /// Stops following the reminders, first posting or taking back what changes not yet settled touched. What is
    /// posted stays with the system: it shows at its time all the same.
    /// </summary>
    public void Dispose()
    {
        if (_settle.IsScheduled) SettleChanges();
        _settle.Dispose();
        _following.Dispose();
        _day.Dispose();
        foreach (var effect in _watched.Values) effect.Dispose();
        _watched.Clear();
    }
}
