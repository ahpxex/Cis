using Cis.Graphics;
using Cis.Interop.ObjC;
using Cis.Threading;

namespace Cis.Platform.MacOS.WindowTests;

/// <summary>
/// Runs of <see cref="MacPlatform.Run"/> after the script's, in the same process, as an app that runs more than once
/// does: each launches an application with one view and checks what it was told. Most are failures: the app throws
/// into the platform from somewhere, and the platform must tell it once, on the UI thread, call nothing else of it but
/// <see cref="IViewHandler.OnClosed"/>, and rethrow that very exception from <see cref="MacPlatform.Run"/>. Only the
/// failure in a frame waits for a frame, and isn't checked if none comes (the window can't be seen); the others check
/// the same either way. A run that ends as it should tells the app it is exiting, once, after its views closed, and work
/// it posts then never runs.
/// </summary>
internal sealed partial class LaterRuns
{
    /// <summary>The longest a run may take: each ends on its own within a few event loop passes, or a few seconds.</summary>
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(10);

    /// <summary>How long the failure in a frame waits for one.</summary>
    private static readonly TimeSpan s_frameWait = TimeSpan.FromSeconds(3);

    private const nint LeftMouseDown = 1;
    private const nint LeftMouseUp = 2;
    private const nint FlagsChanged = 12;

    private readonly List<string> _failures = [];
    private readonly List<string> _notChecked = [];

