using System.Diagnostics;
using Cis.Platform.WebChecks;
using Cis.Threading;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// A run of the platform of its own for web pages: what every backend's do (<see cref="WebViewChecks"/>), then what is
/// Windows': the engine's window is in a child window of the view's, which clips it; the keyboard goes between the two
/// and the view has it all the while, Tab leaves the page at its ends, automation's pointer over it is the page's, and
/// another process finds the page through UI Automation.
/// </summary>
internal sealed class WebPages
{
    // Over the engine's first start on a fresh machine, which WebViewChecks waits up to 90 seconds for on CI.
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(180);

    private readonly List<string> _failures = [];
    private readonly List<string> _notChecked = [];

    public void Run()
    {
        var ended = false;
        using var watchdog = new Timer(_ =>
        {
            if (ended) return;
            Console.Error.WriteLine($"window tests: the web pages' run didn't end within {s_limit.TotalSeconds} s");
            foreach (var failure in _failures.ToArray()) Console.Error.WriteLine($"FAILED: {failure}");
            Environment.Exit(3);
        }, null, s_limit, Timeout.InfiniteTimeSpan);
        try
        {
            WinPlatform.Run(new RecordingApp(app => Dispatcher.UIThread.Post(() => _ = Script(app))));
        }
        catch (Exception ex)
        {
            _failures.Add($"web: the run failed: {ex}");
        }
        ended = true;
    }

    public int Report()
    {
        foreach (var failure in _failures) Console.Error.WriteLine($"FAILED: {failure}");
        foreach (var what in _notChecked) Console.WriteLine($"NOT CHECKED: {what}");
        return _failures.Count == 0 ? 0 : 1;
    }

    private async Task Script(RecordingApp app)
    {
        var view = (WinView)app.View!;
        try
        {
            if (app.Platform!.WebViews!.Problem is { } problem)
            {
                // Without the runtime the app is told so: that much is checked.
                _notChecked.Add($"web pages: {problem}");
                return;
            }
            view.TryResize(new Size(400, 300));
            var checks = new WebViewChecks(app.Platform!, view, _failures.Add);
            await checks.RunAsync();
            await InTheWindow(app, view, checks);
        }
        catch (Exception ex)
        {
            _failures.Add($"web: the script failed: {ex}");
        }
        finally
        {
            view.Dispose();
        }
    }

