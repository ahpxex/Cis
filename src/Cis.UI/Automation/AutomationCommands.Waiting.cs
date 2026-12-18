using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Cis.Platform;

namespace Cis.UI.Automation;

// Waiting: for something to show or go, and for the window to settle.
internal sealed partial class AutomationCommands
{
    // ---- Waiting -------------------------------------------------------------------------------------------

    private async Task WaitAsync(JsonElement request, Reply reply, CancellationToken cancellation)
    {
        var query = Query(request, "wait for");
        var gone = Bool(request, "gone") ?? false;
        var timeout = Seconds(request, "timeout", 10);
        var window = await Ui(() => SelectWindow(request), cancellation).ConfigureAwait(false);
        var clock = Stopwatch.StartNew();
        while (true)
        {
            await SettleAsync(window, timeout - clock.Elapsed, reply, cancellation).ConfigureAwait(false);
            var found = await Ui(() => window.IsOpen
                    ? Seek(request, query, new WindowDriver(Current(window)).Nodes()).Select(WindowDriver.DescribeNode).ToList()
                    : [],
                cancellation).ConfigureAwait(false);
            if (gone ? found.Count == 0 : found.Count > 0)
            {
                reply.Text = gone ? $"Nothing is {Sought(request, query)}." : string.Join("\n", found);
                return;
            }
            if (clock.Elapsed >= timeout)
            {
                var tree = await Ui(() => window.IsOpen ? new WindowDriver(Current(window)).DescribeTree() : "(the window closed)", cancellation).ConfigureAwait(false);
                throw new AutomationException(string.Create(CultureInfo.InvariantCulture,
                    $"After {timeout.TotalSeconds:0.#} s, {(gone ? "something is still" : "nothing is")} {Sought(request, query)}. The window has:\n{tree}"));
            }
            await Task.Delay(50, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// What a request seeks in the accessibility tree (<see cref="NodeQuery"/>): a node read as <c>label</c> (exactly,
    /// or as <c>match</c> says: "prefix" or "contains"), with <c>role</c>, reading as <c>value</c>, and checked,
    /// selected, expanded or at a level as <c>checked</c>, <c>selected</c>, <c>expanded</c> and <c>level</c> say.
    /// </summary>
    private static NodeQuery Query(JsonElement request, string verb)
    {
        var label = String(request, "label");
        var role = Role(request);
        if (label is null && role is null) throw new AutomationException($"Say what to {verb}: a \"label\", a \"role\", or both.");
        var match = String(request, "match") ?? "exact";
        return new NodeQuery
        {
            Label = label,
            Match = match switch
            {
                "exact" => LabelMatch.Exact,
                "prefix" => LabelMatch.Prefix,
                "contains" => LabelMatch.Contains,
                _ => throw new AutomationException($"A label matches \"exact\", \"prefix\" or \"contains\", not \"{match}\"."),
            },
            Role = role,
            Value = String(request, "value"),
            Checked = Bool(request, "checked"),
            Selected = Bool(request, "selected"),
            Expanded = Bool(request, "expanded"),
            Level = Int(request, "level"),
        };
    }

    /// <summary>
    /// Lets the window show everything it was told: draws a frame whenever it asks for one (even while hidden) and
    /// lets the app's posted work run between, until three checks in a row find it asking for none, or asking only
    /// because something animates (which asks for every frame); or for up to <paramref name="timeout"/>.
    /// </summary>
    private async Task SettleAsync(Window window, TimeSpan timeout, Reply reply, CancellationToken cancellation)
    {
        if (timeout <= TimeSpan.Zero) return;
        var clock = Stopwatch.StartNew();
        var quiet = 0;
        while (clock.Elapsed < timeout)
        {
            var state = await Ui(() =>
            {
                if (!window.IsOpen) return (Closed: true, Busy: false, Animating: false);
                var requested = window.IsFrameRequested;
                // What animates for good doesn't keep it from settling; an animation moving to a target does, until it
                // arrives, even beside one that animates for good.
                var busy = !window.IsSettled;
                var animating = window.IsAnimating;
                if (requested)
                {
                    _ = Capture(window);
                    window.DrawAskedFrames();
                }
                return (Closed: false, Busy: busy, Animating: animating);
            }, cancellation).ConfigureAwait(false);
            if (state.Closed)
            {
                reply.Settled = true;
                return;
            }
            reply.Animating = state.Animating;
            quiet = state.Busy ? 0 : quiet + 1;
            if (quiet == 3)
            {
                reply.Settled = true;
                return;
            }
            // Work the app posted, or a reply from another thread, may still ask for a frame.
            await Task.Delay(15, cancellation).ConfigureAwait(false);
        }
        reply.Settled = false;
        reply.FrameRequests = await Ui(() => window.IsOpen ? window.DescribeFrameRequests() : null, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// <paramref name="window"/>, laid out for what it was told last: a frame it asks for is drawn first, so what is
    /// read from it is current even right after input, or while something animates. Call on the UI thread.
    /// </summary>
    private static Window Current(Window window)
    {
        if (!window.IsOpen) throw new AutomationException("The window closed.");
        if (window.IsFrameRequested)
        {
            _ = Capture(window);
            window.DrawAskedFrames();
        }
        if (!window.IsOpen) throw new AutomationException("The window closed.");
        return window;
    }

    private static IViewCapture Capture(Window window) =>
        window.View as IViewCapture ?? throw new AutomationException("The window's platform doesn't draw frames for automation.");

    /// <summary>Runs <paramref name="func"/> on the UI thread.</summary>
    private Task<T> Ui<T>(Func<T> func, CancellationToken cancellation)
    {
        var dispatcher = _app.Dispatcher;
        if (dispatcher.HasShutDown) throw new AutomationException("The app stopped.");
        return dispatcher.InvokeAsync(func).WaitAsync(s_uiPatience, cancellation);
    }
}