    public void RunAll()
    {
        Run("a later run", app =>
        {
            CheckShellTakenDown();
            Dispatcher.UIThread.Post(() => app.View!.Dispose());
        }, (app, thrown) =>
        {
            Check(thrown is null, $"the run returned: {thrown}");
            Check(app.Calls.Count >= 2 && app.Calls[^2] == "closed" && app.Calls[^1] == "exiting",
                $"the view closed, then the application was told it is exiting, and posted work didn't run after: {app.Describe()}");
            Check(app.Count("exiting") == 1, $"the application was told it is exiting once: {app.Describe()}");
            Check(app.ExitingThread == app.LaunchThread, "the application was told it is exiting on the UI thread");
            Check(app.Told is null, "the application wasn't told of a failure");
        });

        Run("a run that outlives its last view and ends with Quit", app =>
        {
            var platform = app.Platform!;
            platform.QuitsWithLastView = false;
            Dispatcher.UIThread.Post(() => app.View!.Dispose());
            Dispatcher.UIThread.PostDelayed(TimeSpan.FromMilliseconds(300), () =>
            {
                app.Calls.Add("still running");
                app.Calls.Add(platform.Quit() ? "quitting" : "not quitting");
            });
        }, (app, thrown) =>
        {
            Check(thrown is null, $"the run returned: {thrown}");
            Check(app.Calls.SkipWhile(c => c != "closed").SequenceEqual(["closed", "still running", "quitting", "exiting"]),
                $"with no view left the app ran on until it quit, then was told it is exiting: {app.Describe()}");
        });

        Run("an application that throws as it exits", app =>
        {
            app.ThrowOnExiting = true;
            Dispatcher.UIThread.Post(() => app.View!.Dispose());
        }, (app, thrown) => CheckFailure(app, thrown, app.Thrown, "throw", ["told"]));

        Run("macOS asking to end the app, and an application that throws as it exits", app =>
        {
            app.ThrowOnExiting = true;
            Dispatcher.UIThread.Post(() =>
            {
                // As at log out: the views close and the app is told it is exiting; as it throws, the app doesn't end
                // at once, but through Run, which tells it and rethrows.
                var application = Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication"));
                var reply = Msg.Send(Msg.Send(application, Sel.Get("delegate")), Sel.Get("applicationShouldTerminate:"), application);
                Check(reply == NS.TerminateCancel, $"the app doesn't end at once (reply {reply})");
                Check(app.Calls.IndexOf("closed") is >= 0 and var closed && closed < app.Calls.IndexOf("exiting"),
                    $"the view closed before the application was told it is exiting: {app.Describe()}");
            });
        }, (app, thrown) => CheckFailure(app, thrown, app.Thrown, "throw", ["told"]));

        // The gates themselves: a failure reported, then everything that would reach the app if it were open.
        var reported = new InvalidOperationException("reported");
        var tree = new ScriptTree();
        Run("a failure, then events, posted work, the system and accessibility", app =>
        {
            app.Tree = tree;
            Dispatcher.UIThread.Post(() =>
            {
                using var pool = AutoreleasePool.Push();
                var view = (MacView)app.View!;
                // An element made while the app was open, which pressed, presses its node.
                var children = Msg.Send(view.ContentView, Sel.Get("accessibilityChildren"));
                var button = children == 0 ? 0 : Msg.Send(children, Sel.Get("objectAtIndex:"), 0);
                Check(button != 0 && Msg.SendBool(button, Sel.Get("accessibilityPerformPress")) && tree.Button.Presses == 1,
                    "before the failure, pressing an element presses its node");

                app.Calls.Add("failure");
                MacPlatform.ReportFailure(reported);
                Dispatcher.UIThread.Post(() => app.Calls.Add("posted after the failure"));
                view.RequestFrame();
                var window = Msg.Send(view.Window, Sel.Get("windowNumber"));
                Send(view, WindowScript.MouseAt(LeftMouseDown, 60, 60, window));
                Send(view, WindowScript.MouseAt(LeftMouseUp, 60, 60, window));
                Send(view, SyntheticEvents.Key(FlagsChanged, 0x38, NS.ModifierShift | NS.DeviceLeftShift, "", "", window));
                Send(view, SyntheticEvents.Key(FlagsChanged, 0x38, 0, "", "", window));
                // The displays sleeping (which would hide the view) and macOS asking to end the app, as at log out.
                var application = Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication"));
                var appDelegate = Msg.Send(application, Sel.Get("delegate"));
                Msg.SendVoid(appDelegate, Sel.Get("cisScreensSlept:"), 0);
                var reply = Msg.Send(appDelegate, Sel.Get("applicationShouldTerminate:"), application);
                Check(reply == NS.TerminateCancel, $"the app doesn't end at once, without being told (reply {reply})");
                Msg.SendVoid(appDelegate, Sel.Get("cisScreensWoke:"), 0);
                Check(!Msg.SendBool(button, Sel.Get("accessibilityPerformPress")) && tree.Button.Presses == 1,
                    "after the failure, pressing the element does nothing");
            });
        }, (app, thrown) => CheckFailure(app, thrown, reported, "failure", ["told", "closed"]));

        // As when a render thread fails: from another thread, while the UI thread is draining posted work.
        var elsewhere = new InvalidOperationException("elsewhere");
        Run("a failure on another thread", app =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                app.Calls.Add("failure");
                Task.Run(() => MacPlatform.ReportFailure(elsewhere)).Wait();
            });
            // Queued before the failure, in the same drain: it must not run either.
            Dispatcher.UIThread.Post(() => app.Calls.Add("posted before the failure, run after it"));
        }, (app, thrown) => CheckFailure(app, thrown, elsewhere, "failure", ["told", "closed"]));

        Run("a posted callback that throws", app => Dispatcher.UIThread.Post(() =>
        {
            Dispatcher.UIThread.Post(() => app.Calls.Add("posted after the failure"));
            Throw(app, "posted");
        }), (app, thrown) => CheckFailure(app, thrown, app.Thrown, "throw", ["told", "closed"]));

        Run("a timer that throws", app => Dispatcher.UIThread.PostDelayed(TimeSpan.FromMilliseconds(50), () => Throw(app, "timer")),
            (app, thrown) => CheckFailure(app, thrown, app.Thrown, "throw", ["told", "closed"]));

        Run("a handler that throws on a click", app =>
        {
            app.ThrowOnPointerDown = true;
            Dispatcher.UIThread.Post(() =>
            {
                var view = (MacView)app.View!;
                var window = Msg.Send(view.Window, Sel.Get("windowNumber"));
                Send(view, WindowScript.MouseAt(LeftMouseDown, 60, 60, window));
                // The failure was in the click: the release doesn't reach the handler.
                Send(view, WindowScript.MouseAt(LeftMouseUp, 60, 60, window));
            });
        }, (app, thrown) => CheckFailure(app, thrown, app.Thrown, "throw", ["told", "closed"]));

        Run("a handler that throws on closing", app =>
        {
            app.ThrowOnClosed = true;
            Dispatcher.UIThread.Post(() => app.View!.Dispose());
        }, (app, thrown) => CheckFailure(app, thrown, app.Thrown, "throw", ["told"]));

        Run("macOS asking to end the app, and a handler that throws on closing", app =>
        {
            app.ThrowOnClosed = true;
            Dispatcher.UIThread.Post(() =>
            {
                // As at log out: the delegate is asked, and the app must not end before Run tells it and rethrows.
                var application = Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication"));
                var reply = Msg.Send(Msg.Send(application, Sel.Get("delegate")), Sel.Get("applicationShouldTerminate:"), application);
                Check(reply == NS.TerminateCancel, $"the app doesn't end at once (reply {reply})");
            });
        }, (app, thrown) => CheckFailure(app, thrown, app.Thrown, "throw", ["told"]));

        var original = new InvalidOperationException("original");
        Run("an application that throws when told of its failure", app =>
        {
            app.ThrowWhenTold = true;
            Dispatcher.UIThread.Post(() =>
            {
                app.Calls.Add("failure");
                throw original;
            });
        }, (app, thrown) => CheckFailure(app, thrown, original, "failure", ["told", "closed"]));

        Run("a frame that throws", app =>
        {
            app.ThrowOnFrame = true;
            Dispatcher.UIThread.PostDelayed(s_frameWait, () =>
            {
                if (app.Thrown is not null) return;
                _notChecked.Add($"a frame that throws: no frame in {s_frameWait.TotalSeconds:F0} s (the window can't be seen)");
                app.View!.Dispose();
            });
        }, (app, thrown) =>
        {
            if (app.Thrown is not null) CheckFailure(app, thrown, app.Thrown, "throw", ["told", "closed"]);
        });

        FullScreen();
    }

    private static void Throw(RecordingApp app, string where)
    {
        app.Calls.Add("throw");
        app.Thrown = new InvalidOperationException(where);
        throw app.Thrown;
    }

    /// <summary>
    /// Checks a failed run: <see cref="MacPlatform.Run"/> threw <paramref name="expected"/> itself, the application was
    /// told once, on the thread it launched on, and after <paramref name="marker"/> (the failure) received exactly
    /// <paramref name="after"/>.
    /// </summary>
    private void CheckFailure(RecordingApp app, Exception? thrown, Exception? expected, string marker, string[] after)
    {
        Check(expected is not null && ReferenceEquals(thrown, expected), $"the run threw the failure itself: {thrown}");
        Check(ReferenceEquals(app.Told, expected), $"the application was told of the failure: {app.Told}");
        Check(app.Count("told") == 1, $"the application was told once: {app.Describe()}");
        Check(app.ToldThread == app.LaunchThread, "the application was told on the UI thread");
        var index = app.Calls.LastIndexOf(marker);
        var tail = index < 0 ? [] : app.Calls[(index + 1)..];
        Check(tail.SequenceEqual(after), $"after the failure the application heard {string.Join(", ", after)}: {app.Describe()}");
    }

    private static void Send(MacView view, nint e)
    {
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(view.Window, Sel.Get("sendEvent:"), e);
    }

    /// <summary>
    /// Runs a <see cref="RecordingApp"/> that calls <paramref name="launched"/> once its view is created, then checks
    /// it with what <see cref="MacPlatform.Run"/> threw, if anything.
    /// </summary>
    private void Run(string name, Action<RecordingApp> launched, Action<RecordingApp, Exception?> check, TimeSpan? limit = null, WindowPlacement? opensAt = null)
    {
        var app = new RecordingApp(launched) { OpensAt = opensAt };
        Exception? thrown = null;
        var before = _failures.Count;
        var longest = limit ?? s_limit;
        using (new Timer(_ => Stalled(name, longest), null, longest, Timeout.InfiniteTimeSpan))
        {
            try
            {
                MacPlatform.Run(app);
            }
            catch (Exception ex)
            {
                thrown = ex;
            }
        }
        Check(app.Count("launched") == 1, $"the application launched once: {app.Describe()}");
        check(app, thrown);
        for (var i = before; i < _failures.Count; i++) _failures[i] = $"{name}: {_failures[i]}";
    }

    /// <summary>
    /// What the script's run showed outside its windows and left there (<see cref="WindowScript.LeftStatusItem"/>)
    /// came down as it ended: this run starts with the platform's own menus, a bare Dock icon, and no status item.
    /// </summary>
    private void CheckShellTakenDown()
    {
        var name = MacPlatform.ApplicationName();
        var application = Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication"));
        var main = Msg.Send(application, Sel.Get("mainMenu"));
        Check(WindowScript.Titles(main) == $"{name}|Edit|Window", $"a later run starts with the platform's menus: {WindowScript.Titles(main)}");
        var applicationMenu = WindowScript.Submenu(main, 0);
        Check(WindowScript.Titles(applicationMenu) == $"About {name}|-|Services|-|Hide {name}|Hide Others|Show All|-|Quit {name}",
            $"and the platform's application menu: {WindowScript.Titles(applicationMenu)}");
        var dockTile = Msg.Send(application, Sel.Get("dockTile"));
        Check(Msg.Send(dockTile, Sel.Get("badgeLabel")) == 0 && Msg.Send(dockTile, Sel.Get("contentView")) == 0,
            "the Dock icon has no badge or progress left from the run before");
        var appDelegate = Msg.Send(application, Sel.Get("delegate"));
        Check(Msg.Send(appDelegate, Sel.Get("applicationDockMenu:"), application) == 0, "nor a menu");
        Check(WindowScript.LeftStatusItem is { Handle: 0 }, "the run before took its status item down");
    }

    private static void Stalled(string name, TimeSpan limit)
    {
        Console.Error.WriteLine($"window tests: {name} did not return within {limit.TotalSeconds:F0} s");
        Environment.Exit(3);
    }

    private void Check(bool condition, string what)
    {
        if (!condition) _failures.Add(what);
    }

    public int Report()
    {
        foreach (var failure in _failures) Console.Error.WriteLine($"FAILED: {failure}");
        foreach (var what in _notChecked) Console.WriteLine($"NOT CHECKED: {what}");
        return _failures.Count == 0 ? 0 : 1;
    }
}