    private async Task InTheWindow(RecordingApp app, WinView view, WebViewChecks checks)
    {
        checks.Step("in the window");
        var recorder = new WebViewChecks.Recorder();
        using var web = (WinWebView)app.Platform!.WebViews!.Create(new WebViewOptions { KeepsData = false, MessageOrigins = [WebOrigins.Html] }, recorder);
        web.LoadHtml(WebViewChecks.InputPage);
        web.Show(view, WebViewChecks.PageBounds, WebViewChecks.PageBounds);
        checks.Check(await WebViewChecks.Until(() => recorder.Loaded == 1), "the page loads");
        checks.Check(IsChild(view.Handle, web.HostHandle) != 0 && IsWindowVisible(web.HostHandle) != 0, "it is in the view's window, clipped");
        checks.Check(Place(view, web) == (40, 60, 320, 200), $"at its bounds: {Place(view, web)}");
        web.Show(view, WebViewChecks.PageBounds, new Rect(0, 160, 400, 140));
        checks.Check(Place(view, web) == (40, 160, 320, 100), $"what is scrolled away of it is cut off: {Place(view, web)}");
        web.Show(view, WebViewChecks.PageBounds, WebViewChecks.PageBounds);

        checks.Step("the pointer over a page");
        view.TakeFocus();
        app.Calls.Clear();
        Press(view, new Point(200, 100));
        checks.Check(await WebViewChecks.Until(() => recorder.Messages.Exists(m => m.Json == """{"pressed":true}""")), $"a press is the page's, as the user's: {string.Join(", ", recorder.Messages)}");
        checks.Check(!app.Calls.Exists(c => c.StartsWith("pointer Down", StringComparison.Ordinal)), $"and not the view's: {app.Describe()}");
        checks.Check(recorder.Focused >= 1, $"the app hears that the page has the keyboard: {recorder.Focused}");

        checks.Step("the keyboard in a page");
        var told = recorder.Focused;
        checks.Check(view.PageWithKeyboard == web, "a press gives the page the keyboard");
        // On what the view draws: whose the keyboard is then is the app's to say.
        Press(view, new Point(10, 10));
        checks.Check(view.PageWithKeyboard == web, "a press elsewhere in the window leaves it there");
        web.Unfocus();
        checks.Check(view.PageWithKeyboard is null && view.Focus != InputFocus.None, $"the app takes it back: {view.Focus}");
        await web.RunScriptAsync("document.getElementById('i').focus()");
        web.Focus(WebFocus.Current);
        checks.Check(await WebViewChecks.Until(() => view.PageWithKeyboard == web), "the app gives it");
        checks.Check(await WebViewChecks.Until(async () => await web.RunScriptAsync("return document.hasFocus()") == "true"), "the page knows");
        checks.Check(recorder.Focused == told, "and the app isn't told so");
        recorder.Messages.Clear();
        app.Calls.Clear();
        Type(view, Key.H, KeyModifiers.None);
        checks.Check(await WebViewChecks.Until(() => recorder.Messages.Exists(m => m.Json == """{"typed":"h"}""")), $"keys are typed in it: {string.Join(", ", recorder.Messages)}");
        checks.Check(recorder.Messages.Exists(m => m.Json == """{"key":"h"}"""), $"as the keys they are: {string.Join(", ", recorder.Messages)}");
        view.SendText("é你");
        checks.Check(await WebViewChecks.Until(() => recorder.Messages.Exists(m => m.Json == """{"typed":"hé你"}""")), $"and text: {string.Join(", ", recorder.Messages)}");
        checks.Check(!app.Calls.Contains("key Down"), $"and don't come to the view: {app.Describe()}");
        view.SendKey(KeyEventKind.Down, Key.K, KeyModifiers.Control);
        checks.Check(app.Calls.Contains("key Down"), $"but a shortcut does, first: {app.Describe()}");

        checks.Step("Tab through a page");
        Type(view, Key.Tab, KeyModifiers.None);
        checks.Check(await WebViewChecks.Until(() => recorder.FocusLeft.Count == 1) && recorder.FocusLeft[0], $"past its last stop, focus goes on: {string.Join(", ", recorder.FocusLeft)}");
        web.Unfocus();
        web.Focus(WebFocus.Last);
        checks.Check(await WebViewChecks.Until(async () => await web.RunScriptAsync("return document.activeElement.id") == "\"i\""), $"from after it, it starts at its last: {await web.RunScriptAsync("return document.activeElement.id")}");
        web.Unfocus();
        web.Focus(WebFocus.First);
        checks.Check(await WebViewChecks.Until(async () => await web.RunScriptAsync("return document.activeElement.id") == "\"b\""), $"from before it, at its first: {await web.RunScriptAsync("return document.activeElement.id")}");
        Type(view, Key.Tab, KeyModifiers.Shift);
        checks.Check(await WebViewChecks.Until(() => recorder.FocusLeft.Count == 2) && !recorder.FocusLeft[1], $"and before its first, focus goes back: {string.Join(", ", recorder.FocusLeft)}");
        web.Unfocus();

        await TheKeyboardOfWindows(app, view, web, recorder, checks);

        checks.Step("assistive technology and a page");
        var tree = "";
        // The engine makes its tree once someone asks for it.
        checks.Check(await WebViewChecks.Until(async () => (tree = await ReadTree(view)).Contains("Press", StringComparison.Ordinal)), $"another process finds the page in the window: {tree}");

        checks.Step("a page and its window");
        web.Hide();
        app.Calls.Clear();
        Press(view, new Point(200, 100));
        checks.Check(app.Calls.Contains("pointer Down"), $"hidden, a press there is the view's: {app.Describe()}");
        var other = (WinView)app.Platform.CreateView(new ViewOptions { Title = "Cis window tests (a page moves)", Size = new Size(400, 300) }, new RecordingApp(_ => { }));
        web.Show(other, WebViewChecks.PageBounds, WebViewChecks.PageBounds);
        checks.Check(web.Owner == other && IsChild(other.Handle, web.HostHandle) != 0, "it moves to another window");
        other.Dispose();
        checks.Check(web.Owner is null && !web.IsDisposed && IsWindow(web.HostHandle) != 0, "which closes without it");
        checks.Check(await web.RunScriptAsync("return document.title") == "\"Input\"", "and its page lives on");
        web.Show(view, WebViewChecks.PageBounds, WebViewChecks.PageBounds);
        checks.Check(await WebViewChecks.Until(async () => await web.RunScriptAsync("return innerWidth") == "320"), "shown again where it was");

        checks.Step("a page whose process ends");
        web.Call("Page.crash", "{}", static _ => { });
        checks.Check(await WebViewChecks.Until(() => recorder.ProcessFailures.Count == 1), "the app is told");
        var loaded = recorder.Loaded;
        web.Reload();
        checks.Check(await WebViewChecks.Until(() => recorder.Loaded > loaded), "and loads it again");

        checks.Step("the engine's process ending");
        web.Call("Browser.crash", "{}", static _ => { });
        checks.Check(await WebViewChecks.Until(() => recorder.ProcessFailures.Count == 2), $"the app is told: {string.Join(", ", recorder.ProcessFailures)}");
        loaded = recorder.Loaded;
        web.Reload();
        checks.Check(await WebViewChecks.Until(() => recorder.Loaded > loaded, 30), "and loads the page in a new one");
        checks.Check(await web.RunScriptAsync("return innerWidth + document.title") == "\"320Input\"", "where it was");

        checks.Step("the engine's process ending, the page loaded again as the app is told");
        recorder.ProcessFailed = web.Reload;
        loaded = recorder.Loaded;
        web.Call("Browser.crash", "{}", static _ => { });
        checks.Check(await WebViewChecks.Until(() => recorder.ProcessFailures.Count == 3), $"the app is told: {string.Join(", ", recorder.ProcessFailures)}");
        checks.Check(await WebViewChecks.Until(() => recorder.Loaded > loaded, 30), "and the page comes in a new one");
        recorder.ProcessFailed = null;
    }

