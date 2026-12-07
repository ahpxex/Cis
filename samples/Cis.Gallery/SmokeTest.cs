using System.Diagnostics;
using Cis.Platform;

namespace Cis.Gallery;

/// <summary>
/// The <c>--smoke</c> run: produce <see cref="Frames"/> frames, resizing the window twice along the way (which
/// renders synchronously with the resize), require that frames reached the display, then close the window so the app
/// exits. A watchdog on another thread (<see cref="CheckProgress"/>) ends the process when the run stops making
/// progress for <see cref="StallLimit"/>, since the failure it guards against (a blocked UI thread) cannot be detected
/// from the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// The watchdog measures stalls, not throughput: a slow renderer (the CPU one on a loaded machine) passes as long as
/// frames keep coming. Time the window spends hidden (covered by another window, on another desktop) does not count,
/// since no frames are produced then by design. Bounding the total time is left to whatever runs the smoke test.
/// </para>
/// <para>
/// Exit codes: 0 passed; 1 no frame reached the display; 2 Metal required but not used; 3 stalled (a hang); 4 the
/// window stayed hidden longer than <see cref="HiddenLimit"/> (the screen is locked or asleep), so nothing was checked.
/// </para>
/// </remarks>
public sealed class SmokeTest
{
    public const int Frames = 120;

    /// <summary>The longest wait for the next frame (or, once all were produced, for one to reach the display).</summary>
    public static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(10);

    /// <summary>The longest the window may stay hidden before the run gives up.</summary>
    public static readonly TimeSpan HiddenLimit = TimeSpan.FromSeconds(30);

    private IPlatformView? _view;
    private int _frames;
    private int _done;

    /// <summary>When the run last made progress, as a <see cref="Stopwatch"/> timestamp; written on the UI thread.</summary>
    private long _progress = Stopwatch.GetTimestamp();

    private volatile bool _hidden;

    /// <summary>When the window was last hidden, as a <see cref="Stopwatch"/> timestamp.</summary>
    private long _hiddenSince;

    public int ExitCode { get; private set; } = 3;

    /// <summary>Called on the UI thread after each produced frame.</summary>
    public void OnFrame(IPlatformView view)
    {
        Volatile.Write(ref _view, view);
        Volatile.Write(ref _frames, _frames + 1);
        // Producing the required frames is progress; after that, only reaching the display (which ends the run) is.
        if (_frames <= Frames) Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
        if (_frames == 20) view.TryResize(new Size(640, 480));
        if (_frames == 40) view.TryResize(new Size(900, 620));
        if (_frames < Frames) return;
        var stats = view.Statistics;
        // Rendering lags production: wait (producing frames) until something was shown, up to the watchdog.
        if (stats.Presented == 0) return;
        if (Interlocked.Exchange(ref _done, 1) != 0) return;

        Console.WriteLine($"smoke: {Describe(stats)}");
        ExitCode = 0;
        if (Environment.GetEnvironmentVariable("CIS_REQUIRE_METAL") == "1" && stats.Renderer != "Metal")
        {
            Console.Error.WriteLine($"smoke: Metal is required (CIS_REQUIRE_METAL=1) but the window used {stats.Renderer}.");
            ExitCode = 2;
        }
        view.Dispose();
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
            Console.Error.WriteLine($"smoke: the window stayed hidden for {hidden.TotalSeconds:F0} s (is the screen locked or asleep?).");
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
