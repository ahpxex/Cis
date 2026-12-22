using Cis.Graphics;
using Cis.Interop.Windows;
using Cis.Threading;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// Runs of <see cref="WinPlatform.Run"/> after the script's, in the same process, as an app that runs more than once
/// does: each launches an application with one view and checks what it was told. Most are failures: the app throws
/// into the platform from somewhere, and the platform must tell it once, on the UI thread, call nothing else of it but
/// <see cref="IViewHandler.OnClosed"/>, and rethrow that very exception from <see cref="WinPlatform.Run"/>. A run that
/// ends as it should tells the app it is exiting, once, after its views closed, and work it posts then never runs.
/// </summary>
internal sealed class LaterRuns
{
    /// <summary>The longest a run may take: each ends on its own within a few loop passes, or a few seconds.</summary>
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(10);

    /// <summary>How long the failure in a frame waits for one.</summary>
    private static readonly TimeSpan s_frameWait = TimeSpan.FromSeconds(3);

    private readonly List<string> _failures = [];
    private readonly List<string> _notChecked = [];

    public void RunAll()
    {
        Run("a later run", app => Dispatcher.UIThread.Post(() => app.View!.Dispose()), (app, thrown) =>
        {
            Check(thrown is null, $"the run returned: {thrown}");
            Check(app.Calls.Count >= 2 && app.Calls[^2] == "closed" && app.Calls[^1] == "exiting",
                $"the view closed, then the application was told it is exiting, and posted work didn't run after: {app.Describe()}");
            Check(app.Count("exiting") == 1, $"the application was told it is exiting once: {app.Describe()}");
            Check(app.ExitingThread == app.LaunchThread, "the application was told it is exiting on the UI thread");
            Check(app.Told is null, "the application wasn't told of a failure");
        });

        // Run from a thread that is a single-threaded apartment already, as from an app's [STAThread] Main.
        RunOnThread("a run from a single-threaded apartment", ApartmentState.STA, app => Dispatcher.UIThread.Post(() => app.View!.Dispose()), (app, thrown) =>
            Check(thrown is null, $"the run returned: {thrown}"));

        CannotRunWhereCOMIsSomeoneElses();

        Run("the user closing the window", app => Dispatcher.UIThread.Post(() => PostMessageW(((WinView)app.View!).Handle, WM_CLOSE, 0, 0)), (app, thrown) =>
        {
            Check(thrown is null, $"the run returned: {thrown}");
            Check(app.Calls.SkipWhile(c => c != "close requested").SequenceEqual(["close requested", "closed", "exiting"]),
                $"the handler was asked, the view closed, and the application was told it is exiting: {app.Describe()}");
        });

        // Windows ending the session (logging off, shutting down): asked, then told it ends, all of the app's ending done
        // before the message returns, as the process may be ended right after.
        Run("the session ending", app => Dispatcher.UIThread.Post(() =>
        {
            var sink = ((WinPlatform)app.Platform!).SinkHandle;
            app.Calls.Add(SendMessageW(sink, WM_QUERYENDSESSION, 0, 0) != 0 ? "may end" : "may not end");
            _ = SendMessageW(sink, WM_ENDSESSION, 1, 0);
            app.Calls.Add("ended");
        }), (app, thrown) =>
        {
            Check(thrown is null, $"the run returned: {thrown}");
            Check(app.Calls.SkipWhile(c => c != "close requested").SequenceEqual(["close requested", "may end", "closed", "exiting", "ended"]),
                $"the handler was asked, then as the session ended the view closed and the application was told it is exiting, before the message returned: {app.Describe()}");
            Check(app.Count("exiting") == 1, $"the application was told it is exiting once: {app.Describe()}");
        });

        Run("the session ending, kept by a view, then ending after all", app =>
        {
            app.RefusesClose = true;
            Dispatcher.UIThread.Post(() =>
            {
                var sink = ((WinPlatform)app.Platform!).SinkHandle;
                app.Calls.Add(SendMessageW(sink, WM_QUERYENDSESSION, 0, 0) != 0 ? "may end" : "may not end");
                // Another app refused, or this one: the session goes on.
                _ = SendMessageW(sink, WM_ENDSESSION, 0, 0);
                app.Calls.Add("goes on");
                // The end the system says is critical isn't asked about.
                app.Calls.Add(SendMessageW(sink, WM_QUERYENDSESSION, 0, ENDSESSION_CRITICAL) != 0 ? "may end" : "may not end");
                _ = SendMessageW(sink, WM_ENDSESSION, 1, ENDSESSION_CRITICAL);
            });
        }, (app, thrown) =>
        {
            Check(thrown is null, $"the run returned: {thrown}");
            Check(app.Calls.SkipWhile(c => c != "close requested").SequenceEqual(["close requested", "may not end", "goes on", "may end", "closed", "exiting"]),
                $"a view that refused kept the session, nothing closing; a critical end wasn't asked about and closed it: {app.Describe()}");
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

        // The gates themselves: a failure reported, then everything that would reach the app if it were open.
        var reported = new InvalidOperationException("reported");
        Run("a failure, then events and posted work", app => Dispatcher.UIThread.Post(() =>
        {
            var hwnd = ((WinView)app.View!).Handle;
            app.Calls.Add("failure");
            WinPlatform.ReportFailure(reported);
            Dispatcher.UIThread.Post(() => app.Calls.Add("posted after the failure"));
            app.View!.RequestFrame();
            _ = SendMessageW(hwnd, WM_MOUSEMOVE, 0, 60 | (60 << 16));
            _ = SendMessageW(hwnd, WM_LBUTTONDOWN, MK_LBUTTON, 60 | (60 << 16));
            _ = SendMessageW(hwnd, WM_LBUTTONUP, 0, 60 | (60 << 16));
            _ = SendMessageW(hwnd, WM_KEYDOWN, 0x41, 1 | (0x1E << 16));
            _ = SendMessageW(hwnd, WM_CHAR, 'a', 1 | (0x1E << 16));
        }), (app, thrown) => CheckFailure(app, thrown, reported, "failure", ["told", "closed"]));

        // As when a render thread fails: from another thread, while the UI thread is draining posted work.
        var elsewhere = new InvalidOperationException("elsewhere");
        Run("a failure on another thread", app =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                app.Calls.Add("failure");
                Task.Run(() => WinPlatform.ReportFailure(elsewhere)).Wait();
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
                var hwnd = ((WinView)app.View!).Handle;
                _ = SendMessageW(hwnd, WM_LBUTTONDOWN, MK_LBUTTON, 60 | (60 << 16));
                // The failure was in the click: the release doesn't reach the handler.
                _ = SendMessageW(hwnd, WM_LBUTTONUP, 0, 60 | (60 << 16));
            });
        }, (app, thrown) =>
        {
            CheckFailure(app, thrown, app.Thrown, "throw", ["told", "closed"]);
            Check(GetCapture() == 0, "the mouse isn't left captured");
        });