    /// <summary>With Windows' own keyboard, where it gives this process's window it: it goes to the page and back, and the view keeps it.</summary>
    private async Task TheKeyboardOfWindows(RecordingApp app, WinView view, WinWebView web, WebViewChecks.Recorder recorder, WebViewChecks checks)
    {
        checks.Step("Windows' keyboard and a page");
        _ = SetForegroundWindow(view.Handle);
        if (!await WebViewChecks.Until(() => view.HasKeyboard, 2))
        {
            _notChecked.Add("web pages: Windows' keyboard in a page (another app has it)");
            return;
        }
        var told = recorder.Focused;
        app.FocusChanges.Clear();
        web.Focus(WebFocus.First);
        checks.Check(await WebViewChecks.Until(() => GetFocus() != view.Handle && view.PageWithKeyboard == web), "Windows gives it to the engine's window");
        checks.Check(await WebViewChecks.Until(async () => await web.RunScriptAsync("return document.hasFocus() && document.activeElement.id") == "\"b\""), $"at the page's first stop: {await web.RunScriptAsync("return document.activeElement.id")}");
        checks.Check(view.Focus == InputFocus.Platform && app.FocusChanges.Count == 0, $"the view has the keyboard all the while: {string.Join(", ", app.FocusChanges)}");
        checks.Check(recorder.Focused == told, "the app, which gave it, isn't told");
        web.Unfocus();
        checks.Check(GetFocus() == view.Handle && view.PageWithKeyboard is null, "and the app takes it back");
        await Task.Delay(100);
        checks.Check(view.Focus == InputFocus.Platform && app.FocusChanges.Count == 0, $"the view keeping it: {string.Join(", ", app.FocusChanges)}");
    }

    private static unsafe (int X, int Y, int Width, int Height) Place(WinView view, WinWebView web)
    {
        RECT host;
        _ = GetWindowRect(web.HostHandle, &host);
        var corner = new POINT { X = host.Left, Y = host.Top };
        _ = ScreenToClient(view.Handle, &corner);
        var scale = view.Metrics.Scale;
        return (Points(corner.X), Points(corner.Y), Points(host.Width), Points(host.Height));

        int Points(int pixels) => (int)MathF.Round(pixels / scale);
    }

    /// <summary>The window's tree as another process has it from UI Automation (<see cref="UiaChild"/>).</summary>
    private static async Task<string> ReadTree(WinView view)
    {
        using var child = Process.Start(UiaChild.StartInfo("--uia-dump", view.Handle))!;
        child.StandardInput.Close();
        var errors = child.StandardError.ReadToEndAsync();
        var tree = await child.StandardOutput.ReadToEndAsync();
        await child.WaitForExitAsync();
        return tree + await errors;
    }

    private static void Press(WinView view, Point at)
    {
        view.SendMouse(PointerEventKind.Move, at, PointerButtons.None, KeyModifiers.None, 0);
        view.SendMouse(PointerEventKind.Down, at, PointerButtons.Primary, KeyModifiers.None, 1);
        view.SendMouse(PointerEventKind.Up, at, PointerButtons.Primary, KeyModifiers.None, 1);
    }

    private static void Type(WinView view, Key key, KeyModifiers modifiers)
    {
        view.SendKey(KeyEventKind.Down, key, modifiers);
        view.SendKey(KeyEventKind.Up, key, modifiers);
    }
}
