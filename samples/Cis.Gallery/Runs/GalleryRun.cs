using System.Diagnostics;
using Cis.Platform;
using Cis.UI;

namespace Cis.Gallery;

/// <summary>
/// A scripted run of the gallery that ends the app with an exit code, for local acceptance and CI
/// (<see cref="SmokeTest"/>, <see cref="SoakTest"/>): it drives the window from the start of each of its frames for
/// <see cref="FrameCount"/> frames, waits until something reached the display, checks what it ran, and closes the
/// window so the app exits. A watchdog on another thread (<see cref="CheckProgress"/>) ends the process when the run
/// stops making progress for <see cref="StallLimit"/>, since the failure it guards against (a blocked UI thread)
/// cannot be detected from the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// The watchdog measures stalls, not throughput: a slow renderer (the CPU one on a loaded machine) passes as long as
/// frames keep coming. Time the window spends hidden (minimized, on another desktop) does not count, since no frames
/// are produced then by design. Bounding the total time is left to whatever runs the gallery.
/// </para>
/// <para>
/// Exit codes every run shares: 0 passed; 1 no frame reached the display; 2 Metal required but not used; 3 stalled (a
/// hang); 4 the window stayed hidden longer than <see cref="HiddenLimit"/> (the screen locked or asleep, or another desktop
/// or full-screen app in front: the gallery keeps a run's windows above other apps' windows, so these alone hide them),
/// so nothing was checked; 9 the first frame reached the display more than <see cref="StartupBudget"/> after the
/// process started (checked when <see cref="ProcessStart"/> is given). Each run adds its own from 5 on.
/// </para>
/// </remarks>
public abstract class GalleryRun
{
    /// <summary>The longest wait for the next frame (or, once all were produced, for one to reach the display).</summary>
    public static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(10);

    /// <summary>The longest the window may stay hidden before the run gives up.</summary>
    public static readonly TimeSpan HiddenLimit = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The longest from the process starting to its window's first frame reaching the display: the runtime starting,
    /// the app's code running for the first time (compiled ahead of time or by the JIT), the window opening, the GPU
    /// context made (shaders compiled), and the first frame drawn with every cache empty. Measured on an M5 Pro, about
    /// 400 ms under the JIT and 160 ms published with NativeAOT (800 ms the first time a newly built app is launched);
    /// the budget leaves the room the renderer's frame budgets do, so that only a real regression fails it.
    /// </summary>
    public static readonly TimeSpan StartupBudget = TimeSpan.FromSeconds(5);

    private readonly string _name;
    private TimeSpan? _startup;
    private readonly bool _requireMetal;
    private IPlatformView? _view;
    private int _frames;
    private int _done;

    /// <summary>When the run last made progress, as a <see cref="Stopwatch"/> timestamp; written on the UI thread.</summary>
    private long _progress = Stopwatch.GetTimestamp();

    private volatile bool _hidden;

    /// <summary>When the window was last hidden, as a <see cref="Stopwatch"/> timestamp.</summary>
    private long _hiddenSince;