        // Through COM: OLE calls the drop target, whose exception must not cross back into it.
        Run("a handler that throws on a drag", app =>
        {
            app.ThrowOnDrag = true;
            Dispatcher.UIThread.Post(() => app.DragResult = DragOnto((WinView)app.View!));
        }, (app, thrown) =>
        {
            CheckFailure(app, thrown, app.Thrown, "throw", ["told", "closed"]);
            Check(app.DragResult == Ole32.E_UNEXPECTED, $"OLE was answered E_UNEXPECTED, the exception kept from it: 0x{app.DragResult:X8}");
        });

        Run("a handler that throws on closing", app =>
        {
            app.ThrowOnClosed = true;
            Dispatcher.UIThread.Post(() => app.View!.Dispose());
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
    }

    /// <summary>Drags text onto <paramref name="view"/> as OLE would; what its drop target answered.</summary>
    private static unsafe int DragOnto(WinView view)
    {
        var data = DataObjectWriter.Create(DataFormats.Offer(new ClipboardContent { Text = "dragged" }));
        try
        {
            var effect = Ole32.DROPEFFECT_COPY;
            return DropTargetCalls.DragEnter(view.DropTargetInterface, data, 0, default, &effect);
        }
        finally
        {
            Com.Release(ref data);
        }
    }

    private static void Throw(RecordingApp app, string where)
    {
        app.Calls.Add("throw");
        app.Thrown = new InvalidOperationException(where);
        throw app.Thrown;
    }

    /// <summary>
    /// Checks a failed run: <see cref="WinPlatform.Run"/> threw <paramref name="expected"/> itself, the application was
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

    private void Run(string name, Action<RecordingApp> launched, Action<RecordingApp, Exception?> check) =>
        RunOnThread(name, ApartmentState.MTA, launched, check);

    /// <summary>
    /// A thread native code made a multithreaded apartment can't become a single-threaded one: the run refuses to start,
    /// saying what to do, rather than running the app on another thread than the one its state belongs to.
    /// </summary>
    private void CannotRunWhereCOMIsSomeoneElses()
    {
        var app = new RecordingApp(_ => { });
        Exception? thrown = null;
        var initialized = 0;
        var after = ApartmentState.Unknown;
        var thread = new Thread(() =>
        {
            initialized = Native.CoInitializeEx(0, Native.COINIT_MULTITHREADED);
            try
            {
                WinPlatform.Run(app);
            }
            catch (Exception ex)
            {
                thrown = ex;
            }
            after = Thread.CurrentThread.GetApartmentState();
            if (initialized >= 0) Native.CoUninitialize();
        })
        {
            Name = "a run where native code chose the apartment",
        };
        thread.Start();
        thread.Join();
        // S_FALSE: .NET had made the thread one already, and native code now holds it there too.
        Check(initialized is 0 or 1, $"native code holds the thread in a multithreaded apartment: 0x{initialized:X8}");
        Check(thrown is InvalidOperationException { Message: var message } && message.Contains("[STAThread]", StringComparison.Ordinal),
            $"a run on a thread whose apartment native code chose says it can't change it: {thrown}");
        Check(app.Count("launched") == 0, $"the application never launched: {app.Describe()}");
        Check(after == ApartmentState.MTA, $"the thread is still a multithreaded apartment: {after}");
    }

    /// <summary>
    /// Runs a <see cref="RecordingApp"/> that calls <paramref name="launched"/> once its view is created, from a new
    /// thread of the apartment given, then checks it with what <see cref="WinPlatform.Run"/> threw, if anything.
    /// </summary>
    private void RunOnThread(string name, ApartmentState apartment, Action<RecordingApp> launched, Action<RecordingApp, Exception?> check)
    {
        var app = new RecordingApp(launched);
        Exception? thrown = null;
        var caller = 0;
        var after = ApartmentState.Unknown;
        string? heldByOthers = null;
        var before = _failures.Count;
        using (new Timer(_ => Stalled(name), null, s_limit, Timeout.InfiniteTimeSpan))
        {
            var thread = new Thread(() =>
            {
                caller = Environment.CurrentManagedThreadId;
                using var initializations = ComInitializations.Start();
                try
                {
                    WinPlatform.Run(app);
                }
                catch (Exception ex)
                {
                    thrown = ex;
                }
                after = Thread.CurrentThread.GetApartmentState();
                heldByOthers = initializations.HeldByOthers();
            })
            {
                Name = name,
            };
            thread.SetApartmentState(apartment);
            thread.Start();
            thread.Join();
        }
        Check(app.Count("launched") == 1, $"the application launched once: {app.Describe()}");
        Check(app.LaunchThread == caller, $"the platform ran on the calling thread, a {apartment} apartment before");
        if (after != apartment && heldByOthers is not null) _notChecked.Add($"{name}: the calling thread a {apartment} apartment again after the run: {heldByOthers}");
        else Check(after == apartment, $"after the run the calling thread is a {apartment} apartment again: {after}");
        check(app, thrown);
        for (var i = before; i < _failures.Count; i++) _failures[i] = $"{name}: {_failures[i]}";
    }

    private static void Stalled(string name)
    {
        Console.Error.WriteLine($"window tests: {name} did not return within {s_limit.TotalSeconds:F0} s");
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

    public bool ThrowOnPointerDown { get; set; }

    public bool ThrowOnDrag { get; set; }

    /// <summary>What the drop target answered the drag a run made.</summary>
    public int DragResult { get; set; }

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
        View = platform.CreateView(new ViewOptions { Title = "Cis window tests (later run)", Size = new Size(240, 160) }, this);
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

    public IAccessibilityTree? Accessibility => null;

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

    public void OnPopupPlaced(Rect? bounds)
    {
    }

    public void OnPlacementChanged(in WindowPlacement placement)
    {
    }

    public WindowRegion HitTestWindow(Point position) => WindowRegion.Content;

    public void OnPointer(in PointerEvent e)
    {
        // The real pointer may be anywhere: only presses are recorded.
        if (e.Kind is not (PointerEventKind.Down or PointerEventKind.Up)) return;
        Calls.Add($"pointer {e.Kind}");
        if (ThrowOnPointerDown && e.Kind == PointerEventKind.Down) Throw("pointer");
    }

    public void OnScroll(in ScrollEvent e) => Calls.Add("scroll");

    public void OnGesture(in GestureEvent e) => Calls.Add("gesture");

    public DropEffects OnDrag(in DragEvent e)
    {
        Calls.Add($"drag {e.Kind}");
        if (ThrowOnDrag) Throw("drag");
        return DropEffects.Copy;
    }

    public bool OnEditCommand(EditCommand command, bool perform) => false;

    public bool OnKey(in KeyEvent e)
    {
        Calls.Add($"key {e.Kind}");
        return true;
    }

    public void OnFocusChanged(bool focused)
    {
    }

    public void OnVisibilityChanged(bool visible)
    {
    }

    public Rect? OnFrame(Scene target, in FrameTiming timing)
    {
        if (ThrowOnFrame) Throw("frame");
        return null;
    }

    /// <summary>Whether the handler says no when asked to close.</summary>
    public bool RefusesClose { get; set; }

    public bool OnCloseRequested()
    {
        Calls.Add("close requested");
        return !RefusesClose;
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
