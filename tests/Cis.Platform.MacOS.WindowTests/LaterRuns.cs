using Cis.Graphics;
using Cis.Threading;

namespace Cis.Platform.MacOS.WindowTests;

/// <summary>
/// Runs of <see cref="MacPlatform.Run"/> after the script's, in the same process, as an app that runs more than once
/// does: each launches an application with one view and checks what it was told. None waits for a frame, so they
/// check the same whether or not the window can be seen.
/// </summary>
internal sealed class LaterRuns
{
    /// <summary>The longest a run may take: each ends on its own within a few event loop passes.</summary>
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(10);

    private readonly List<string> _failures = [];

    public void RunAll()
    {
        Run("a later run", app => Dispatcher.UIThread.Post(() => app.View!.Dispose()), (app, thrown) =>
        {
            Check(thrown is null, $"the run returned: {thrown}");
            Check(app.Count("launched") == 1, $"the application launched once: {app.Describe()}");
            Check(app.Calls[^1] == "closed", $"the view closed: {app.Describe()}");
        });
    }

    /// <summary>
    /// Runs a <see cref="RecordingApp"/> that calls <paramref name="launched"/> once its view is created, then checks
    /// it with what <see cref="MacPlatform.Run"/> threw, if anything.
    /// </summary>
    private void Run(string name, Action<RecordingApp> launched, Action<RecordingApp, Exception?> check)
    {
        var app = new RecordingApp(launched);
        Exception? thrown = null;
        using (new Timer(_ => Stalled(name), null, s_limit, Timeout.InfiniteTimeSpan))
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
        var before = _failures.Count;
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
        return _failures.Count == 0 ? 0 : 1;
    }
}

/// <summary>An application with one view that records the calls it receives, in order (frames and metrics aside).</summary>
internal sealed class RecordingApp(Action<RecordingApp> launched) : IApplication, IViewHandler
{
    public List<string> Calls { get; } = [];

    public IPlatformView? View { get; private set; }

    public int Count(string call) => Calls.Count(c => c == call);

    public string Describe() => string.Join(", ", Calls);

    public void OnLaunched(IPlatform platform)
    {
        Calls.Add("launched");
        View = platform.CreateView(new ViewOptions { Title = "Cis window tests (later run)", Size = new Size(240, 160) }, this);
        launched(this);
    }

    public void OnSuspended() => Calls.Add("suspended");

    public void OnResumed() => Calls.Add("resumed");

    public void OnLowMemory() => Calls.Add("low memory");

    public IAccessibilityTree? Accessibility => null;

    public void OnMetricsChanged(in ViewMetrics metrics)
    {
    }

    public void OnPointer(in PointerEvent e) => Calls.Add($"pointer {e.Kind}");

    public void OnScroll(in ScrollEvent e) => Calls.Add("scroll");

    public void OnGesture(in GestureEvent e) => Calls.Add("gesture");

    public bool OnKey(in KeyEvent e)
    {
        Calls.Add($"key {e.Kind}");
        return true;
    }

    public void OnFocusChanged(bool focused) => Calls.Add(focused ? "focused" : "unfocused");

    public void OnVisibilityChanged(bool visible) => Calls.Add(visible ? "shown" : "hidden");

    public Rect? OnFrame(Scene target, in FrameTiming timing) => null;

    public bool OnCloseRequested()
    {
        Calls.Add("close requested");
        return true;
    }

    public void OnClosed() => Calls.Add("closed");
}
