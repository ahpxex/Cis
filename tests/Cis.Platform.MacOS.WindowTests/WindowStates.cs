using System.Diagnostics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>How long AppKit's animations of a window (minimizing, zooming) may take.</summary>
    private static readonly TimeSpan s_windowAnimation = TimeSpan.FromSeconds(4);

    /// <summary>
    /// A window's states and options as AppKit has them: minimized into the Dock and back, zoomed and back, hidden by the
    /// app and shown again (drawn, when it opened hidden), activated, kept to a largest size, what the user may do with
    /// it, the file it shows, and tabs. On windows of their own, so the script's window stays shown throughout.
    /// </summary>
    private async Task WindowStates(MacView view)
    {
        Step("window states");
        var app = new RecordingApp(_ => { });
        var states = (MacView)_platform!.CreateView(new ViewOptions { Title = "Cis window tests (states)", Size = new Size(320, 220) }, app);
        try
        {
            // An app that isn't active (macOS didn't let the one started from a terminal become so) opens its window behind
            // the active app's: put in front, it can be seen hiding and showing.
            Msg.SendVoid(states.Window, Sel.Get("orderFrontRegardless"));
            await Frames(2);
            var before = states.Placement!.Value;

            // Minimized: told once the animation is done, hidden meanwhile, and back where it was.
            var seen = IsSeen(states);
            app.Calls.Clear();
            Check(states.TrySetMinimized(true), "the window is asked to minimize");
            if (await WithinTime(s_windowAnimation, () => states.Placement!.Value.IsMinimized))
            {
                Check(Msg.SendBool(states.Window, Sel.Get("isMiniaturized")), "AppKit has it in the Dock");
                Check(states.Placement == before with { IsMinimized = true }, $"minimized, it says where it comes back to: {states.Placement}");
                Check(!states.TryMove(Point.Zero) && !states.TryResize(new Size(100, 100)), "a minimized window can't be moved or resized");
                await WithinTime(s_windowAnimation, () => app.Calls.Contains("hidden"));
                CheckHeardHidden(app, seen);
                Check(states.TrySetMinimized(false), "the window is asked to come back");
                Check(await WithinTime(s_windowAnimation, () => !states.Placement!.Value.IsMinimized), $"it comes back: {states.Placement}");
                Check(states.Placement == before, $"where it was: {states.Placement}, was {before}");
            }
            else
            {
                _notChecked.Add($"window states: the window wasn't minimized within {s_windowAnimation.TotalSeconds:F0} s");
            }

            // Zoomed: as large as its screen allows, its bounds where it goes back to.
            app.Placements.Clear();
            Check(states.TrySetMaximized(true), "the window is asked to zoom");
            Check(Msg.SendBool(states.Window, Sel.Get("isZoomed")), "AppKit has it zoomed");
            Check(states.Placement == before with { IsMaximized = true }, $"zoomed, it says where it goes back to: {states.Placement}, was {before}");
            Check(app.Placements.Count > 0 && app.Placements[^1] == states.Placement, $"the handler was told: {string.Join(", ", app.Placements)}");
            Check(states.Metrics.Size.Width > before.Bounds.Width, $"it is larger: {states.Metrics.Size}");
            Check(states.TrySetMaximized(false), "the window is asked back from zooming");
            Check(!Msg.SendBool(states.Window, Sel.Get("isZoomed")) && states.Placement == before, $"it is back where it was: {states.Placement}, was {before}");

            // Hidden by the app: off screen, told hidden, and shown again where it was.
            seen = IsSeen(states);
            app.Calls.Clear();
            Check(states.TrySetHidden(true) && states.IsHidden, "the window is hidden");
            Check(!Msg.SendBool(states.Window, Sel.Get("isVisible")), "AppKit has it off screen");
            CheckHeardHidden(app, seen);
            Check(states.TrySetHidden(false) && !states.IsHidden, "the window is shown");
            Check(Msg.SendBool(states.Window, Sel.Get("isVisible")), "AppKit has it on screen");
            await WithinTime(TimeSpan.FromSeconds(2), () => app.Calls.Contains("shown"));
            Check(app.Calls.Contains("shown"), $"the handler hears it is shown: {app.Describe()}");
            Check(states.Placement == before, $"where it was: {states.Placement}");

            // Kept to a largest size: AppKit holds the user's resizing to it, and a larger window shrinks to it.
            Check(states.TrySetMaxSize(new Size(260, 180)), "the largest size is set");
            var most = Msg.SendSize(states.Window, Sel.Get("contentMaxSize"));
            Check(most.Width == 260 && most.Height == 180, $"AppKit holds the user's resizing to it: contentMaxSize {most.Width}x{most.Height}");
            Check(states.Metrics.Size == new Size(260, 180), $"a window larger shrinks to it: {states.Metrics.Size}");
            states.TryResize(new Size(500, 500));
            Check(states.Metrics.Size == new Size(260, 180), $"a resize asked for stops at it: {states.Metrics.Size}");
            Check(states.TrySetMaxSize(new Size(float.PositiveInfinity, float.PositiveInfinity)), "the largest size is taken away");
            most = Msg.SendSize(states.Window, Sel.Get("contentMaxSize"));
            Check(most.Width >= float.MaxValue && most.Height >= float.MaxValue, $"AppKit's own none: {most.Width}x{most.Height}");

            // What the user may do: the window's buttons and styles follow, and full screen with maximizing.
            const nint Abilities = NS.WindowStyleClosable | NS.WindowStyleMiniaturizable | NS.WindowStyleResizable;
            Check(states.TrySetAbilities(WindowAbilities.None), "the user may do nothing with the window");
            var style = Msg.Send(states.Window, Sel.Get("styleMask"));
            Check((style & Abilities) == 0 && (style & NS.WindowStyleTitled) != 0, $"it has no close, minimize or resize: style {style:X}");
            var zoom = Msg.Send(states.Window, Sel.Get("standardWindowButton:"), NS.WindowZoomButton);
            Check(zoom == 0 || !Msg.SendBool(zoom, Sel.Get("isEnabled")), "its zoom button is disabled");
            Check((Msg.Send(states.Window, Sel.Get("collectionBehavior")) & NS.WindowCollectionFullScreenNone) != 0, "the user can't put it in full screen");
            Check(states.TrySetMaximized(true) && Msg.SendBool(states.Window, Sel.Get("isZoomed")), "the app can still zoom it");
            states.TrySetMaximized(false);
            Check(states.TrySetAbilities(WindowAbilities.All), "the user may do everything again");
            style = Msg.Send(states.Window, Sel.Get("styleMask"));
            Check((style & Abilities) == Abilities, $"it has close, minimize and resize again: style {style:X}");
            Check(zoom == 0 || Msg.SendBool(zoom, Sel.Get("isEnabled")), "its zoom button is enabled again");
            var behavior = Msg.Send(states.Window, Sel.Get("collectionBehavior"));
            Check((behavior & NS.WindowCollectionFullScreenPrimary) != 0 && (behavior & NS.WindowCollectionFullScreenNone) == 0, $"it may go into full screen again: behavior {behavior:X}");

            // Its file, and the mark of changes not saved.
            var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-window-tests-{Environment.ProcessId}.txt");
            File.WriteAllText(file, "a window's file");
            try
            {
                Check(states.TrySetRepresentedFile(file), "the window is given its file");
                Check(states.RepresentedFile == file, $"AppKit has the file: {states.RepresentedFile}");
                Check(states.TrySetDocumentEdited(true) && states.DocumentEdited, "AppKit marks it edited");
                Check(states.TrySetDocumentEdited(false) && !states.DocumentEdited, "and no longer");
                Check(states.TrySetRepresentedFile(null) && states.RepresentedFile is null, $"and has no file again: {states.RepresentedFile}");
            }
            finally
            {
                File.Delete(file);
            }

            // Activated: in front with the keyboard, the app coming forward, as far as macOS lets it.
            Check(states.TrySetHidden(true), "the window is hidden again");
            Check(states.TryActivate(), "the window is activated");
            Check(Msg.SendBool(states.Window, Sel.Get("isVisible")) && !states.IsHidden, "activating it shows it");
            if (Msg.SendBool(App, Sel.Get("isActive")))
            {
                await WithinTime(TimeSpan.FromSeconds(2), () => Msg.SendBool(states.Window, Sel.Get("isKeyWindow")));
                Check(Msg.SendBool(states.Window, Sel.Get("isKeyWindow")), "it has the keyboard");
            }
            else
            {
                _notChecked.Add("window states: activating a window gives it the keyboard (macOS kept the terminal the tests started from in front)");
            }
        }
        finally
        {
            states.Dispose();
        }

        // Opened hidden: off screen until shown, and drawn as it shows.
        var hiddenApp = new RecordingApp(_ => { });
        var hidden = (MacView)_platform.CreateView(new ViewOptions { Title = "Cis window tests (hidden)", Size = new Size(200, 120), Hidden = true }, hiddenApp);
        try
        {
            await Frames(2);
            Check(hidden.IsHidden && !Msg.SendBool(hidden.Window, Sel.Get("isVisible")), "a window opened hidden is off screen");
            Check(hidden.Statistics.Produced == 0, $"and produces no frame meanwhile: {hidden.Statistics.Produced}");
            Check(hidden.TrySetHidden(false), "it is shown");
            Check(hidden.Statistics.Produced == 1, $"its first frame is produced as it shows: {hidden.Statistics.Produced}");
            Check(Msg.SendBool(hidden.Window, Sel.Get("isVisible")), "AppKit has it on screen");
        }
        finally
        {
            hidden.Dispose();
        }

        // Tabs: windows of one group as tabs of one window; a window of none is never one.
        var first = (MacView)_platform.CreateView(new ViewOptions { Title = "Cis window tests (tab 1)", Size = new Size(260, 160), TabGroup = "cis-window-tests" }, new RecordingApp(_ => { }));
        var second = (MacView)_platform.CreateView(new ViewOptions { Title = "Cis window tests (tab 2)", Size = new Size(260, 160), TabGroup = "cis-window-tests" }, new RecordingApp(_ => { }));
        var loose = (MacView)_platform.CreateView(new ViewOptions { Title = "Cis window tests (no tabs)", Size = new Size(260, 160) }, new RecordingApp(_ => { }));
        try
        {
            await Frames(2);
            Check(Msg.Send(loose.Window, Sel.Get("tabbingMode")) == NS.WindowTabbingModeDisallowed, "a window of no group is never tabbed");
            Check(!first.TryAddTab(loose), "a window of no group isn't added as a tab");
            Check(first.TryAddTab(second), "a window of the group is added as a tab");
            Check(first.TabCount == 2 && second.TabCount == 2, $"the two are tabs of one window: {first.TabCount}, {second.TabCount}");
        }
        finally
        {
            first.Dispose();
            second.Dispose();
            loose.Dispose();
        }

        // The script's window takes the keyboard back, as it had it.
        Msg.SendVoid(view.Window, Sel.Get("makeKeyAndOrderFront:"), 0);
        await Frames(2);
    }

    /// <summary>Whether any of the window can be seen (<c>NSWindowOcclusionStateVisible</c>): not covered by other windows.</summary>
    private static bool IsSeen(MacView view) => (Msg.Send(view.Window, Sel.Get("occlusionState")) & 2) != 0;

    /// <summary>
    /// That the handler heard its window hidden, if it could be seen before: a window covered all along (by the active
    /// app's) was hidden for the handler already.
    /// </summary>
    private void CheckHeardHidden(RecordingApp app, bool seen)
    {
        if (seen) Check(app.Calls.Contains("hidden"), $"the handler hears it is hidden: {app.Describe()}");
        else NotChecked("the handler hearing its window hidden: the window was covered by another app's before");
    }

    /// <summary>Whether <paramref name="done"/> came true within <paramref name="limit"/>, asked every 50 ms on the UI thread.</summary>
    private async Task<bool> WithinTime(TimeSpan limit, Func<bool> done)
    {
        var started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < limit)
        {
            if (done()) return true;
            // A frame of the script's window, rather than a delay: progress for the watchdog too.
            await Frames(1);
        }
        return done();
    }
}