/// <summary>
/// An application with one view that records the calls it receives, in order (frames and metrics aside), and throws
/// where it is told to.
/// </summary>
internal sealed class RecordingApp(Action<RecordingApp> launched) : IApplication, IViewHandler
{
    public List<string> Calls { get; } = [];

    public IPlatformView? View { get; private set; }

    public IPlatform? Platform { get; private set; }

    /// <summary>Where the view opens (<see cref="ViewOptions.Placement"/>): centered unless given.</summary>
    public WindowPlacement? OpensAt { get; init; }

    public bool ThrowOnPointerDown { get; set; }

    public bool ThrowOnClosed { get; set; }

    public bool ThrowOnFrame { get; set; }

    public bool ThrowWhenTold { get; set; }

    public bool ThrowOnExiting { get; set; }

    public int ExitingThread { get; private set; }

    /// <summary>What the app threw where it was told to.</summary>
    public Exception? Thrown { get; set; }

    /// <summary>The failure <see cref="OnUnhandledException"/> was told of.</summary>
    public Exception? Told { get; private set; }

    public int LaunchThread { get; private set; }

    public int ToldThread { get; private set; }

    public int Count(string call) => Calls.Count(c => c == call);

    public string Describe() => string.Join(", ", Calls);

    public void OnLaunched(IPlatform platform)
    {
        Calls.Add("launched");
        Platform = platform;
        LaunchThread = Environment.CurrentManagedThreadId;
        View = platform.CreateView(new ViewOptions { Title = "Cis window tests (later run)", Size = new Size(240, 160), Placement = OpensAt }, this);
        launched(this);
    }

