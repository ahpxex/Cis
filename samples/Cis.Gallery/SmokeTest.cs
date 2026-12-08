using System.Diagnostics;
using Cis.Platform;
using Cis.Threading;
using Cis.UI;

namespace Cis.Gallery;

/// <summary>
/// The <c>--smoke</c> run: produce <see cref="Frames"/> frames, scrolling the list of ten thousand items a few rows
/// every frame and resizing the window twice along the way (which renders synchronously with the resize), require
/// that frames reached the display and that the list scrolled while making only the rows in view, then close the
/// window so the app exits. A watchdog on another thread (<see cref="CheckProgress"/>) ends the process when the run
/// stops making progress for <see cref="StallLimit"/>, since the failure it guards against (a blocked UI thread)
/// cannot be detected from the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// The watchdog measures stalls, not throughput: a slow renderer (the CPU one on a loaded machine) passes as long as
/// frames keep coming. Time the window spends hidden (covered by another window, on another desktop) does not count,
/// since no frames are produced then by design. Bounding the total time is left to whatever runs the smoke test.
/// </para>
/// <para>
/// Exit codes: 0 passed; 1 no frame reached the display; 2 Metal required but not used; 3 stalled (a hang); 4 the
/// window stayed hidden longer than <see cref="HiddenLimit"/> (the screen is locked or asleep), so nothing was checked;
/// 5 the list didn't scroll, or made more rows than fit in the window.
/// </para>
/// </remarks>
/// <param name="requireMetal">Whether rendering with anything but Metal fails the run (exit code 2).</param>
public sealed class SmokeTest(bool requireMetal)
{
    public const int Frames = 120;

    /// <summary>How far the list scrolls each frame, in logical units.</summary>
    private const float ScrollStep = 37;

    /// <summary>More rows than a list in the largest window of the run shows (with spares), however long the list.</summary>
    private const int MaxRows = 60;

    /// <summary>The longest wait for the next frame (or, once all were produced, for one to reach the display).</summary>
    public static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(10);

    /// <summary>The longest the window may stay hidden before the run gives up.</summary>
    public static readonly TimeSpan HiddenLimit = TimeSpan.FromSeconds(30);

    private IPlatformView? _view;
    private int _frames;
    private float _scrolled;
    private int _done;

    /// <summary>When the run last made progress, as a <see cref="Stopwatch"/> timestamp; written on the UI thread.</summary>
    private long _progress = Stopwatch.GetTimestamp();

    private volatile bool _hidden;

    /// <summary>When the window was last hidden, as a <see cref="Stopwatch"/> timestamp.</summary>
    private long _hiddenSince;

    public int ExitCode { get; private set; } = 3;

    /// <summary>Called on the UI thread at the start of each frame.</summary>
    public void OnFrame(Window window, GalleryPage page)
    {
        if (window.View is not { } view) return;
        Volatile.Write(ref _view, view);
        Volatile.Write(ref _frames, _frames + 1);
        // Producing the required frames is progress; after that, only reaching the display (which ends the run) is.
        if (_frames <= Frames) Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
        // Resizing renders a frame of the new size right away: done after this frame, not inside it.
        if (_frames == 20) Dispatcher.UIThread.Post(() => view.TryResize(new Size(640, 480)));
        if (_frames == 40) Dispatcher.UIThread.Post(() => view.TryResize(new Size(1000, 680)));
        // Through the list, a few rows a frame, from the top again at its end.
        var before = page.List.Offset.Y;
        if (page.List.ScrollBy(0, ScrollStep)) _scrolled += page.List.Offset.Y - before;
        else page.List.Offset = Point.Zero;
        window.RequestFrame();
        if (_frames < Frames) return;
        var stats = view.Statistics;
        // Rendering lags production: wait (producing frames) until something was shown, up to the watchdog.
        if (stats.Presented == 0) return;
        if (Interlocked.Exchange(ref _done, 1) != 0) return;

        Console.WriteLine($"smoke: {Describe(stats)}; the list scrolled {_scrolled:F0} units with {page.List.RowCount} rows made");
        ExitCode = 0;
        if (page.List.Offset.Y <= 0 || page.List.RowCount is 0 or > MaxRows)
        {
            Console.Error.WriteLine($"smoke: the list is at {page.List.Offset.Y} with {page.List.RowCount} rows made.");
            ExitCode = 5;
        }
        if (requireMetal && stats.Renderer != "Metal")
        {
            Console.Error.WriteLine($"smoke: Metal is required but the window used {stats.Renderer}.");
            ExitCode = 2;
        }
        Dispatcher.UIThread.Post(window.Close);
    }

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
            Console.Error.WriteLine($"smoke: the window stayed hidden for {hidden.TotalSeconds:F0} s (covered by other windows, or the screen locked or asleep?).");
            Environment.Exit(4);
        }
        var idle = Stopwatch.GetElapsedTime(Volatile.Read(ref _progress));
        if (idle < StallLimit || Interlocked.Exchange(ref _done, 1) != 0) return;
        var frames = Volatile.Read(ref _frames);
        var stats = Volatile.Read(ref _view)?.Statistics;
        Console.Error.WriteLine($"smoke: no progress for {idle.TotalSeconds:F0} s; " +
            (stats is { } s ? Describe(s) : "no frame was produced (the window never became visible?)") + ".");
        Environment.Exit(frames >= Frames ? 1 : 3);
    }

    private static string Describe(ViewStatistics s) =>
        $"{s.Produced} frames produced, {s.Presented} presented, {s.Skipped} skipped, {s.DeviceLosses} device losses, renderer {s.Renderer}";
}
