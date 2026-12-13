using Cis.Storage;
using Cis.Threading;
using Cis.UI;

namespace Cis.Todo;

/// <summary>
/// The reminders app: one window over a store, which is saved to <paramref name="storage"/> (if any) at most half a
/// second after a change, off the UI thread, and when the window closes; a save that fails is told in the window, with
/// a way to try again. With <paramref name="followClock"/>, the day moves on at midnight. Both are timed on the
/// platform's dispatcher, so on a test platform they follow the clock the test moves.
/// </summary>
public sealed class TodoApp(TodoStore store, TodoStorage? storage = null, bool followClock = false)
    : Application(app => CreateWindow(app.Dispatcher, store, storage, followClock))
{
    /// <summary>How long after a change the store is written, at most: what changes meanwhile goes with it.</summary>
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
        Window? window = null;
        AutoSave? save = null;
        Toast? told = null;
        if (storage is not null)
        {
            save = new AutoSave(dispatcher, storage.Path, () => TodoStorage.Serialize(store), SaveDelay, failure =>
            {
                Console.Error.WriteLine($"Couldn't save to {storage.Path}: {failure.Message}");
                // One notice at a time, while the window is there to show it: another failure meanwhile is the same trouble.
                if (window is not { IsOpen: true } || told is { IsClosed: false }) return;
                told = window.ShowToast(new Toast($"Couldn't save your reminders. {failure.Message}")
                {
                    Style = NoticeStyle.Error,
                    ActionText = "Try Again",
                    Action = () => save!.Flush(),
                });
            });
        }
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
        window = TodoWindow.Create(view, onClosed: () =>
        {
            clock?.Dispose();
            save?.Dispose();
        });
        return window;
    }
}
