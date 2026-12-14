using Cis.Graphics;
using Cis.Platform.Headless;

namespace Cis.UI.Testing;

/// <summary>How a <see cref="WindowSession"/> produces the frames a window asks for.</summary>
public enum FramePacing
{
    /// <summary>
    /// All at the same moment: the clock moves only when the test moves it, so a test controls exactly what an
    /// animation or a timer sees.
    /// </summary>
    SameTime,

    /// <summary>A display's refresh interval apart, as a screen shows them: what slides or fades gets where it goes.</summary>
    RefreshInterval,
}

/// <summary>
/// A window open on the headless platform, the frames it asks for, the checks run on them, and the driver that works
/// it as a user does (<see cref="WindowDriver"/>). Every check the platform was told to make runs on every frame
/// (damage, the scene's lifetime, accessibility notifications); on top, the window's layout is audited on every frame
/// (<see cref="Window.AuditLayout"/>), and its accessibility tree once it is idle.
/// </summary>
public sealed class WindowSession
{
    private readonly int _frameLimit;

    /// <param name="auditLayout">
    /// Whether every frame's layout is audited; turn it off only for a test that means its elements to overflow, and
    /// say why there.
    /// </param>
    /// <param name="frameLimit">The most frames <see cref="Frames"/> produces before it fails, the window still asking for more.</param>
    public WindowSession(HeadlessPlatform platform, HeadlessView view, Window window, FramePacing pacing, bool auditLayout, int frameLimit = 20)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(window);
        Platform = platform;
        View = view;
        Window = window;
        Pacing = pacing;
        AuditsLayout = auditLayout;
        _frameLimit = frameLimit;
        Driver = new WindowDriver(window);
        if (auditLayout) view.FrameProduced += OnFrameProduced;
    }

    public HeadlessPlatform Platform { get; }

    public HeadlessView View { get; }

    public Window Window { get; }

    /// <summary>Finds things in the window by what assistive technology reads, and sends it input as a user does.</summary>
    public WindowDriver Driver { get; }

    public FramePacing Pacing { get; }

    /// <summary>Whether every frame's layout is audited.</summary>
    public bool AuditsLayout { get; }

    /// <summary>
    /// Produces frames, paced as the session is, until none is asked for; returns how many there were. Then, when
    /// the platform checks accessibility, the idle window's accessibility tree is checked too, which catches changes
    /// told to nobody that ask for no frame.
    /// </summary>
    /// <exception cref="InvalidOperationException">The window kept asking for frames.</exception>
    public int Frames()
    {
        var count = 0;
        while (Platform.RenderFrames() > 0)
        {
            if (++count > _frameLimit)
            {
                throw new InvalidOperationException($"The window kept asking for frames: {count} in a row.\n{Window.DescribeFrameRequests()}");
            }
            if (Pacing == FramePacing.RefreshInterval) Platform.AdvanceTime(Platform.Options.RefreshInterval);
        }
        CheckIdle();
        return count;
    }

    /// <summary>
    /// Produces one frame, a refresh interval on, checking nothing the platform doesn't: for measurements of
    /// allocations, which checks would spoil.
    /// </summary>
    public void Frame()
    {
        Platform.AdvanceTime(Platform.Options.RefreshInterval);
        Platform.RenderFrames();
    }

    /// <summary>
    /// Produces frames <paramref name="step"/> apart (a refresh interval unless given) until the window stops asking
    /// for them, then <see cref="Frames"/>: lets what moves by itself (a slide, a scroll at an edge) run its course.
    /// </summary>
    /// <exception cref="InvalidOperationException">The window still asked for frames after <paramref name="limit"/> of them.</exception>
    public void Settle(TimeSpan? step = null, int limit = 200)
    {
        var interval = step ?? Platform.Options.RefreshInterval;
        for (var i = 0; i < limit; i++)
        {
            if (Platform.RenderFrames() == 0)
            {
                Frames();
                return;
            }
            Platform.AdvanceTime(interval);
        }
        throw new InvalidOperationException(
            $"The window kept asking for frames: {limit} of them, {interval.TotalMilliseconds:0.#} ms apart.\n{Window.DescribeFrameRequests()}");
    }

    /// <summary>
    /// Runs the app's work, and the frames it asks for after each pass as an event loop does, until
    /// <paramref name="condition"/> holds (so one on what the window shows sees what work from other threads changed);
    /// then produces the frames it still asks for.
    /// </summary>
    public void WaitUntil(Func<bool> condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        Platform.RunUntil(condition, frames: true, expression: expression);
        Frames();
    }

    /// <summary>Runs the app's work until <paramref name="task"/> is done (throwing what it threw), then produces the frames it asks for.</summary>
    public void WaitFor(Task task)
    {
        ArgumentNullException.ThrowIfNull(task);
        Platform.RunUntil(task, frames: true);
        task.GetAwaiter().GetResult();
        Frames();
    }

    /// <summary>
    /// Starts <paramref name="work"/> on the UI thread, as the app's own events do (so the code after each of its
    /// <c>await</c>s carries on there), and waits for it as <see cref="WaitFor"/> does.
    /// </summary>
    public void Do(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        Task? started = null;
        Platform.Dispatcher.Post(() => started = work());
        Platform.RunUntil(() => started is { IsCompleted: true });
        started!.GetAwaiter().GetResult();
        Frames();
    }

    /// <summary>Fails if the window, as last laid out, has layout problems (see <see cref="Window.AuditLayout"/>), describing it.</summary>
    /// <exception cref="ExpectationException">The layout has problems.</exception>
    public void CheckLayout() => LayoutChecks.Check(Window);

    /// <summary>
    /// Checks the idle window as <see cref="Frames"/> does once none is asked for: its accessibility tree against what
    /// was told (when the platform checks accessibility), and its layout (when the session audits it).
    /// </summary>
    public void CheckIdle()
    {
        if (View.IsClosed) return;
        if (Platform.Options.CheckAccessibility) View.CheckAccessibility();
        if (AuditsLayout) CheckLayout();
    }

    private void OnFrameProduced(Scene scene, Rect? damage)
    {
        if (Window.IsOpen && Window.Content is not { IsLayoutDirty: true }) CheckLayout();
    }
}

/// <summary>The layout audit as a test's check.</summary>
public static class LayoutChecks
{
    /// <summary>
    /// Fails if <paramref name="window"/>, as last laid out, has layout problems (see <see cref="Window.AuditLayout"/>),
    /// with the window's description; a window with layout still to do (its next frame does it) isn't checked.
    /// </summary>
    /// <exception cref="ExpectationException">The layout has problems.</exception>
    public static void Check(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!window.IsOpen || window.Content is { IsLayoutDirty: true }) return;
        if (window.AuditLayout().Count > 0) throw new ExpectationException($"The window's layout has problems:\n{window.DescribeLayout()}");
    }

    /// <summary>Checks each of <paramref name="application"/>'s open windows.</summary>
    public static void CheckAll(Application application)
    {
        ArgumentNullException.ThrowIfNull(application);
        foreach (var window in application.Windows) Check(window);
    }
}
