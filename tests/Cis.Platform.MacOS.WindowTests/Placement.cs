using System.Diagnostics;
using Cis.Interop.ObjC;
using Cis.Threading;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>
    /// Where the window is on the desktop: moved by the app and told to the handler as AppKit has it, and windows opened
    /// where a placement was kept, or centered when that is on no screen.
    /// </summary>
    private async Task Placement(MacView view)
    {
        Step("placement");
        var start = view.Placement;
        Check(start is { IsFullScreen: false } at && at.Bounds.Size == view.Metrics.Size, $"the window says where it is, at its size: {start}");
        _placements.Clear();
        Check(view.TryMove(new Point(80, 120)), "the window moves");
        await Frames(1);
        var moved = view.Placement!.Value;
        Check(moved.Bounds.Position == new Point(80, 120), $"it is where it was moved to: {moved}");
        Check(DesktopTopLeft(view) == new Point(80, 120), $"AppKit has its content there too, y down from the main screen's top: {DesktopTopLeft(view)}");
        Check(_placements.Count > 0 && _placements[^1] == moved, $"the handler was told: {string.Join(", ", _placements)}");

        var kept = new WindowPlacement(new Rect(90, 140, 320, 210), false);
        var reopened = (MacView)_platform!.CreateView(new ViewOptions { Title = "Cis window tests (kept)", Size = new Size(200, 120), Placement = kept }, new RecordingApp(_ => { }));
        try
        {
            Check(reopened.Placement == kept, $"a window opens where its placement was kept, at its size: {reopened.Placement}");
            Check(DesktopTopLeft(reopened) == kept.Bounds.Position, $"AppKit has it there: {DesktopTopLeft(reopened)}");
        }
        finally
        {
            reopened.Dispose();
        }

        // Kept on a display since unplugged: centered, as a new window is, at the size kept.
        var lost = (MacView)_platform.CreateView(
            new ViewOptions { Title = "Cis window tests (lost)", Placement = new WindowPlacement(new Rect(-30000, 50, 320, 210), false) }, new RecordingApp(_ => { }));
        try
        {
            var placed = Msg.SendRect(lost.Window, Sel.Get("frame"));
            Msg.SendVoid(lost.Window, Sel.Get("center"));
            var centered = Msg.SendRect(lost.Window, Sel.Get("frame"));
            Check(lost.Metrics.Size == new Size(320, 210), $"a window kept on no screen opens at the size kept: {lost.Metrics.Size}");
            Check(placed.X == centered.X && placed.Y == centered.Y, $"and centered: at {placed.X}, {placed.Y}, centered at {centered.X}, {centered.Y}");
        }
        finally
        {
            lost.Dispose();
        }
        view.TryMove(start!.Value.Bounds.Position);
        await Frames(1);
    }

    /// <summary>Where AppKit has the window's content: its top-left corner on the desktop, y down from the main screen's top.</summary>
    internal static Point DesktopTopLeft(MacView view)
    {
        using var pool = AutoreleasePool.Push();
        var content = Msg.SendRect(view.Window, Sel.Get("contentRectForFrameRect:"), Msg.SendRect(view.Window, Sel.Get("frame")));
        var screens = Msg.Send(ObjCRuntime.GetClass("NSScreen"), Sel.Get("screens"));
        var main = Msg.SendRect(Msg.Send(screens, Sel.Get("objectAtIndex:"), 0), Sel.Get("frame"));
        return new Point((float)content.X, (float)(main.Y + main.Height - (content.Y + content.Height)));
    }
}

internal sealed partial class LaterRuns
{
    /// <summary>How long a transition into or out of full screen may take: AppKit animates it over about a second.</summary>
    private static readonly TimeSpan s_transition = TimeSpan.FromSeconds(4);

