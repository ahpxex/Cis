using Cis.Threading;
using Cis.UI;

namespace Cis.Todo;

/// <summary>
/// The reminders app: one window over a store, which is saved to <paramref name="storage"/> (if any) half a second
/// after it last changed and when the window closes. With <paramref name="followClock"/>, the day moves on at midnight.
/// Both are timed on the platform's dispatcher, so on a test platform they follow the clock the test moves.
/// </summary>
public sealed class TodoApp(TodoStore store, TodoStorage? storage = null, bool followClock = false)
    : Application(app => CreateWindow(app.Dispatcher, store, storage, followClock))
{
    /// <summary>How long after the last change the store is written.</summary>
    public static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(0.5);

    /// <summary>How often the day is checked, with <c>followClock</c>.</summary>
    public static readonly TimeSpan DayCheckInterval = TimeSpan.FromMinutes(1);

    public TodoStore Store => store;

    protected override void OnStarted()
    {
        Icon = AppIcon.Load();
        base.OnStarted();
    }

    private static Window CreateWindow(Dispatcher dispatcher, TodoStore store, TodoStorage? storage, bool followClock)
    {
        var view = new ViewState(store);
        var saver = storage is null ? null : new Saver(store, storage, SaveDelay, dispatcher);
        IDisposable? clock = null;
        if (followClock)
        {
            // Checked each minute rather than timed for midnight, so a Mac waking from sleep catches up within one.
            clock = dispatcher.StartTimer(DayCheckInterval, () =>
            {
                var today = DateOnly.FromDateTime(dispatcher.Time.GetLocalNow().DateTime);
                if (store.Today.Peek() != today) store.Today.Value = today;
            });
        }
        return TodoWindow.Create(view, onClosed: () =>
        {
            clock?.Dispose();
            saver?.Dispose();
        });
    }
}