    public void OnSuspended() => Calls.Add("suspended");

    public void OnResumed() => Calls.Add("resumed");

    public void OnLowMemory() => Calls.Add("low memory");

    /// <summary>Records the call, and posts work, which must never run.</summary>
    public void OnExiting()
    {
        Calls.Add("exiting");
        ExitingThread = Environment.CurrentManagedThreadId;
        Dispatcher.UIThread.Post(() => Calls.Add("posted while exiting"));
        if (ThrowOnExiting)
        {
            Calls.Add("throw");
            Thrown = new InvalidOperationException("exiting");
            throw Thrown;
        }
    }

    public void OnNotificationResponse(NotificationResponse response)
    {
    }

    public void OnNotificationDismissed(string notificationId)
    {
    }

    public void OnOpenFiles(IReadOnlyList<PickedFile> files) => Calls.Add($"open {string.Join(", ", files)}");

    public void OnOpenUrls(IReadOnlyList<Uri> urls) => Calls.Add($"open links {string.Join(", ", urls)}");

    public void OnSecondInstance(SecondInstance instance) => Calls.Add($"second instance {string.Join(" ", instance.Arguments)}");

    public void OnSystemEvent(SystemEvent e)
    {
    }

    public void OnUnhandledException(Exception exception)
    {
        Calls.Add("told");
        Told = exception;
        ToldThread = Environment.CurrentManagedThreadId;
        if (ThrowWhenTold) throw new InvalidOperationException("thrown when told");
    }

