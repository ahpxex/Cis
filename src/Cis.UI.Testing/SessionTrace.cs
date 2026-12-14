using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using Cis.Graphics;
using Cis.Platform.Headless;
using Path = System.IO.Path;

namespace Cis.UI.Testing;

/// <summary>When a session writes its trace: what each step did and what the window looked like after it.</summary>
public enum TraceMode
{
    /// <summary>Nothing is recorded.</summary>
    Off,

    /// <summary>Steps are recorded, and written out when the test fails (the session's own checks, or <see cref="AppSession.MarkFailed"/>).</summary>
    OnFailure,

    /// <summary>Steps are recorded and written out when the session ends, failed or not.</summary>
    Always,
}

/// <summary>
/// The steps a session took (actions, expectations, script commands, the clock moved): each with when it ran, how long
/// it took, what failed in it, the window's accessibility tree after it, and a screenshot after it for the last few
/// steps. <see cref="Write"/> writes them as a folder a browser opens: <c>trace.html</c> and the screenshots beside it.
/// </summary>
/// <remarks>
/// Screenshots are kept as the renderer's pixels for the last <see cref="ScreenshotsKept"/> steps, their buffers reused,
/// and encoded only when the trace is written, so recording costs a copy of the frame and the tree's text.
/// </remarks>
internal sealed class SessionTrace(int screenshotsKept)
{
    private readonly List<Step> _steps = [];

    /// <summary>How many of the last steps keep their screenshot.</summary>
    public int ScreenshotsKept { get; } = screenshotsKept;

    public int Count => _steps.Count;

    /// <summary>Records a step, with the window as it is now (null if the session has none open).</summary>
    public void Record(string action, TimeSpan clock, TimeSpan duration, string? error, Window? window, HeadlessView? view)
    {
        var step = new Step(_steps.Count + 1, action, clock, duration, error);
        if (window is { IsOpen: true } && view is { IsClosed: false })
        {
            try
            {
                step.Tree = new WindowDriver(window).DescribeTree();
                if (error is not null) step.Layout = window.DescribeLayout();
                Capture(step, view);
            }
            catch (InvalidOperationException ex)
            {
                // A window that can't be read now (closing under the step) leaves its step without the picture.
                step.Tree = $"(the window couldn't be read: {ex.Message})";
            }
        }
        _steps.Add(step);
    }

    private void Capture(Step step, HeadlessView view)
    {
        if (ScreenshotsKept == 0 || view.PixelWidth == 0 || view.PixelHeight == 0) return;
        var pixels = view.Pixels;
        byte[]? buffer = null;
        // The oldest step still holding a screenshot gives its buffer up once as many as are kept hold one.
        var holding = 0;
        Step? oldest = null;
        foreach (var each in _steps)
        {
            if (each.Pixels is null) continue;
            holding++;
            oldest ??= each;
        }
        if (holding >= ScreenshotsKept && oldest is not null)
        {
            buffer = oldest.Pixels;
            oldest.Pixels = null;
        }
        if (buffer is null || buffer.Length != pixels.Length) buffer = new byte[pixels.Length];
        pixels.CopyTo(buffer);
        step.Pixels = buffer;
        step.Width = view.PixelWidth;
        step.Height = view.PixelHeight;
    }

