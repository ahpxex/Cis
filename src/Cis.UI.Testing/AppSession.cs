using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using Cis.Desktop;
using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Text;
using Path = System.IO.Path;

namespace Cis.UI.Testing;

/// <summary>
/// An app, or a window, running on the headless platform for a test: its frames produced and checked after every step,
/// found and worked as its user does through <see cref="Locator"/>s, waited on as <see cref="Expectations.Expect(Locator)"/>
/// waits, and traced so a failure shows what the window looked like on the way to it.
/// </summary>
/// <remarks>
/// <para>
/// The test's thread is the app's UI thread. Each step sends its input, then produces the frames the window asks for
/// and checks them (see <see cref="AppSessionOptions.CheckFrames"/>). What a step needs and doesn't find yet (a node
/// to act on, a state to see) it waits for: running the work other threads post back (a load, a save, a query) and the
/// frames that follow, until it holds or <see cref="AppSessionOptions.Timeout"/> runs out. The clock moves only when the
/// test moves it (<see cref="AdvanceTime"/>), or while something moves to a target after a step (a switch's knob, a
/// fade: <see cref="Window.IsTransitioning"/>), which it lets arrive as its user would wait for it; unless the session
/// runs in real time (<see cref="AppSessionOptions.RealTime"/>).
/// </para>
/// <para>
/// A failure is an <see cref="ExpectationException"/> naming what was sought and what there was. The session records
/// each step (<see cref="AppSessionOptions.Trace"/>); when a step fails, or the test framework says the test did
/// (<see cref="MarkFailed"/>), it writes the trace as a folder with a <c>trace.html</c>.
/// </para>
/// </remarks>
public sealed class AppSession : IDisposable
{
    private static int s_sessions;

    private readonly Dictionary<Window, WindowSession> _sessions = [];
    private readonly SessionTrace? _trace;
    private readonly TraceMode _traceMode;
    private Window? _window;
    private bool _inStep;
    private bool _failed;
    private string? _failure;
    private bool _disposed;
    private string? _traceFolder;

    private AppSession(HeadlessPlatform platform, Application? application, FontLibrary? fonts, AppSessionOptions options)
    {
        Platform = platform;
        Application = application;
        Fonts = fonts;
        Options = options;
        _traceMode = options.TraceMode;
        if (_traceMode != TraceMode.Off) _trace = new SessionTrace(Math.Max(0, options.TraceScreenshots));
    }

