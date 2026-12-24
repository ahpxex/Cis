using System.Globalization;
using Cis.Platform;
using Cis.Reactive;
using Cis.Storage;
using Cis.UI;

namespace Cis.Todo;

/// <summary>
/// The reminders app: one window over a store, which is saved to <paramref name="storage"/> (if any) at most half a
/// second after a change, off the UI thread, and when the window closes; a save that fails is told in the window, with
/// a way to try again. With <paramref name="followClock"/>, the day moves on at midnight. Both are timed on the
/// platform's dispatcher, so on a test platform they follow the clock the test moves.
/// </summary>
/// <remarks>
/// Outside its window: the menu bar's commands (<see cref="TodoMenus"/>) act on what the window shows, the Dock icon's
/// badge counts the reminders for today (overdue included) and its menu ticks them off, as the item at the right of the
/// menu bar does while it is shown (<see cref="ShowsToday"/>), and with <paramref name="alerts"/> each reminder due on a
/// day to come is left with the system as a notification (<see cref="TodoAlerts"/>), whose button ticks it off and
/// which, pressed, shows it in the window.
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "An app ends with the platform's run, not when disposed: its alerts and menu bar item stop following the store as it exits (OnExiting).")]
public sealed class TodoApp(TodoStore store, TodoStorage? storage = null, bool followClock = false, bool alerts = false)
    : Application(app => ((TodoApp)app).CreateWindow())
{
    // What the window open shows: what the menu bar's commands act on; null while none is open.
    private readonly Signal<ViewState?> _view = new(null);
    private TodoAlerts? _alerts;
    private StatusItem? _todayItem;
    private Effect? _showingToday;
    private readonly Signal<bool> _quickAdd = new(false);
    private GlobalShortcut? _quickAddShortcut;
    private Window? _quickAddPanel;

    /// <summary>How long after a change the store is written, at most: what changes meanwhile goes with it.</summary>
    public static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(0.5);

    /// <summary>How often the day is checked, with <c>followClock</c>.</summary>
    public static readonly TimeSpan DayCheckInterval = TimeSpan.FromMinutes(1);

    public TodoStore Store => store;

    /// <summary>
    /// Whether today's reminders are also at the right of the menu bar (their count, and a menu that ticks them off),
    /// for this run: View &gt; Show Today in Menu Bar (in Notification Area on Windows) turns it on and off. Off at launch.
    /// </summary>
    public Signal<bool> ShowsToday { get; } = new(false);

    /// <summary>The shortcut that adds a reminder from anywhere while <see cref="QuickAdd"/> is on: Control-Option-Space.</summary>
    public static readonly KeyGesture QuickAddShortcut = new(Key.Space, KeyModifiers.Control | KeyModifiers.Alt);

    /// <summary>
    /// Whether <see cref="QuickAddShortcut"/> adds a reminder wherever the user is, in a panel over whatever app they
    /// work in (<see cref="QuickAddPanel"/>), for this run: View &gt; Quick Add from Anywhere turns it on and off
    /// (<see cref="SetQuickAdd"/>). Off at launch.
    /// </summary>
    public bool QuickAdd => _quickAdd.Value;

    /// <summary>Whether the window shows where the app's updates stand (<see cref="UpdateDialogs"/>): Check for Updates… sets it.</summary>
    public Signal<bool> ShowingUpdates { get; } = new(false);

    /// <summary>
    /// Check for Updates… (the application menu, where the app has updates): reads the feed again unless an update is
    /// downloading or ready, and shows where it stands in the window.
    /// </summary>
    public void CheckForUpdates()
    {
        if (Updates is not { } updates) return;
        if (updates.Status is not (UpdateStatus.Checking or UpdateStatus.Downloading or UpdateStatus.ReadyToInstall))
        {
            _ = Dispatcher.Observe(updates.CheckAsync());
        }
        ShowingUpdates.Value = true;
        MainWindow?.Activate();
    }

    /// <summary>What the window open shows; null while none is open.</summary>
    public ViewState? View => _view.Peek();

    /// <summary>The notifications the app leaves with the system, with <c>alerts</c> where it can post them.</summary>
    public TodoAlerts? Alerts => _alerts;

    protected override void OnStarted()
    {
        Icon = AppIcon.Load();
        About = new AboutInfo
        {
            Name = "Cis Todo",
            Credits = "A reminders app, written with Cis.",
            Copyright = "© 2026 Cis contributors",
            Website = new Uri("https://github.com/ahpxex/Cis"),
        };
        // Reminders dragged in from another copy of the app show as reminders, not only their titles.
        RegisterDataTypes(ReminderTransfer.DataType);
        MenuBar = () => TodoMenus.Bar(_view, () => MainWindow, ShowsToday,
            CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Platform.SystemNames.StatusArea), QuickAddShortcut.Describe(Platform.KeyBindings), () => QuickAdd, () => SetQuickAdd(!_quickAdd.Peek()),
            Updates is null ? null : CheckForUpdates);
        var dueToday = new Computed<string?>(() => store.Count(SmartList.Today) is > 0 and var count
            ? count.ToString(CultureInfo.CurrentCulture) : null);
        Tile.Badge = dueToday;
        Tile.Menu = () => TodoMenus.DueToday(store);
        _todayItem = new StatusItem
        {
            Icon = Icons.Check,
            Text = new Computed<string>(() => dueToday.Value ?? ""),
            ToolTip = TodayPanel.Title,
            // Pressed, a panel to add to and tick off; the secondary button has the menu the app's icon has (and some
            // Linux trays open it for any press).
            Panel = () => TodayPanel.Build(store),
            Menu = () => TodoMenus.DueToday(store),
        };
        _showingToday = new Effect(() =>
        {
            var shows = ShowsToday.Value;
            if (shows && !StatusItems.Contains(_todayItem)) ShowStatusItem(_todayItem);
            else if (!shows) _todayItem.Remove();
        });
        if (alerts && Notifications.IsAvailable) _alerts = new TodoAlerts(Notifications, store, Dispatcher);
        base.OnStarted();
    }

    protected override void OnNotificationResponse(NotificationResponse response)
    {
        base.OnNotificationResponse(response);
        if (_alerts?.ReminderOf(response.NotificationId) is not { } reminder) return;
        if (response.ActionId == TodoAlerts.DoneAction)
        {
            store.SetDone(reminder, true);
        }
        else if (_view.Peek() is { } view)
        {
            // Pressed (which brings the app to the front): its list, with it chosen.
            view.Show(reminder.List);
            view.Choose(reminder);
        }
    }

    /// <summary>
    /// Links of the app's scheme (<see cref="TodoLink"/>), as another app or a web page opens them: the window comes
    /// forward and shows what each asks, one after the other; a reminder a link would add is added once the user says
    /// so. A link the app can't make sense of, or a list it names that isn't there, is said in the window.
    /// </summary>
    protected override void OnOpenUrls(IReadOnlyList<Uri> urls)
    {
        base.OnOpenUrls(urls);
        if (_view.Peek() is not { } view || MainWindow is not { IsOpen: true } window) return;
        window.Activate();
        _ = Dispatcher.Observe(OpenLinks(window, view, urls));
    }

    /// <summary>
    /// The app was started again on the same reminders while it runs: links of the app's scheme given on that run's
    /// command line (someone ran the app with one) are opened here, else the window comes forward. Links the system
    /// opens come to <see cref="OnOpenUrls"/> (on Windows, the run the system starts for one hands it over).
    /// </summary>
    protected override void OnSecondInstance(SecondInstance instance)
    {
        base.OnSecondInstance(instance);
        Uri[] links = [.. instance.Arguments
            .Select(argument => Uri.TryCreate(argument, UriKind.Absolute, out var url) ? url : null)
            .OfType<Uri>()
            .Where(url => url.Scheme == TodoLink.Scheme)];
        if (links.Length > 0) OnOpenUrls(links);
        else MainWindow?.Activate();
    }

    private async Task OpenLinks(Window window, ViewState view, IReadOnlyList<Uri> urls)
    {
        foreach (var url in urls)
        {
            if (!window.IsOpen) return;
            switch (TodoLink.Parse(url))
            {
                case TodoLink.ShowSmart { List: var smart }:
                    view.Show(smart);
                    break;
                case TodoLink.ShowList { Name: var name }:
                    if (ListNamed(name) is { } list) view.Show(list);
                    else window.ShowToast(new Toast($"There's no list named “{name}”.") { Style = NoticeStyle.Warning });
                    break;
                case TodoLink.Add add:
                    await Offer(window, view, add);
                    break;
                default:
                    window.ShowToast(new Toast("That link isn't one Reminders can open.") { Style = NoticeStyle.Warning });
                    break;
            }
        }
    }

    /// <summary>Asks the user whether to add the reminder a link offers, and adds it (shown and chosen) if they say so.</summary>
    private async Task Offer(Window window, ViewState view, TodoLink.Add add)
    {
        // A file dialog or an alert of the window's is up: the user is busy with it, so the link is turned down.
        if (window.IsDialogUp)
        {
            Beep();
            return;
        }
        var list = add.ListName is { } name ? ListNamed(name) : null;
        list ??= store.Lists.Peek().FirstOrDefault();
        var draft = add.Draft;
        var due = draft.Due is { } day ? $", due {Words.Day(day, store.Today.Peek())}" : "";
        var answer = await window.ShowAlertAsync(new AlertOptions
        {
            Title = $"Add “{draft.Title}” to {list?.Name.Peek() ?? "Reminders"}?",
            Message = $"A link from another app or a web page asks to add this reminder{due}.",
            Buttons = [new AlertButton("Add Reminder"), new AlertButton("Cancel") { IsCancel = true }],
        });
        if (answer.Button != 0 || !window.IsOpen) return;
        // The list may have gone while the user was asked; the first one, or a new one where none is left.
        if (list is null || !store.Lists.Peek().Contains(list)) list = store.Lists.Peek().FirstOrDefault() ?? store.AddList("Reminders");
        var made = store.Add(list, [draft]);
        view.Show(list);
        view.Choose(made[0]);
    }

    /// <summary>
    /// Turns <see cref="QuickAddShortcut"/> on or off. Held already, by another app or by the system (as one of its
    /// own shortcuts), it stays off and the window says so: the user can free it there.
    /// </summary>
    /// <returns>How registering went, or <see cref="GlobalShortcutStatus.Registered"/> when turned off.</returns>
    public GlobalShortcutStatus SetQuickAdd(bool on)
    {
        if (!on)
        {
            _quickAddShortcut?.Dispose();
            _quickAddShortcut = null;
            _quickAdd.Value = false;
            return GlobalShortcutStatus.Registered;
        }
        if (_quickAddShortcut is not null) return GlobalShortcutStatus.Registered;
        _quickAddShortcut = TryRegisterGlobalShortcut(QuickAddShortcut, AddFromAnywhere, out var status, "Add a reminder from any app");
        _quickAdd.Value = _quickAddShortcut is not null;
        var keys = QuickAddShortcut.Describe(Platform.KeyBindings);
        if (_quickAddShortcut is { } shortcut)
        {
            // Where the desktop asks the user, it answers later, and may answer no.
            shortcut.Ended += () =>
            {
                _quickAddShortcut = null;
                _quickAdd.Value = false;
                TellQuickAddIsOff($"The system didn't let the app have {keys}.");
            };
            return status;
        }
        TellQuickAddIsOff(status switch
        {
            GlobalShortcutStatus.TakenBySystem => $"{keys} is one of the system's shortcuts.",
            GlobalShortcutStatus.TakenByAnotherApp => $"Another app uses {keys} already.",
            _ => $"{keys} can't be used from other apps here.",
        });
        return status;
    }

    private void TellQuickAddIsOff(string why)
    {
        if (MainWindow is { IsOpen: true } window) window.ShowToast(new Toast($"Quick Add is off. {why}") { Style = NoticeStyle.Warning });
    }

    /// <summary>The quick-add panel while it is open; null otherwise.</summary>
    public Window? QuickAddWindow => _quickAddPanel is { IsOpen: true } panel ? panel : null;

    /// <summary>
    /// The quick-add shortcut was pressed, wherever the user was: the quick-add panel opens over what they work in (or
    /// takes the keyboard again, open already), leaving that app in front. What it adds the window chooses, if it shows it.
    /// </summary>
    private void AddFromAnywhere()
    {
        if (QuickAddWindow is { } open)
        {
            open.Activate();
            return;
        }
        _quickAddPanel = QuickAddPanel.Create(store, made =>
        {
            if (_view.Peek() is { } view && view.IsShowing(SmartList.Today)) view.Choose(made);
        });
        _quickAddPanel.Open(this);
        // With the keyboard, though another app stays in front (the panel doesn't activate this one).
        _quickAddPanel.Activate();
    }

    private ReminderList? ListNamed(string name) =>
        store.Lists.Peek().FirstOrDefault(list => string.Equals(list.Name.Peek(), name, StringComparison.OrdinalIgnoreCase));

    public override void OnExiting()
    {
        _alerts?.Dispose();
        _showingToday?.Dispose();
        base.OnExiting();
    }

    private Window CreateWindow()
    {
        var dispatcher = Dispatcher;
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
            // Checked each minute rather than timed for midnight, so a computer waking from sleep catches up within one.
            clock = dispatcher.StartTimer(DayCheckInterval, () =>
            {
                var today = DateOnly.FromDateTime(dispatcher.Time.GetLocalNow().DateTime);
                if (store.Today.Peek() != today) store.Today.Value = today;
            });
        }
        window = TodoWindow.Create(view, Platform.SystemNames, onClosed: () =>
        {
            clock?.Dispose();
            save?.Dispose();
            if (_view.Peek() == view) _view.Value = null;
        }, crashReports: CrashReports, updates: Updates, showingUpdates: ShowingUpdates);
        _view.Value = view;
        return window;
    }
}
