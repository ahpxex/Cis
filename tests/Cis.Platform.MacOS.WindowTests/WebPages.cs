using Cis.Interop.ObjC;
using Cis.Platform.WebChecks;
using Cis.Threading;

namespace Cis.Platform.MacOS.WindowTests;

/// <summary>
/// A run of the platform of its own for web pages: what every backend's do (<see cref="WebViewChecks"/>), then what is
/// AppKit's: the page is a subview of the window's, the keyboard goes between the two as first responder, Tab leaves
/// the page at its ends, the pointer over it is the page's, and assistive technology finds it. Needs no frames, so it
/// checks the same while the window is covered or the screen locked.
/// </summary>
internal sealed class WebPages
{
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(80);

    private readonly List<string> _failures = [];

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
            MacPlatform.Run(new RecordingApp(app => Dispatcher.UIThread.Post(() => _ = Script(app))));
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
        return _failures.Count == 0 ? 0 : 1;
    }

    private async Task Script(RecordingApp app)
    {
        var view = (MacView)app.View!;
        try
        {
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

    private static async Task InTheWindow(RecordingApp app, MacView view, WebViewChecks checks)
    {
        checks.Step("in the window");
        var recorder = new WebViewChecks.Recorder();
        using var web = (MacWebView)app.Platform!.WebViews!.Create(new WebViewOptions { KeepsData = false, MessageOrigins = [WebOrigins.Html] }, recorder);
        var node = new ScriptTree.Node(AccessibilityRole.Group, "Page", WebViewChecks.PageBounds) { WebView = web };
        app.Tree = new ScriptTree(node);
        web.LoadHtml(WebViewChecks.InputPage);
        web.Show(view, WebViewChecks.PageBounds, WebViewChecks.PageBounds);
        checks.Check(await WebViewChecks.Until(() => recorder.Loaded == 1), "the page loads");
        var clip = Msg.Send(web.NativeView, Sel.Get("superview"));
        checks.Check(Msg.Send(clip, Sel.Get("superview")) == view.ContentView, "it is in the content view, clipped");
        var bounds = Msg.SendRect(web.NativeView, Sel.Get("convertRect:toView:"), Msg.SendRect(web.NativeView, Sel.Get("bounds")), view.ContentView);
        checks.Check(bounds is { X: 40, Y: 60, Width: 320, Height: 200 }, $"at its bounds: {bounds.X}, {bounds.Y}, {bounds.Width}×{bounds.Height}");

        checks.Step("the pointer over a page");
        view.TakeFocus();
        view.SendMouse(PointerEventKind.Move, new Point(10, 10), PointerButtons.None, KeyModifiers.None, 0);
        app.Calls.Clear();
        view.SendMouse(PointerEventKind.Move, new Point(200, 100), PointerButtons.None, KeyModifiers.None, 0);
        checks.Check(app.Calls.SequenceEqual(["pointer Leave"]), $"the pointer leaves the view for the page: {app.Describe()}");
        app.Calls.Clear();
        Press(view, new Point(200, 100));
        checks.Check(await WebViewChecks.Until(() => recorder.Messages.Exists(m => m.Json.Contains("pressed", StringComparison.Ordinal))), $"a press is the page's: {string.Join(", ", recorder.Messages)}");
        checks.Check(recorder.Messages.Exists(m => m.Json == """{"pressed":true}"""), $"as the user's: {string.Join(", ", recorder.Messages)}");
        checks.Check(!app.Calls.Exists(c => c.StartsWith("pointer Down", StringComparison.Ordinal)), $"and not the view's: {app.Describe()}");
        checks.Check(recorder.Focused == 1, $"the app hears that the page has the keyboard: {recorder.Focused}");

        checks.Step("the keyboard in a page");
        checks.Check(web.HasKeyboard && view.PageWithKeyboard == web, "a press gives the page the keyboard");
        // On what the view draws: whose the keyboard is then is the app's to say.
        Press(view, new Point(10, 10));
        checks.Check(web.HasKeyboard, "a press elsewhere in the window leaves it there");
        web.Unfocus();
        checks.Check(!web.HasKeyboard && Msg.Send(view.Window, Sel.Get("firstResponder")) == view.ContentView, "the app takes it back");
        recorder.Messages.Clear();
        await web.RunScriptAsync("document.getElementById('i').focus()");
        web.Focus(WebFocus.Current);
        checks.Check(web.HasKeyboard && recorder.Focused == 1, "the app gives it, and isn't told so");
        app.Calls.Clear();
        view.SendKey(KeyEventKind.Down, Key.H, KeyModifiers.None);
        view.SendKey(KeyEventKind.Up, Key.H, KeyModifiers.None);
        checks.Check(await WebViewChecks.Until(() => recorder.Messages.Exists(m => m.Json.Contains("\"typed\":", StringComparison.Ordinal))), $"keys are typed in it: {string.Join(", ", recorder.Messages)}");
        await Task.Delay(100);
        checks.Check(!app.Calls.Contains("key Down"), $"and don't come to the view: {app.Describe()}");
        view.SendKey(KeyEventKind.Down, Key.K, KeyModifiers.Meta);
        checks.Check(app.Calls.Contains("key Down"), $"but a Command shortcut does, first: {app.Describe()}");

        checks.Step("Tab through a page");
        view.SendKey(KeyEventKind.Down, Key.Tab, KeyModifiers.None);
        checks.Check(await WebViewChecks.Until(() => recorder.FocusLeft.Count == 1) && recorder.FocusLeft[0], $"past its last stop, focus goes on: {string.Join(", ", recorder.FocusLeft)}");
        web.Unfocus();
        web.Focus(WebFocus.Last);
        checks.Check(await WebViewChecks.Until(async () => await web.RunScriptAsync("return document.activeElement.id") == "\"i\""), $"from after it, it starts at its last: {await web.RunScriptAsync("return document.activeElement.id")}");
        web.Unfocus();

        checks.Step("assistive technology and a page");
        var children = Msg.Send(view.ContentView, Sel.Get("accessibilityChildren"));
        var group = Msg.Send(children, Sel.Get("count")) == 1 ? Msg.Send(children, Sel.Get("objectAtIndex:"), 0) : 0;
        checks.Check(group != 0, "the view has the page's element");
        if (group != 0)
        {
            var inside = Msg.Send(group, Sel.Get("accessibilityChildren"));
            checks.Check(Msg.Send(inside, Sel.Get("count")) == 1 && Msg.Send(inside, Sel.Get("objectAtIndex:"), 0) == web.NativeView, "with WebKit's below it");
        }

        checks.Step("a page and its window");
        web.Hide();
        app.Calls.Clear();
        view.SendMouse(PointerEventKind.Move, new Point(200, 100), PointerButtons.None, KeyModifiers.None, 0);
        checks.Check(app.Calls.Contains("pointer Move"), $"hidden, the pointer there is the view's: {app.Describe()}");
        var other = (MacView)app.Platform.CreateView(new ViewOptions { Title = "Cis window tests (a page moves)", Size = new Size(400, 300) }, new RecordingApp(_ => { }));
        web.Show(other, WebViewChecks.PageBounds, WebViewChecks.PageBounds);
        checks.Check(web.Owner == other && Msg.Send(web.NativeView, Sel.Get("window")) == other.Window, "it moves to another window");
        other.Dispose();
        checks.Check(web.Owner is null && !web.IsDisposed, "which closes without it");
        checks.Check(Contains(await web.RunScriptAsync("return document.title"), "Input"), "and its page lives on");
        web.Show(view, WebViewChecks.PageBounds, WebViewChecks.PageBounds);

        checks.Step("a page whose process ends");
        // Which process that is, WebKit tells its own tests: this page's alone.
        if (Msg.SendBool(web.NativeView, Sel.Get("respondsToSelector:"), Sel.Get("_webProcessIdentifier"))
            && (int)Msg.Send(web.NativeView, Sel.Get("_webProcessIdentifier")) is > 1 and var id)
        {
            using (var process = System.Diagnostics.Process.GetProcessById(id)) process.Kill();
            checks.Check(await WebViewChecks.Until(() => recorder.ProcessFailures.Count == 1), "the app is told");
        }
    }

    private static bool Contains(string? text, string part) => text?.Contains(part, StringComparison.Ordinal) == true;

    private static void Press(MacView view, Point at)
    {
        view.SendMouse(PointerEventKind.Down, at, PointerButtons.Primary, KeyModifiers.None, 1);
        view.SendMouse(PointerEventKind.Up, at, PointerButtons.Primary, KeyModifiers.None, 1);
    }
}
