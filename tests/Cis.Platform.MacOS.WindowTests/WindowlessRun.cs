using System.Diagnostics;
using System.Globalization;

namespace Cis.Platform.WindowTests;

/// <summary>
/// An app without a window whose script checks what the platform does outside windows, on the thread its UI thread is:
/// it runs with the screen locked too, in a process of its own. Compiled into every platform's window tests.
/// </summary>
internal sealed class WindowlessRun : IApplication
{
    private static readonly TimeSpan s_longest = TimeSpan.FromMinutes(1.5);

    private readonly Func<WindowlessRun, Task> _script;
    private readonly List<string> _failures = [];
    private readonly List<string> _notChecked = [];
    private volatile string _step = "starting";
    private bool _ended;
    private IPlatform? _platform;

    private WindowlessRun(Func<WindowlessRun, Task> script) => _script = script;

    /// <summary>The platform, once launched.</summary>
    public IPlatform Platform => _platform ?? throw new InvalidOperationException("Not launched yet.");

    /// <summary>
    /// Runs <paramref name="script"/> on the platform <paramref name="run"/> starts. Returns 0 when every check made
    /// passed, 1 when one failed, 2 when the backend threw; ends the process with 3 when it takes too long.
    /// </summary>
    public static int Run(Action<IApplication> run, Func<WindowlessRun, Task> script)
    {
        var app = new WindowlessRun(script);
        using (new Timer(_ =>
        {
            foreach (var failure in app._failures) Console.Error.WriteLine($"FAILED: {failure}");
            Console.Error.WriteLine($"window tests: {app._step} took too long");
            Environment.Exit(3);
        }, null, s_longest * WaitScale, Timeout.InfiniteTimeSpan))
        {
            try
            {
                run(app);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"The backend failed: {ex}");
                return 2;
            }
        }
        if (!app._ended) app._failures.Add($"{app._step}: the run ended in the middle of it");
        foreach (var failure in app._failures) Console.Error.WriteLine($"FAILED: {failure}");
        foreach (var what in app._notChecked) Console.WriteLine($"NOT CHECKED: {what}");
        return app._failures.Count == 0 ? 0 : 1;
    }

    /// <summary>Begins the part named <paramref name="name"/>, which failures from here on are of.</summary>
    public void Step(string name) => _step = name;

    public void Check(bool holds, string what)
    {
        if (!holds) _failures.Add($"{_step}: {what}");
    }

    public void NotChecked(string what) => _notChecked.Add(what);

    /// <summary>Whether <paramref name="done"/> comes true within 20 seconds (times <c>CIS_WAIT_SCALE</c>), the platform's events running.</summary>
    public static async Task<bool> Within(Func<bool> done)
    {
        var started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(20) * WaitScale)
        {
            if (done()) return true;
            await Task.Delay(10);
        }
        return done();
    }

    public void OnLaunched(IPlatform platform)
    {
        _platform = platform;
        platform.QuitsWithLastView = false;
        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            await _script(this);
        }
        catch (Exception ex)
        {
            _failures.Add($"{_step}: {ex}");
        }
        _ended = true;
        Platform.Quit();
    }

    private static double WaitScale =>
        double.TryParse(Environment.GetEnvironmentVariable("CIS_WAIT_SCALE"), NumberStyles.Float, CultureInfo.InvariantCulture, out var scale) && scale >= 1 ? scale : 1;

    public void OnUnhandledException(Exception exception)
    {
    }

    public void OnSuspended()
    {
    }

    public void OnResumed()
    {
    }

    public void OnLowMemory()
    {
    }

    public void OnExiting()
    {
    }

    public void OnNotificationResponse(NotificationResponse response)
    {
    }

    public void OnNotificationDismissed(string id)
    {
    }

    public void OnOpenFiles(IReadOnlyList<PickedFile> files)
    {
    }

    public void OnOpenUrls(IReadOnlyList<Uri> urls)
    {
    }

    public void OnSecondInstance(SecondInstance instance)
    {
    }

    public void OnSystemEvent(SystemEvent e)
    {
    }
}