    /// <summary>
    /// A window into full screen and back, as the app asks: told only once each transition is done, filling its screen
    /// in between, and back where it was after; a request made during a transition is the one kept. Then windows that
    /// open in full screen, as one kept so does and as an app asks right after making it (as <c>Window.Open</c> does).
    /// Runs of their own, as the window moves to a space of its own meanwhile.
    /// </summary>
    private void FullScreen()
    {
        // Four transitions of about a second each, each given s_transition.
        var limit = 5 * s_transition;
        Run("full screen and back", app => Dispatcher.UIThread.Post(async () =>
        {
            var view = (MacView)app.View!;
            try
            {
                await Within(TimeSpan.FromMilliseconds(300), () => false);
                var before = view.Placement!.Value;
                app.Placements.Clear();
                Check(view.TrySetFullScreen(true), "full screen is asked for");
                Check(!view.Placement!.Value.IsFullScreen && app.Placements.Count == 0, "nothing is told before the request returns");
                if (!await Within(s_transition, () => view.Placement!.Value.IsFullScreen))
                {
                    _notChecked.Add($"full screen: the window wasn't in full screen within {s_transition.TotalSeconds:F0} s (the system may not move an inactive app's window)");
                    return;
                }
                Check(app.Placements.Count == 1 && app.Placements[0] == before with { IsFullScreen = true },
                    $"the handler was told once, with where the window goes back to: {string.Join(", ", app.Placements)}");
                using (AutoreleasePool.Push())
                {
                    var screen = Msg.SendRect(Msg.Send(view.Window, Sel.Get("screen")), Sel.Get("frame"));
                    Check(view.Metrics.Size.Width == (float)screen.Width, $"the window fills its screen's width: {view.Metrics.Size}, screen {screen}");
                }
                Check(!view.TryMove(Point.Zero) && !view.TryResize(new Size(300, 200)), "a window in full screen can't be moved or resized");

                // Asked out and in again at once: the last request is the one kept, so it goes out and back in.
                var told = app.Placements.Count;
                view.TrySetFullScreen(false);
                view.TrySetFullScreen(true);
                await Within(2 * s_transition, () => app.Placements.Count >= told + 2);
                Check(view.Placement!.Value.IsFullScreen, $"asked out and back in, it is in full screen: {view.Placement}, told {string.Join(", ", app.Placements)}");

                await Leave(view, before);
            }
            catch (Exception ex)
            {
                Check(false, ex.ToString());
            }
            finally
            {
                view.Dispose();
            }
        }), (app, thrown) => Check(thrown is null, $"the run returned: {thrown}"), limit);

        var kept = new WindowPlacement(new Rect(120, 140, 300, 200), true);
        Run("opening in full screen as kept", app => Dispatcher.UIThread.Post(async () => await OpensInFullScreen(app, kept)),
            (app, thrown) => Check(thrown is null, $"the run returned: {thrown}"), limit, kept);
        Run("asking for full screen as the window opens", app =>
        {
            // Right after the view is made, in the same turn of the event loop, as Window.Open does for a window asked
            // to open in full screen without a placement kept.
            app.View!.TrySetFullScreen(true);
            var opened = app.View.Placement!.Value;
            Dispatcher.UIThread.Post(async () => await OpensInFullScreen(app, opened with { IsFullScreen = true }));
        }, (app, thrown) => Check(thrown is null, $"the run returned: {thrown}"), limit);
    }

    /// <summary>Checks that the app's window, opening, goes into full screen and back to <paramref name="kept"/>'s bounds; closes it.</summary>
    private async Task OpensInFullScreen(RecordingApp app, WindowPlacement kept)
    {
        var view = (MacView)app.View!;
        try
        {
            if (!await Within(s_transition, () => view.Placement!.Value.IsFullScreen))
            {
                Check(false, $"the window went into full screen within {s_transition.TotalSeconds:F0} s: {view.Placement}");
                return;
            }
            Check(view.Placement == kept, $"it goes back to where it opened: {view.Placement}");
            await Leave(view, kept with { IsFullScreen = false });
        }
        catch (Exception ex)
        {
            Check(false, ex.ToString());
        }
        finally
        {
            view.Dispose();
        }
    }

    /// <summary>Takes the view out of full screen and checks it is back at <paramref name="before"/>.</summary>
    private async Task Leave(MacView view, WindowPlacement before)
    {
        view.TrySetFullScreen(false);
        if (!await Within(s_transition, () => !view.Placement!.Value.IsFullScreen))
        {
            Check(false, $"the window left full screen within {s_transition.TotalSeconds:F0} s");
            return;
        }
        Check(view.Placement == before, $"back where it was: {view.Placement}, was {before}");
        // The placement is read from the window, the metrics come with the view's own resize, which AppKit may make
        // after it says the window left full screen (seen on a busy machine): wait for it rather than read it once.
        Check(await Within(s_transition, () => view.Metrics.Size == before.Bounds.Size), $"at its size: {view.Metrics.Size}");
    }

    /// <summary>Whether <paramref name="done"/> came true within <paramref name="limit"/>, asked every 50 ms on the UI thread.</summary>
    private static async Task<bool> Within(TimeSpan limit, Func<bool> done)
    {
        var started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < limit)
        {
            if (done()) return true;
            await Task.Delay(50);
        }
        return done();
    }
}
