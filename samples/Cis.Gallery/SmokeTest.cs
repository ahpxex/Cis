using Cis.Platform;

namespace Cis.Gallery;

/// <summary>
/// The <c>--smoke</c> run: produce <see cref="Frames"/> frames, resizing the window twice along the way (which
/// renders synchronously with the resize), require that frames reached the display, then close the window so the app
/// exits. A watchdog on another thread ends the process if this does not finish in <see cref="Timeout"/>, since the
/// failure it guards against (a blocked UI thread) cannot be detected from the UI thread.
/// </summary>
/// <remarks>Exit codes: 0 passed; 1 no frame reached the display; 2 Metal required but not used; 3 timed out.</remarks>
public sealed class SmokeTest
{
    public const int Frames = 120;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private IPlatformView? _view;
    private int _frames;
    private int _done;

    public int ExitCode { get; private set; } = 3;

    /// <summary>Called on the UI thread after each produced frame.</summary>
    public void OnFrame(IPlatformView view)
    {
        _view = view;
        _frames++;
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

    /// <summary>Called by the watchdog timer, on a thread pool thread.</summary>
    public void TimedOut()
    {
        if (Interlocked.Exchange(ref _done, 1) != 0) return;
        var stats = _view?.Statistics;
        Console.Error.WriteLine($"smoke: timed out after {Timeout.TotalSeconds} s; " +
            (stats is { } s ? Describe(s) : "no frame was produced (the window never became visible?)") + ".");
        Environment.Exit(_frames >= Frames ? 1 : 3);
    }

    private static string Describe(ViewStatistics s) =>
        $"{s.Produced} frames produced, {s.Presented} presented, {s.Skipped} skipped, {s.DeviceLosses} device losses, renderer {s.Renderer}";
}
