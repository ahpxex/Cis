using Cis.Threading;
using Cis.UI;

namespace Cis.Todo;

/// <summary>
/// The reminders app: one window over a store, which is saved to <paramref name="storage"/> (if any) half a second
/// after it last changed and when the window closes. With <paramref name="followClock"/>, the day moves on at midnight.
/// </summary>
/// <param name="schedule">Runs an action after a delay on the UI thread, for saving: the UI thread's dispatcher
/// unless given (tests give one on a clock they move).</param>
public sealed class TodoApp(TodoStore store, TodoStorage? storage = null, bool followClock = false,
    Func<TimeSpan, Action, IDisposable>? schedule = null)
    : Application(() => CreateWindow(store, storage, followClock, schedule))
{
    /// <summary>How long after the last change the store is written.</summary>
    public static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(0.5);

    public TodoStore Store => store;

    private static Window CreateWindow(TodoStore store, TodoStorage? storage, bool followClock,
        Func<TimeSpan, Action, IDisposable>? schedule)
    {
        var view = new TodoView(store);
        var saver = storage is null ? null : new Saver(store, storage, SaveDelay, schedule ?? Dispatcher.UIThread.PostDelayed);
        IDisposable? clock = null;
        if (followClock)
        {
            // Checked each minute rather than timed for midnight, so a Mac waking from sleep catches up within one.
            clock = Dispatcher.UIThread.StartTimer(TimeSpan.FromMinutes(1), () =>
            {
                var today = DateOnly.FromDateTime(DateTime.Now);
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