    /// <summary>The view's accessibility tree, if it has one.</summary>
    public ScriptTree? Tree { get; set; }

    public IAccessibilityTree? Accessibility => Tree;

    public void OnMetricsChanged(in ViewMetrics metrics)
    {
    }

    public void OnColorSchemeChanged(ColorScheme scheme)
    {
    }

    public void OnScrollBarStyleChanged(ScrollBarStyle style)
    {
    }

    public void OnReducesMotionChanged(bool reduces)
    {
    }

    public void OnContrastChanged(in ContrastPreference contrast)
    {
    }

    public void OnTextScaleChanged(float scale)
    {
    }

    /// <summary>The placements the view told, apart from <see cref="Calls"/>.</summary>
    public List<WindowPlacement> Placements { get; } = [];

    public void OnPopupPlaced(Rect? bounds)
    {
    }

    public void OnPlacementChanged(in WindowPlacement placement) => Placements.Add(placement);

    /// <summary>Where the window's title bar is, when it is overlaid: none by default.</summary>
    public Func<Point, bool> IsTitleBar { get; set; } = _ => false;

    public WindowRegion HitTestWindow(Point position) => IsTitleBar(position) ? WindowRegion.TitleBar : WindowRegion.Content;

    public void OnPointer(in PointerEvent e)
    {
        Calls.Add($"pointer {e.Kind}");
        if (ThrowOnPointerDown && e.Kind == PointerEventKind.Down) Throw("pointer");
    }

    public void OnScroll(in ScrollEvent e) => Calls.Add("scroll");

    public void OnGesture(in GestureEvent e) => Calls.Add("gesture");

    public DropEffects OnDrag(in DragEvent e) => DropEffects.None;

    public bool OnEditCommand(EditCommand command, bool perform) => false;

    public bool OnKey(in KeyEvent e)
    {
        Calls.Add($"key {e.Kind}");
        return true;
    }

    public void OnFocusChanged(bool focused) => Calls.Add(focused ? "focused" : "unfocused");

    public void OnVisibilityChanged(bool visible) => Calls.Add(visible ? "shown" : "hidden");

    public Rect? OnFrame(Scene target, in FrameTiming timing)
    {
        if (ThrowOnFrame) Throw("frame");
        return null;
    }

    public bool OnCloseRequested()
    {
        Calls.Add("close requested");
        return true;
    }

    public void OnClosed()
    {
        Calls.Add("closed");
        if (ThrowOnClosed) Throw("closed");
    }

    private void Throw(string where)
    {
        Calls.Add("throw");
        Thrown = new InvalidOperationException(where);
        throw Thrown;
    }
}