    /// <param name="name">The run's name, which starts each line it prints.</param>
    /// <param name="frameCount">The frames it drives before checking.</param>
    /// <param name="requireMetal">Whether rendering with anything but Metal fails the run (exit code 2).</param>
    protected GalleryRun(string name, int frameCount, bool requireMetal)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameCount);
        _name = name;
        FrameCount = frameCount;
        _requireMetal = requireMetal;
    }

    /// <summary>The frames the run drives before it checks.</summary>
    public int FrameCount { get; }

    /// <summary>
    /// When the process started, to time how long its first frame took to reach the display (see
    /// <see cref="StartupBudget"/>); null for a run in a process that started for something else (a test host).
    /// </summary>
    public DateTime? ProcessStart { get; init; }

    public int ExitCode { get; private set; } = 3;

    /// <summary>The app, once started.</summary>
    protected GalleryApp? App { get; private set; }

    /// <summary>What the gallery's window shows: the run switches its pages and themes.</summary>
    /// <exception cref="InvalidOperationException">The app hasn't started.</exception>
    protected GalleryState State => App?.State ?? throw new InvalidOperationException("The run hasn't started.");

    /// <summary>Called on the UI thread once the app opened its window.</summary>
    public void OnStarted(GalleryApp app, Window window) => App = app;

    /// <summary>
    /// The list of <see cref="ListPage.ItemCount"/> items, while its page is shown and has been laid out (it knows how
    /// far it scrolls); null otherwise. Each visit to the page makes a new list.
    /// </summary>
    protected static VirtualList? ShownList(Window window) =>
        ElementSearch.TryFind<VirtualList>(window) is { Bounds.Height: > 0, Count: ListPage.ItemCount } list ? list : null;

    /// <summary>Called on the UI thread at the start of each frame of the gallery's window.</summary>
    public void OnFrame(Window window)
    {
        if (window.View is not { } view || Volatile.Read(ref _done) != 0) return;
        Volatile.Write(ref _view, view);
        var frame = _frames + 1;
        Volatile.Write(ref _frames, frame);
        // Producing the required frames is progress; after that, only reaching the display (which ends the run) is.
        if (frame <= FrameCount) Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
        // Frames start a refresh apart: the first that finds one presented finds it within one of being shown.
        if (_startup is null && ProcessStart is { } start && view.Statistics.Presented > 0) _startup = DateTime.Now - start;
        Drive(window, frame);
        window.RequestFrame();
        if (frame < FrameCount) return;
        var stats = view.Statistics;
        // Rendering lags production: wait (producing frames) until something was shown, up to the watchdog.
        if (stats.Presented == 0) return;
        if (Interlocked.Exchange(ref _done, 1) != 0) return;

        Print(Describe(stats));
        ExitCode = Check(window, stats);
        if (_startup is { } startup)
        {
            Print($"the first frame reached the display {startup.TotalMilliseconds:F0} ms after the process started");
            if (startup > StartupBudget && ExitCode == 0)
            {
                PrintError($"starting took {startup.TotalMilliseconds:F0} ms, over the {StartupBudget.TotalMilliseconds:F0} ms budget.");
                ExitCode = 9;
            }
        }
        if (_requireMetal && stats.Renderer != "Metal")
        {
            PrintError($"Metal is required but the window used {stats.Renderer}.");
            ExitCode = 2;
        }
        window.Dispatcher.Post(window.Close);
    }

    /// <summary>
    /// Changes what the run exercises at the start of frame <paramref name="frame"/> (from 1), before the frame is laid
    /// out. Called for every frame until the run ends, including those after <see cref="FrameCount"/> while it waits
    /// for one to reach the display.
    /// </summary>
    protected abstract void Drive(Window window, int frame);

    /// <summary>Checks the run once its frames were produced and one reached the display; returns its exit code.</summary>
    protected abstract int Check(Window window, ViewStatistics stats);

    /// <summary>Called on the UI thread when the window is hidden or shown again.</summary>
    public void OnVisibilityChanged(bool visible)
    {
        if (!visible) Volatile.Write(ref _hiddenSince, Stopwatch.GetTimestamp());
        _hidden = !visible;
        // Frames resume once the window shows again: the wait for them starts then.
        Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
    }

    /// <summary>Called periodically by the watchdog timer, on a thread pool thread; exits the process on a stall.</summary>
    public void CheckProgress()
    {
        if (_hidden)
        {
            var hidden = Stopwatch.GetElapsedTime(Volatile.Read(ref _hiddenSince));
            if (hidden < HiddenLimit || Interlocked.Exchange(ref _done, 1) != 0) return;
            PrintError($"the window stayed hidden for {hidden.TotalSeconds:F0} s (the screen locked or asleep, or another desktop or a full-screen app in front?).");
            Environment.Exit(4);
        }
        var idle = Stopwatch.GetElapsedTime(Volatile.Read(ref _progress));
        if (idle < StallLimit || Interlocked.Exchange(ref _done, 1) != 0) return;
        var frames = Volatile.Read(ref _frames);
        var stats = Volatile.Read(ref _view)?.Statistics;
        PrintError($"no progress for {idle.TotalSeconds:F0} s; " +
            (stats is { } s ? Describe(s) : "no frame was produced (the window never became visible?)") + ".");
        Environment.Exit(frames >= FrameCount ? 1 : 3);
    }

    protected void Print(string line) => Console.WriteLine($"{_name}: {line}");

    protected void PrintError(string line) => Console.Error.WriteLine($"{_name}: {line}");

    private static string Describe(ViewStatistics s) =>
        $"{s.Produced} frames produced, {s.Presented} presented, {s.Skipped} skipped, {s.DeviceLosses} device losses, renderer {s.Renderer}";
}
