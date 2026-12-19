using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI;
using Cis.UI.Testing;
using Cis.UI.Testing.Xunit;

[assembly: CisSessions]

namespace Cis.DevTools.Tests;

/// <summary>
/// DevTools launched on the headless platform of the test's thread, inspecting the app at a socket (a
/// <see cref="TargetApp"/>), with every frame of its own window checked (damage, scene lifetime, accessibility, layout).
/// </summary>
/// <remarks>
/// DevTools waits on the app in real time: its requests go over the socket, and it fetches the tree again at most every
/// <see cref="Inspector.TreeInterval"/> on its dispatcher's clock. So its session runs in real time
/// (<see cref="AppSessionOptions.RealTime"/>): its timers fire on their own, and every wait runs DevTools' work and
/// frames until the condition holds, then until its window is still (a scroll bar shows as the tree grows past its
/// view, and fades a second after).
/// </remarks>
internal sealed class DevToolsHarness : IDisposable
{
    /// <param name="options">The headless platform's options (the system's appearance, contrast, scale), the test fonts added.</param>
    public DevToolsHarness(string targetSocket, Size? size = null, bool closeWithTarget = false, HeadlessOptions? options = null)
    {
        App = new DevToolsApp(targetSocket, closeWithTarget);
        Ui = AppSession.Launch(App, new AppSessionOptions { Platform = TestSystemFonts.With(options ?? new HeadlessOptions()), Size = size, RealTime = true });
    }

    /// <summary>The session DevTools runs in: its frames, checks, waits, locators and trace.</summary>
    public AppSession Ui { get; }

    public HeadlessPlatform Platform => Ui.Platform;

    public DevToolsApp App { get; }

    public Inspector Inspector => App.Inspector!;

    public HeadlessView View => Ui.View;

    public WindowSession Session => Ui.Session;

    public WindowDriver Driver => Ui.Driver;

    /// <summary>
    /// Runs DevTools in real time until <paramref name="condition"/> holds, then the frames its window asks for until it
    /// is still.
    /// </summary>
    public void Await(Func<bool> condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? expression = null) =>
        Ui.WaitUntil(condition, expression: expression);

    /// <summary>Runs DevTools in real time for <paramref name="time"/>.</summary>
    public void RunFor(TimeSpan time)
    {
        var done = false;
        using var timer = Platform.Dispatcher.PostDelayed(time, () => done = true);
        // The limit is scaled for a busy machine as given, so the default wait's ten seconds go in unscaled.
        Platform.RunInRealTime(() => done, time + TimeSpan.FromSeconds(10), frames: true);
        Ui.Frames();
    }

    /// <summary>Does something on DevTools' UI thread, as its own events do.</summary>
    public void OnUi(Action action)
    {
        Platform.Dispatcher.Post(action);
        Platform.RunPending();
        Ui.Frames();
    }

    public void Dispose() => Ui.Dispose();
}