    /// <summary>Writes the trace into <paramref name="folder"/> (made if missing, its old trace replaced); returns the path of its <c>trace.html</c>.</summary>
    public string Write(string folder, string title, string? failure)
    {
        Directory.CreateDirectory(folder);
        foreach (var old in Directory.EnumerateFiles(folder, "step-*.png")) File.Delete(old);
        var html = new StringBuilder();
        html.Append("""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>
            """).Append(Escape(title)).Append("""
            </title>
            <style>
            :root { --bg: #fff; --fg: #1d1d1f; --muted: #6e6e73; --line: #e5e5ea; --panel: #f5f5f7; --bad: #c4291c; --bad-bg: #fdecea; color-scheme: light dark; }
            @media (prefers-color-scheme: dark) { :root { --bg: #1c1c1e; --fg: #f2f2f7; --muted: #a1a1a6; --line: #38383a; --panel: #2c2c2e; --bad: #ff6961; --bad-bg: #3a1f1d; } }
            body { margin: 0; padding: 24px 16px; background: var(--bg); color: var(--fg); font: 14px/1.45 -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif; }
            main { max-width: 1100px; margin: 0 auto; }
            h1 { font-size: 20px; margin: 0 0 4px; }
            p.summary { color: var(--muted); margin: 0 0 20px; }
            pre { white-space: pre-wrap; word-break: break-word; font: 12px/1.4 ui-monospace, Menlo, monospace; margin: 8px 0 0; }
            .failure { background: var(--bad-bg); color: var(--bad); border-radius: 8px; padding: 12px; margin-bottom: 20px; }
            .failure pre { color: var(--fg); }
            section { border-top: 1px solid var(--line); padding: 14px 0; }
            section header { display: flex; flex-wrap: wrap; gap: 4px 12px; align-items: baseline; }
            .n { color: var(--muted); font-variant-numeric: tabular-nums; min-width: 2.5em; }
            .action { font-weight: 600; word-break: break-word; }
            .time { color: var(--muted); font-size: 12px; font-variant-numeric: tabular-nums; }
            section.failed .action { color: var(--bad); }
            section .error { background: var(--bad-bg); border-radius: 8px; padding: 8px 10px; }
            img { display: block; max-width: 100%; height: auto; margin-top: 10px; border: 1px solid var(--line); border-radius: 6px; image-rendering: pixelated; }
            details { margin-top: 8px; }
            summary { cursor: pointer; color: var(--muted); }
            details pre { background: var(--panel); border-radius: 6px; padding: 8px 10px; overflow-x: auto; }
            </style>
            </head>
            <body>
            <main>
            """);
        html.Append("<h1>").Append(Escape(title)).Append("</h1>\n");
        html.Append(CultureInfo.InvariantCulture, $"<p class=\"summary\">{_steps.Count} step{(_steps.Count == 1 ? "" : "s")}; the clock is the app's, the time each took is real.</p>\n");
        if (failure is not null) html.Append("<div class=\"failure\"><strong>Failed</strong><pre>").Append(Escape(failure)).Append("</pre></div>\n");
        foreach (var step in _steps)
        {
            html.Append(step.Error is null ? "<section>" : "<section class=\"failed\">");
            html.Append(CultureInfo.InvariantCulture, $"<header><span class=\"n\">{step.Number}</span><span class=\"action\">{Escape(step.Action)}</span>");
            html.Append(CultureInfo.InvariantCulture, $"<span class=\"time\">at {step.Clock.TotalSeconds:0.000} s · took {step.Duration.TotalMilliseconds:0.#} ms</span></header>\n");
            if (step.Error is not null) html.Append("<pre class=\"error\">").Append(Escape(step.Error)).Append("</pre>\n");
            if (step.Pixels is { } pixels)
            {
                var file = string.Create(CultureInfo.InvariantCulture, $"step-{step.Number:000}.png");
                File.WriteAllBytes(Path.Combine(folder, file), PngEncoder.EncodePremultipliedBgra(step.Width, step.Height, pixels, CompressionLevel.Fastest));
                html.Append(CultureInfo.InvariantCulture, $"<img src=\"{file}\" width=\"{step.Width}\" height=\"{step.Height}\" alt=\"The window after step {step.Number}\">\n");
            }
            if (step.Tree is not null) html.Append("<details><summary>Accessibility tree</summary><pre>").Append(Escape(step.Tree)).Append("</pre></details>\n");
            if (step.Layout is not null) html.Append("<details open><summary>Layout</summary><pre>").Append(Escape(step.Layout)).Append("</pre></details>\n");
            html.Append("</section>\n");
        }
        html.Append("</main>\n</body>\n</html>\n");
        var path = Path.Combine(folder, "trace.html");
        File.WriteAllText(path, html.ToString());
        return path;
    }

    private static string Escape(string text) => WebUtility.HtmlEncode(text);

    private sealed class Step(int number, string action, TimeSpan clock, TimeSpan duration, string? error)
    {
        public int Number { get; } = number;
        public string Action { get; } = action;
        public TimeSpan Clock { get; } = clock;
        public TimeSpan Duration { get; } = duration;
        public string? Error { get; } = error;
        public string? Tree { get; set; }
        public string? Layout { get; set; }
        public byte[]? Pixels { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }
}