    /// <summary>
    /// Launches <paramref name="application"/> on a headless platform made from <paramref name="options"/>, gives its
    /// first window the keyboard (at <see cref="AppSessionOptions.Size"/> if given), and produces its first frames.
    /// </summary>
    /// <exception cref="ExpectationException">The first frames failed their checks.</exception>
    public static AppSession Launch(Application application, AppSessionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(application);
        options = Starting(options);
        var platform = new HeadlessPlatform(PlatformOptions(options));
        var session = new AppSession(platform, application, null, options);
        Observer?.Started(session);
        try
        {
            session.Step("Launch the app", () =>
            {
                if (options.OpenFiles is { Count: > 0 } files) platform.OpenFiles([.. files]);
                platform.Launch(application);
                if ((application.MainWindow ?? (application.Windows is [.., var last] ? last : null)) is { IsOpen: true } window) session.Attach(window, options.Size);
                if (options.FirstFrames) session.Frames();
            });
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    /// <summary>Opens <paramref name="window"/> on a headless platform made from <paramref name="options"/>, gives it the keyboard, and produces its first frames.</summary>
    /// <exception cref="ExpectationException">The first frames failed their checks.</exception>
    public static AppSession Open(Window window, AppSessionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        options = Starting(options);
        var platform = new HeadlessPlatform(PlatformOptions(options));
        var fonts = new FontLibrary(new SystemFontSource(platform.Fonts));
        var session = new AppSession(platform, null, fonts, options);
        Observer?.Started(session);
        try
        {
            session.Step("Open the window", () =>
            {
                window.Open(platform, fonts);
                session.Attach(window, options.Size);
                if (options.FirstFrames) session.Frames();
            });
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    /// <summary>Opens a window holding <paramref name="content"/>, 400 × 300 unless <see cref="AppSessionOptions.Size"/> says otherwise.</summary>
    public static AppSession Open(Element content, AppSessionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        options ??= new AppSessionOptions();
        return Open(new Window { InitialSize = options.Size ?? new Size(400, 300), Content = content }, options with { Size = null });
    }

    /// <summary>
    /// What the test framework's adapter hears of sessions: each one's options before it starts (to name it after the
    /// test), and each one started (to write its trace when the framework says the test failed). Null unless an adapter
    /// set it; one for the process.
    /// </summary>
    public static IAppSessionObserver? Observer { get; set; }

    private static AppSessionOptions Starting(AppSessionOptions? options)
    {
        options ??= new AppSessionOptions();
        return Observer?.Starting(options) ?? options;
    }

    private static HeadlessOptions PlatformOptions(AppSessionOptions options)
    {
        var platform = options.Platform;
        if (platform.Fonts.Count == 0 && platform.SystemFonts is null) platform = platform with { SystemFonts = DesktopApp.InstalledFonts };
        return platform with { CheckDamage = options.CheckFrames, CheckSceneLifetime = options.CheckFrames, CheckAccessibility = options.CheckFrames };
    }

    /// <summary>The headless platform the app runs on: its clock, its menu bar, notifications, clipboard, dialogs.</summary>
    public HeadlessPlatform Platform { get; }

    /// <summary>The app launched, or null for a session that opened a window of its own.</summary>
    public Application? Application { get; }

    /// <summary>The fonts of a window the session opened itself, or null for an app (which has its own).</summary>
    public FontLibrary? Fonts { get; }

    public AppSessionOptions Options { get; }

    /// <summary>The window the session works: the app's first, until <see cref="SwitchTo(Window, bool)"/> picks another.</summary>
    /// <exception cref="InvalidOperationException">The app opened no window.</exception>
    public Window Window => _window ?? throw new InvalidOperationException("The app opened no window. Wait for one with SwitchTo.");

    /// <summary>The window's frames, checks and waits.</summary>
    public WindowSession Session => _sessions[Window];

    /// <summary>The window's view on the headless platform: its pixels, its size, its input.</summary>
    public HeadlessView View => Session.View;

    /// <summary>The driver of the window, for input a locator doesn't give: a point, a drag, a pointer held down.</summary>
    public WindowDriver Driver => Session.Driver;

    /// <summary>The app's open windows (or the one the session opened).</summary>
    public IReadOnlyList<Window> Windows => Application is { } app ? app.Windows : _window is { IsOpen: true } window ? [window] : [];

    /// <summary>Where the session wrote its trace's <c>trace.html</c>, or null if it hasn't.</summary>
    public string? TracePath { get; private set; }

    // ---- Locators ----------------------------------------------------------------------------------------------

    /// <summary>
    /// What in the window is read with <paramref name="role"/>, and as <paramref name="label"/> if given, in the state
    /// given; each is sought only if given. Found anew every time it is used.
    /// </summary>
    public Locator GetByRole(AccessibilityRole role, string? label = null, LabelMatch match = LabelMatch.Exact, string? value = null,
        bool? @checked = null, bool? selected = null, bool? expanded = null, int? level = null) =>
        Locate(new NodeQuery { Role = role, Label = label, Match = match, Value = value, Checked = @checked, Selected = selected, Expanded = expanded, Level = level });

    /// <summary>What in the window is read as <paramref name="label"/>, whatever its role.</summary>
    public Locator GetByLabel(string label, LabelMatch match = LabelMatch.Exact)
    {
        ArgumentNullException.ThrowIfNull(label);
        return Locate(new NodeQuery { Label = label, Match = match });
    }

    /// <summary>The text in the window that reads <paramref name="text"/> (a label's).</summary>
    public Locator GetByText(string text, LabelMatch match = LabelMatch.Exact)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Locate(new NodeQuery { Role = AccessibilityRole.Text, Label = text, Match = match });
    }

    /// <summary>What in the window <paramref name="query"/> accepts.</summary>
    public Locator Locate(NodeQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new Locator(this, query, null, null);
    }

    /// <summary>The node with the keyboard, or null.</summary>
    public IAccessibilityNode? Focused => Driver.Focused();

    // ---- Frames, time and waiting ------------------------------------------------------------------------------

    /// <summary>
    /// Produces the frames the windows ask for and checks them, as every step does after its input, until the windows
    /// are still (<see cref="Window.IsSettled"/>): frames at the same moment, the clock moving a refresh interval a
    /// frame only while something moves to a target (a switch's knob, a fade) or under
    /// <see cref="FramePacing.RefreshInterval"/>. Something that animates for as long as it runs (a spinner) doesn't
    /// hold it up. In real time, frames as a display shows them until every window is still.
    /// </summary>
    /// <exception cref="ExpectationException">
    /// A window kept asking for frames: <see cref="AppSessionOptions.FrameLimit"/> in a row at the same moment, or for
    /// longer than <see cref="AppSessionOptions.MotionLimit"/> on the clock.
    /// </exception>
    public void Frames()
    {
        if (_window is null)
        {
            Platform.RenderFrames();
            return;
        }
        if (Options.RealTime)
        {
            try
            {
                Platform.RunInRealTime(() => Windows.All(w => w.IsSettled), Options.Timeout, frames: true, expression: "the windows to be still");
            }
            catch (TimeoutException)
            {
                throw new ExpectationException($"The window kept asking for frames for {HeadlessPlatform.ScaledWait(Options.Timeout).TotalSeconds:0.#} s.\n{Window.DescribeFrameRequests()}");
            }
        }
        else
        {
            var interval = Platform.Options.RefreshInterval;
            var still = 0;
            var moved = TimeSpan.Zero;
            while (Platform.RenderFrames() > 0 && !Windows.All(w => w.IsSettled))
            {
                if (Options.Pacing == FramePacing.RefreshInterval || Windows.Any(w => w.IsTransitioning))
                {
                    still = 0;
                    moved += interval;
                    if (moved > Options.MotionLimit)
                    {
                        throw new ExpectationException(string.Create(CultureInfo.InvariantCulture,
                            $"The window kept asking for frames for {Options.MotionLimit.TotalSeconds:0.#} s on the app's clock.\n{DescribeFrameRequests()}"));
                    }
                    Platform.AdvanceTime(interval);
                }
                else if (++still > Options.FrameLimit)
                {
                    throw new ExpectationException(string.Create(CultureInfo.InvariantCulture,
                        $"The window kept asking for frames: {still} in a row at the same moment.\n{DescribeFrameRequests()}"));
                }
            }
        }
        Session.CheckIdle();
    }

    private string DescribeFrameRequests() =>
        string.Join("\n", Windows.Where(w => !w.IsSettled).Select(w => Windows.Count == 1 ? w.DescribeFrameRequests() : $"{w.Title}:\n{w.DescribeFrameRequests()}"));

    /// <summary>
    /// Lets what moves by itself (a slide, a fade, a scroll at an edge) run its course: frames a refresh interval apart,
    /// the clock moving with them, until the window asks for no more. In real time, the same as <see cref="Frames"/>.
    /// </summary>
    public void Settle()
    {
        if (Options.RealTime || _window is null) Frames();
        else Session.Settle();
    }

    /// <summary>
    /// Moves the app's clock on by <paramref name="time"/>, firing its timers on the way (a delayed save, a debounced
    /// search, a toast's time running out), then produces the frames that follow.
    /// </summary>
    /// <exception cref="InvalidOperationException">The session runs in real time, where the clock isn't the test's.</exception>
    public void AdvanceTime(TimeSpan time)
    {
        if (Options.RealTime) throw new InvalidOperationException("The session runs in real time: its clock follows the real one, so a test doesn't move it.");
        Step(string.Create(CultureInfo.InvariantCulture, $"Move the clock on {time.TotalMilliseconds:0.###} ms"), () =>
        {
            Platform.AdvanceTime(time);
            Frames();
        });
    }

    /// <summary>
    /// Runs the app's work (and, in real time, its timers), and the frames that follow, until <paramref name="condition"/>
    /// holds: for a state the app's model has, which no locator reads.
    /// </summary>
    /// <exception cref="ExpectationException">It didn't hold within <paramref name="timeout"/> (<see cref="AppSessionOptions.Timeout"/> unless given).</exception>
    public void WaitUntil(Func<bool> condition, TimeSpan? timeout = null, [CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var what = expression ?? "a condition";
        Step($"Wait until {what}", () => Await(() => condition() ? null : "it doesn't hold", timeout, $"Waiting until {what}"));
    }

    /// <summary>Runs the app's work until <paramref name="task"/> is done (throwing what it threw), then produces the frames that follow.</summary>
    public void WaitFor(Task task, TimeSpan? timeout = null, [CallerArgumentExpression(nameof(task))] string? expression = null)
    {
        ArgumentNullException.ThrowIfNull(task);
        var what = expression ?? "the task";
        Step($"Wait for {what}", () =>
        {
            // Done on another thread without posting anything, the task wakes no wait: the wait for it is the platform's own.
            try
            {
                var limit = timeout ?? Options.Timeout;
                if (Options.RealTime) Platform.RunInRealTime(task, limit, frames: true, expression: what);
                else Platform.RunUntil(task, limit, frames: true, expression: what);
            }
            catch (TimeoutException ex)
            {
                throw new ExpectationException($"{ex.Message}{ClockHint()}");
            }
            task.GetAwaiter().GetResult();
            Frames();
        });
    }

    /// <summary>
    /// Runs the app's work until <paramref name="task"/> is done (throwing what it threw), produces the frames that
    /// follow, and returns what it gave.
    /// </summary>
    public T WaitFor<T>(Task<T> task, TimeSpan? timeout = null, [CallerArgumentExpression(nameof(task))] string? expression = null)
    {
        WaitFor((Task)task, timeout, expression);
        return task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Starts <paramref name="work"/> on the UI thread, as the app's own events do (so the code after each of its
    /// <c>await</c>s carries on there), and waits for it as <see cref="WaitFor"/> does.
    /// </summary>
    public void Do(Func<Task> work, TimeSpan? timeout = null, [CallerArgumentExpression(nameof(work))] string? expression = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        var started = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        Platform.Dispatcher.Post(() => started.SetResult(work()));
        Platform.RunPending();
        WaitFor(started.Task.Unwrap(), timeout, expression);
    }

    // ---- The keyboard, the window ------------------------------------------------------------------------------

    /// <summary>Presses and releases <paramref name="key"/> where the keyboard is; returns whether the window used it.</summary>
    public bool Press(Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        Step($"Press {DescribeKey(key, modifiers)}", () =>
        {
            var used = Driver.Press(key, modifiers);
            Frames();
            return used;
        });

    /// <summary>Presses <paramref name="key"/> with the platform's shortcut modifier (Command on the Mac, Control elsewhere) and <paramref name="others"/>.</summary>
    public bool PressShortcut(Key key, KeyModifiers others = KeyModifiers.None) => Press(key, Platform.KeyBindings.ShortcutModifier() | others);

    /// <summary>Types <paramref name="text"/> where the keyboard is, as an input method commits it.</summary>
    public void Type(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Step($"Type \"{text}\"", () =>
        {
            Driver.Type(text);
            Frames();
        });
    }

    /// <summary>Resizes the window, as its user drags its edge.</summary>
    public void Resize(Size size) =>
        Step(string.Create(CultureInfo.InvariantCulture, $"Resize the window to {size.Width:0.##} × {size.Height:0.##}"), () =>
        {
            View.Resize(size);
            Frames();
        });

    /// <summary>
    /// Works <paramref name="window"/> from now on (one the app opened); with <paramref name="focus"/>, gives it the
    /// keyboard as the user's click on it does, the window before losing it.
    /// </summary>
    public void SwitchTo(Window window, bool focus = true)
    {
        ArgumentNullException.ThrowIfNull(window);
        Step($"Switch to the window \"{window.Title}\"", () =>
        {
            if (!window.IsOpen) throw new ExpectationException($"The window \"{window.Title}\" isn't open.");
            if (focus && _window is { IsOpen: true } && _sessions.TryGetValue(_window, out var before)) before.View.SetFocus(false);
            Attach(window, null, focus);
            Frames();
        });
    }

    /// <summary>Waits for the app to open a window titled <paramref name="title"/>, and works it from now on (see <see cref="SwitchTo(Window, bool)"/>).</summary>
    /// <exception cref="ExpectationException">No such window opened in time.</exception>
    public Window SwitchTo(string title, bool focus = true, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(title);
        Window? found = null;
        Step($"Wait for the window \"{title}\"", () => Await(() =>
        {
            var matching = Windows.Where(w => w.IsOpen && w.Title == title).ToList();
            found = matching.Count == 1 ? matching[0] : null;
            return matching.Count switch
            {
                1 => null,
                0 => $"no open window is titled \"{title}\"; the windows are {DescribeWindows()}",
                _ => $"{matching.Count} windows are titled \"{title}\"",
            };
        }, timeout, $"Waiting for the window \"{title}\""));
        SwitchTo(found!, focus);
        return found!;
    }

    private string DescribeWindows() => Windows.Count == 0 ? "none" : string.Join(", ", Windows.Select(w => $"\"{w.Title}\""));

    private void Attach(Window window, Size? size, bool focus = true)
    {
        if (!_sessions.TryGetValue(window, out var session))
        {
            var view = window.View as HeadlessView ?? throw new InvalidOperationException("The window isn't open on the session's headless platform.");
            session = new WindowSession(Platform, view, window, Options.Pacing, Options.AuditsLayout, Options.FrameLimit);
            _sessions.Add(window, session);
        }
        if (size is { } given) session.View.Resize(given);
        if (focus) session.View.SetFocus(true);
        _window = window;
    }

    // ---- Screenshots and scripts -------------------------------------------------------------------------------

    /// <summary>The window as its renderer drew it last, as a PNG.</summary>
    public byte[] Screenshot() => PngEncoder.EncodePremultipliedBgra(View.PixelWidth, View.PixelHeight, View.Pixels, CompressionLevel.Fastest);

    /// <summary>
    /// Runs the automation script at <paramref name="path"/> (the commands <c>cis-automate</c> runs against a real
    /// window) against the app, through the same socket server an agent's client uses, its clock following real time
    /// while it runs; returns what each command replied. Each command is a step of the trace.
    /// </summary>
    /// <param name="variables">The script's <c>${NAME}</c> variables.</param>
    /// <param name="timeout">How long the whole script may take in real time: two minutes unless given.</param>
    /// <exception cref="ExpectationException">A command failed, or the script ran out of time; the message says which line.</exception>
    public IReadOnlyList<(Automation.AutomationStep Step, Automation.AutomationReply Reply)> RunScript(string path,
        IReadOnlyDictionary<string, string>? variables = null, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        var app = Application ?? throw new InvalidOperationException("A script drives an app: launch one (AppSession.Launch) to run it.");
        return Step($"Run the script {Path.GetFileName(path)}", () =>
            AutomationWalk.Run(this, app, path, variables ?? new Dictionary<string, string>(), timeout));
    }

    // ---- Steps, waits and the trace ----------------------------------------------------------------------------

    /// <summary>Records a step taken outside the session (a script's command) in the trace, with the window as it is now.</summary>
    internal void Record(string action, TimeSpan duration, string? error)
    {
        if (error is not null) Failed(action, error);
        _trace?.Record(action, Platform.Time, duration, error, _window, _window is { } window && _sessions.TryGetValue(window, out var session) ? session.View : null);
    }

    /// <summary>
    /// Runs <paramref name="body"/> as one step of the test, named <paramref name="action"/> in the trace: for an app's
    /// own helpers (open a list, add a reminder) that work the window through <see cref="Driver"/>. See
    /// <see cref="Step{T}"/>.
    /// </summary>
    public void Step(string action, Action body) => Step(action, () =>
    {
        body();
        return 0;
    });

    /// <summary>
    /// Runs <paramref name="body"/> as one step of the test, named <paramref name="action"/>, and returns what it
    /// returns: records it in the trace once done, with the window as it is then; a step that fails marks the session
    /// failed, and writes its trace, before its exception goes on (an expectation's naming the trace). Steps within a
    /// step are part of it. The body produces the frames its input asks for itself (<see cref="Frames"/>), and runs as
    /// the app's own code does (<see cref="HeadlessPlatform.RunAsApp{T}(Func{T})"/>): what it sets off in the app carries
    /// on on the UI thread after its awaits, as it does when the system calls in.
    /// </summary>
    public T Step<T>(string action, Func<T> body)
    {
        if (_inStep) return body();
        _inStep = true;
        var clock = Platform.Time;
        var started = Stopwatch.GetTimestamp();
        try
        {
            // As the app's own code: what a step does to it (an accessibility action, a selection) runs on as on the
            // UI thread, past its awaits.
            var result = Platform.RunAsApp(body);
            _trace?.Record(action, clock, Stopwatch.GetElapsedTime(started), null, _window, CurrentView());
            return result;
        }
        catch (Exception ex) when (Failing(action, ex, clock, started) is { } traced)
        {
            // The same failure, naming the trace: not wrapping the first, whose message a test runner would print again
            // (its stack is the library's own waiting; the test's line is on this one's). Only an expectation's own is
            // caught here: anything else (the app's code throwing) goes on as it was thrown.
            throw new ExpectationException(ex.Message, traced);
        }
        finally
        {
            _inStep = false;
        }
    }

    // Records the failure and writes the trace; returns where, for an expectation to say (others go on as they are).
    private string? Failing(string action, Exception ex, TimeSpan clock, long started)
    {
        _trace?.Record(action, clock, Stopwatch.GetElapsedTime(started), ex.Message, _window, CurrentView());
        Failed(action, ex.Message);
        var path = WriteTrace();
        if (ex is not ExpectationException && path is not null) Console.Error.WriteLine($"The session's trace: {path}");
        return ex is ExpectationException { TracePath: null } ? path : null;
    }

    private void Failed(string action, string error)
    {
        _failed = true;
        _failure ??= $"{action}\n{error}";
    }

    private HeadlessView? CurrentView() => _window is { } window && _sessions.TryGetValue(window, out var session) ? session.View : null;

    /// <summary>
    /// Waits until <paramref name="attempt"/> returns null, running the app's work and the frames that follow between
    /// tries (and its timers, in real time); then produces the frames still asked for. What it returns until then says
    /// why it doesn't hold yet, and is the failure's reason when time runs out.
    /// </summary>
    internal void Await(Func<string?> attempt, TimeSpan? timeout, string what)
    {
        var reason = attempt();
        if (reason is null) return;
        var limit = timeout ?? Options.Timeout;
        try
        {
            if (Options.RealTime) Platform.RunInRealTime(() => (reason = attempt()) is null, limit, frames: true, expression: what);
            else Platform.RunUntil(() => (reason = attempt()) is null, limit, frames: true, expression: what);
        }
        catch (TimeoutException)
        {
            throw new ExpectationException(string.Create(CultureInfo.InvariantCulture,
                $"{what}: after {HeadlessPlatform.ScaledWait(limit).TotalSeconds:0.#} s, {reason}{ClockHint()}"));
        }
        Frames();
    }

    /// <summary>When the clock stood still through a wait that failed, the timer it might have been waiting on.</summary>
    private string ClockHint()
    {
        if (Options.RealTime || Platform.NextTimerDue is not { } due) return "";
        return string.Create(CultureInfo.InvariantCulture,
            $"\nThe clock didn't move while waiting, and a timer is due in {(due - Platform.Time).TotalMilliseconds:0.#} ms: move it on (AdvanceTime), or run the session in real time (AppSessionOptions.RealTime).");
    }

    /// <summary>
    /// Tells the session its test failed for a reason it didn't see itself (an assertion of the test framework's), so
    /// its trace is written (<see cref="TraceMode.OnFailure"/>) when it ends. The test framework's adapter calls it.
    /// </summary>
    public void MarkFailed(string? reason = null)
    {
        _failed = true;
        if (reason is not null) _failure ??= reason;
    }

    /// <summary>Whether a step failed, or the session was told its test did.</summary>
    public bool HasFailed => _failed;

    /// <summary>Writes the trace as it is now (when the session records one), returning where; the path stays in <see cref="TracePath"/>.</summary>
    public string? WriteTrace()
    {
        if (_trace is null) return null;
        _traceFolder ??= TraceFolder();
        try
        {
            TracePath = _trace.Write(_traceFolder, Options.Name ?? "Cis app session", _failure);
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"The session's trace couldn't be written to {_traceFolder}: {ex.Message}");
        }
        catch (UnauthorizedAccessException ex)
        {
            Console.Error.WriteLine($"The session's trace couldn't be written to {_traceFolder}: {ex.Message}");
        }
        return TracePath;
    }

    private string TraceFolder()
    {
        var name = Options.Name ?? "session";
        var safe = new string([.. name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_')]);
        if (safe.Length > 100) safe = safe[..100];
        var number = Interlocked.Increment(ref s_sessions);
        return Path.Combine(Options.TraceRoot, string.Create(CultureInfo.InvariantCulture,
            $"{safe}-{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}-{number}"));
    }

    internal static string DescribeKey(Key key, KeyModifiers modifiers) =>
        modifiers == KeyModifiers.None ? key.ToString() : $"{modifiers.ToString().Replace(", ", "+", StringComparison.Ordinal)}+{key}";

    /// <summary>
    /// Closes the session's windows and, for an app it launched, ends the app as a real one ends
    /// (<see cref="HeadlessPlatform.Exit"/>: its exit path runs, saving what it saves); then writes its trace if it
    /// records one and either a step failed, the test said it did (<see cref="MarkFailed"/>), or it writes it always.
    /// </summary>
    /// <remarks>What the app throws on its way out comes out of this, unless a step already failed: then it is written to standard error, so the failure that ended the test is the one reported.</remarks>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            foreach (var view in Platform.Views.ToList())
            {
                if (!view.IsClosed) view.Dispose();
            }
            if (Application is not null && !Platform.HasExited) Platform.Exit();
        }
        catch (Exception ex) when (_failed)
        {
            Console.Error.WriteLine($"The app failed as the session ended, after a step had failed: {ex}");
        }
        finally
        {
            if (_traceMode == TraceMode.Always || (_failed && _traceMode == TraceMode.OnFailure)) WriteTrace();
        }
    }
}
