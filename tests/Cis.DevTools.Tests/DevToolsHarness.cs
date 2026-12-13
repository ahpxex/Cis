using Cis.Platform.Headless;
using Cis.UI;
using Cis.UI.Testing;

namespace Cis.DevTools.Tests;

/// <summary>
/// DevTools launched on the headless platform of the test's thread, inspecting the app at a socket (a
/// <see cref="TargetApp"/>), with every frame of its own window checked (damage, scene lifetime, accessibility, layout).
/// </summary>
/// <remarks>
/// DevTools waits on the app in real time: its requests go over the socket, and it fetches the tree again at most every
/// <see cref="Inspector.TreeInterval"/> on its dispatcher's clock. So the test waits for it with <see cref="Await"/>,
/// which runs DevTools' work and timers in real time until the condition holds, then its window's frames until what
/// moves by itself has run its course (a scroll bar shows as the tree grows past its view, and fades a second after:
/// longer than the frames a window is allowed to ask for in a row).
/// </remarks>
internal sealed class DevToolsHarness : IDisposable
{
    public DevToolsHarness(string targetSocket, Size? size = null, bool closeWithTarget = false)
    {
        Platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions
        {
            CheckDamage = true,
            CheckSceneLifetime = true,
            CheckAccessibility = true,
        }));
        App = new DevToolsApp(targetSocket, closeWithTarget);
        Platform.Launch(App);
        View = Platform.Views[^1];
        if (size is { } resized) View.Resize(resized);
        View.SetFocus(true);
        // A refresh interval apart: DevTools runs in real time, so a timer may have started something moving (a scroll
        // bar fading) by the time frames are made; frames at one moment would never let it finish.
        Session = new WindowSession(Platform, View, App.MainWindow!, FramePacing.RefreshInterval, auditLayout: true);
        Session.Frames();
    }

    public HeadlessPlatform Platform { get; }

    public DevToolsApp App { get; }

    public Inspector Inspector => App.Inspector!;

    public HeadlessView View { get; }

    public WindowSession Session { get; }

    public WindowDriver Driver => Session.Driver;

    /// <summary>
    /// Runs DevTools in real time until <paramref name="condition"/> holds, then the frames its window asks for until it
    /// is still.
    /// </summary>
    public void Await(Func<bool> condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        Platform.RunInRealTime(condition, expression: expression);
        Session.Settle();
    }

    /// <summary>Runs DevTools in real time for <paramref name="time"/>.</summary>
    public void RunFor(TimeSpan time)
    {
        var done = false;
        using var timer = Platform.Dispatcher.PostDelayed(time, () => done = true);
        // The limit is scaled for a busy machine as given, so the default wait's ten seconds go in unscaled.
        Platform.RunInRealTime(() => done, time + TimeSpan.FromSeconds(10));
        Session.Settle();
    }

    /// <summary>Does something on DevTools' UI thread, as its own events do.</summary>
    public void OnUi(Action action)
    {
        Platform.Dispatcher.Post(action);
        Platform.RunPending();
        Session.Frames();
    }

    public void Dispose()
    {
        if (!View.IsClosed) View.Dispose();
    }
}
