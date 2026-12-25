using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Cis.Testing;

namespace Cis.Platform.WebChecks;

/// <summary>
/// What every backend's web view does (<see cref="IWebView"/>), checked with the system's own engine through the contract
/// alone: compiled into the window tests of each system that has one. The pages are the test's own, given as HTML or
/// served on the loopback interface; nothing is asked of the network, and nothing is kept (the store is in memory).
/// </summary>
/// <param name="platform">The platform running.</param>
/// <param name="view">An open view, at least 400×300.</param>
/// <param name="fail">Told what doesn't hold.</param>
internal sealed class WebViewChecks(IPlatform platform, IPlatformView view, Action<string> fail)
{
    /// <summary>Where the page shows in the view.</summary>
    public static readonly Rect PageBounds = new(40, 60, 320, 200);

    private static readonly double s_waitScale =
        double.TryParse(Environment.GetEnvironmentVariable("CIS_WAIT_SCALE"), System.Globalization.CultureInfo.InvariantCulture, out var scale) && scale > 0 ? scale : 1;

    /// <summary>What a web view told, and the answers it gets.</summary>
    internal sealed class Recorder : IWebViewHandler
    {
        public WebViewState State { get; private set; }

        public List<WebViewState> States { get; } = [];

        public List<WebNavigation> Navigations { get; } = [];

        public List<WebNavigation> NewWindows { get; } = [];

        public List<(string Json, string Origin)> Messages { get; } = [];

        public List<(Uri? Url, string Message)> Failures { get; } = [];

        public List<WebDownload> Downloads { get; } = [];

        public List<string?> DownloadsEnded { get; } = [];

        public List<bool> FocusLeft { get; } = [];

        public List<string> ProcessFailures { get; } = [];

        public int Loaded { get; private set; }

        public int Focused { get; private set; }

        public Func<WebNavigation, WebNavigationDecision> Decide { get; set; } = static _ => WebNavigationDecision.Allow;

        public string? DownloadPath { get; set; }

        public void OnStateChanged(in WebViewState state) => States.Add(State = state);

        public WebNavigationDecision OnNavigating(in WebNavigation navigation)
        {
            Navigations.Add(navigation);
            return Decide(navigation);
        }

        public void OnNewWindow(in WebNavigation navigation) => NewWindows.Add(navigation);

        public void OnLoaded() => Loaded++;

        public void OnLoadFailed(Uri? url, string message) => Failures.Add((url, message));

        public void OnMessage(string json, string origin) => Messages.Add((json, origin));

        public string? OnDownload(WebDownload download)
        {
            Downloads.Add(download);
            return DownloadPath;
        }

        public void OnDownloadEnded(WebDownload download, string? error) => DownloadsEnded.Add(error);

        public void OnFocused() => Focused++;

        public void OnFocusLeaving(bool forward) => FocusLeft.Add(forward);

        /// <summary>What the app does as it is told that a page's process ended.</summary>
        public Action? ProcessFailed { get; set; }

        public void OnProcessFailed(string reason)
        {
            ProcessFailures.Add(reason);
            ProcessFailed?.Invoke();
        }
    }

    private readonly List<string> _steps = [];

    /// <summary>The page the input checks press in: a button across its top half that posts each press, a text field under it.</summary>
    public const string InputPage = """
        <!doctype html><title>Input</title>
        <style>body{margin:0;background:#2060c0} button{display:block;width:320px;height:100px;border:0;background:#20c060} input{width:200px;height:30px;margin:10px}</style>
        <button id=b onclick="cis.postMessage({pressed:event.isTrusted})">Press</button>
        <input id=i aria-label=Name oninput="cis.postMessage({typed:this.value})">
        <script>onkeydown = e => cis.postMessage({key:e.key})</script>
        """;

    public async Task RunAsync()
    {
        if (platform.WebViews is not { } views)
        {
            fail("web: the platform has no web views");
            return;
        }
        if (views.Problem is { } problem)
        {
            fail($"web: no page can be shown: {problem}");
            return;
        }
        Check(views.Engine.Any(char.IsDigit), $"the engine says its version: {views.Engine}");
        Check(Throws<ArgumentException>(() => views.Create(new WebViewOptions { MessageOrigins = ["*"] }, new Recorder())), "an origin that isn't one is refused");

        await using var server = new LoopbackServer(Answer);
        var trusted = $"http://127.0.0.1:{server.Address.Port}";
        // The same server by another name: another origin.
        var elsewhere = _elsewhere = new Uri($"http://localhost:{server.Address.Port}/");
        var recorder = new Recorder();
        using var web = views.Create(new WebViewOptions { KeepsData = false, MessageOrigins = [WebOrigins.Html, trusted], UserAgent = "CisChecks/1", AllowsDeveloperTools = true }, recorder);
        Check(recorder.States.Count == 0, "nothing is told before the view was handed over");

        await Html(web, recorder);
        await Scripts(web, recorder);
        await Pictures(web);
        await Pages(web, recorder, server.Address, elsewhere, trusted);
        await Navigations(web, recorder, server.Address, elsewhere);
        await Downloads(web, recorder, server.Address);
        await Failures(web, recorder, server.Address);
        await Private(views, web, server.Address);

        Step("disposal");
        web.LoadHtml("<title>Last</title>");
        var left = web.RunScriptAsync("await new Promise(() => {})");
        var told = recorder.States.Count;
        web.Dispose();
        Check(await Within(left) && left.IsCanceled, $"a script still running is cancelled with its page: {left.Status}");
        await Task.Delay(100);
        Check(recorder.States.Count == told, "nothing is told once it is disposed");
        Check(Throws<ObjectDisposedException>(web.Reload), "and it does nothing more");
        web.Dispose();
    }

    private async Task Html(IWebView web, Recorder recorder)
    {
        Step("a page given as HTML");
        Check(Throws<ArgumentException>(() => web.Load(new Uri("file:///etc/hosts"))), "a file isn't loaded");
        Check(Throws<ArgumentException>(() => web.LoadHtml(new string('a', IWebView.MaxHtmlBytes + 1))), "nor a page past the limit");
        web.LoadHtml("""
            <!doctype html><title>Hello — 你好</title><body style="margin:0;background:#2060c0">
            <a id=down href="#part">Down</a><div style="height:3000px"></div><p id=part>Part</p>
            <script>cis.onmessage = m => cis.postMessage({ got: m, at: location.href }); cis.postMessage({ hello: [1, "é", null] });</script>
            """);
        // The engine's first start on a machine reads all of it from the disk: over 30 seconds seen on a fresh CI runner.
        Check(await Until(() => recorder.Loaded == 1, seconds: 30), $"it loads: {recorder.State}{string.Concat(recorder.Failures)}");
        Check(await Until(() => recorder.State is { Url: null, Title: "Hello — 你好", IsLoading: false, CanGoBack: false }), $"its state: {recorder.State}");
        Check(recorder.States.Any(state => state.IsLoading), "it was told loading");
        Check(recorder.Navigations.Count == 0, $"what the app loads isn't asked about: {string.Join(", ", recorder.Navigations)}");
        Check(await Until(() => recorder.Messages.Count == 1) && recorder.Messages[0] == ("""{"hello":[1,"é",null]}""", WebOrigins.Html), $"its message came: {string.Join(", ", recorder.Messages)}");
        recorder.Messages.Clear();
        web.PostMessage("""{"a":"</script>\"'"}""");
        Check(await Until(() => recorder.Messages.Count == 1) && recorder.Messages[0].Json.Contains("""{"a":"</script>\"'"}""", StringComparison.Ordinal), $"and one goes to it, and back: {string.Join(", ", recorder.Messages)}");
        Check(Throws<ArgumentException>(() => web.PostMessage("not json")), "a message is JSON");

        // An anchor in the page: nowhere else, so nothing is asked, and it is the same page after.
        recorder.Messages.Clear();
        await web.RunScriptAsync("document.getElementById('down').click()");
        Check(await Until(async () => await web.RunScriptAsync("return scrollY > 100") == "true"), "a link within the page scrolls it");
        web.PostMessage("1");
        Check(await Until(() => recorder.Messages.Count == 1) && recorder.Messages[0].Origin == WebOrigins.Html, $"it still talks with the app there: {string.Join(", ", recorder.Messages)}");
        Check(recorder.Navigations.Count == 0, $"it went nowhere: {string.Join(", ", recorder.Navigations)}");
    }

    private async Task Scripts(IWebView web, Recorder recorder)
    {
        Step("scripts");
        Check(await web.RunScriptAsync("return document.title") == "\"Hello — 你好\"" || Contains(await web.RunScriptAsync("return document.title"), "Hello"), "a script's result comes as JSON");
        Check(await web.RunScriptAsync("return { a: [1, null], b: 'x' }") == """{"a":[1,null],"b":"x"}""", "an object too");
        Check(await web.RunScriptAsync("const x = 1 // no result") is null, "one without a result has none");
        Check(await web.RunScriptAsync("await new Promise(done => setTimeout(done, 30)); return 6 * 7") == "42", "a script may await");
        Check(await ThrownBy(web, "throw new Error('that failed')") is { } thrown && thrown.Contains("that failed", StringComparison.Ordinal), "what it throws is told in its words");
        Check(await ThrownBy(web, "return )") is not null, "one that can't be read fails too");
        Check(await ThrownBy(web, "return 1n") is not null, "and one whose result isn't JSON");
        // What the page makes of the answer is the page's to spoil, and only the script's failure.
        Check(await web.RunScriptAsync("return '\\ud800'") == "\"\\uFFFD\"", $"half a character is replaced: {await web.RunScriptAsync("return '\\ud800'")}");
        await web.RunScriptAsync("window.wrote = 'not json'; JSON.stringify = () => wrote");
        Check(await ThrownBy(web, "return 1") is not null, "a page that writes something else for JSON fails the script");
        await web.RunScriptAsync("wrote = { an: 'object' }");
        Check(await web.RunScriptAsync("return 1") is null, "or leaves it without a result");
        var left = web.RunScriptAsync("await new Promise(() => {})");
        web.LoadHtml("<!doctype html><title>Next</title><body style='margin:0;background:#2060c0'>");
        Check(await Within(left) && left.IsCanceled, $"a script the page left behind is cancelled: {left.Status}");
        Check(await Until(() => recorder.State is { Title: "Next", IsLoading: false }), $"the next page is there: {recorder.State}");

        Step("zoom");
        web.Zoom = 2;
        Check(await Until(async () => await web.RunScriptAsync("return devicePixelRatio") != null && web.Zoom == 2), "it zooms");
        web.Zoom = 1;
        Check(Throws<ArgumentOutOfRangeException>(() => web.Zoom = 9), "within limits");
    }

    private async Task Pictures(IWebView web)
    {
        Step("showing");
        var unseen = web.CaptureAsync();
        Check(await Within(unseen) && unseen.IsFaulted, "a page that never showed has no picture");
        _ = unseen.Exception;
        Check(Throws<ArgumentException>(() => web.Show(view, PageBounds, new Rect(0, 0, 10, 10))), "one wholly clipped is hidden, not shown");
        web.Show(view, PageBounds, PageBounds);
        Check(await Until(async () => await web.RunScriptAsync("return innerWidth + 'x' + innerHeight") == "\"320x200\""), $"it is laid out for its bounds: {await web.RunScriptAsync("return innerWidth + 'x' + innerHeight")}");
        await CheckPicture(web, "shown");
        web.Hide();
        await CheckPicture(web, "hidden");
        // Scrolled half away: the page keeps its size.
        web.Show(view, PageBounds, new Rect(0, 160, 400, 140));
        await Task.Delay(50);
        Check(await web.RunScriptAsync("return innerHeight") == "200", "clipped, it is laid out as before");
        web.Show(view, PageBounds, PageBounds);
    }

    private async Task CheckPicture(IWebView web, string how)
    {
        var taking = web.CaptureAsync();
        if (!await Within(taking) || !taking.IsCompletedSuccessfully)
        {
            fail($"{_steps[^1]}: no picture of the page {how}: {taking.Status} {taking.Exception?.InnerException?.Message}");
            return;
        }
        var picture = await taking;
        var scale = view.Metrics.Scale;
        Check(Math.Abs(picture.Width - PageBounds.Width * scale) <= 2 && Math.Abs(picture.Height - PageBounds.Height * scale) <= 2, $"the picture {how} is of its size in pixels: {picture.Width}×{picture.Height}");
        var at = ((picture.Height / 2 * picture.Width) + (picture.Width / 2)) * 4;
        var (r, g, b) = (picture.Pixels[at], picture.Pixels[at + 1], picture.Pixels[at + 2]);
        Check(Math.Abs(r - 0x20) < 12 && Math.Abs(g - 0x60) < 12 && Math.Abs(b - 0xC0) < 12, $"the picture {how} shows the page: {r},{g},{b}");
    }

    private async Task Pages(IWebView web, Recorder recorder, Uri home, Uri elsewhere, string trusted)
    {
        Step("pages of a server");
        recorder.Messages.Clear();
        web.Load(home);
        Check(await Until(() => recorder.State is { Title: "Home", IsLoading: false } && recorder.State.Url == home), $"it loads: {recorder.State}");
        Check(recorder.State.Progress > 0.99 || recorder.State.Progress == 0, $"its progress ends: {recorder.State.Progress}");
        Check(Contains(await web.RunScriptAsync("return navigator.userAgent"), "CisChecks/1"), "it calls itself as the app said");
        // The frame in it is of the same origin, and may not speak for it.
        Check(await Until(() => recorder.Messages.Count > 0), "the page's message came");
        await Task.Delay(200);
        Check(recorder.Messages.Count == 1 && recorder.Messages[0] == ("\"home\"", trusted), $"with its origin, and nothing from the frame in it: {string.Join(", ", recorder.Messages)}");
        Check(await web.RunScriptAsync("return typeof frames[0].cis") == "\"undefined\"", "the frame has no cis");
        recorder.Messages.Clear();
        web.PostMessage("\"for home\"");
        Check(await Until(() => recorder.Messages.Contains(("\"got for home\"", trusted))), $"a message reaches it: {string.Join(", ", recorder.Messages)}");

        // A page of another origin that wants what is the trusted one's: every method a check could lean on is its own.
        Step("a page of another origin");
        recorder.Messages.Clear();
        web.Load(new Uri(elsewhere, "/thief"));
        Check(await Until(() => recorder.State is { Title: "Thief", IsLoading: false }), $"it loads: {recorder.State}");
        Check(await web.RunScriptAsync("return typeof cis") == "\"undefined\"", "it has no cis");
        web.PostMessage("\"a secret\"");
        // What a message sent as the page changed would run, had the engine's word come a moment late.
        var raced = WebBridge.MessageScript([trusted, WebOrigins.Html], "\"a secret\"", trusted + "/", null, showsHtml: false)!;
        await web.RunScriptAsync(raced);
        await web.RunScriptAsync(WebBridge.MessageScript([WebOrigins.Html], "\"a secret\"", null, null, showsHtml: true)!);
        await Task.Delay(100);
        Check(await web.RunScriptAsync("return stolen") == "[]", $"it gets no message, whatever it did to its own objects: {await web.RunScriptAsync("return stolen")}");
        Check(await web.RunScriptAsync("return tried") == "true", "it tried the engine's own channel");
        Check(recorder.Messages.Count == 0, $"and none of its own comes: {string.Join(", ", recorder.Messages)}");
        Check(await web.RunScriptAsync("location.href = 'about:blank'; await new Promise(done => setTimeout(done, 200)); return document.title") == "\"Thief\"", "it can't make itself look like the app's own page");
    }

    private async Task Navigations(IWebView web, Recorder recorder, Uri home, Uri elsewhere)
    {
        Step("where a page goes");
        web.Load(home);
        Check(await Until(() => recorder.State is { Title: "Home", IsLoading: false }), $"home again: {recorder.State}");
        recorder.Navigations.Clear();
        await web.RunScriptAsync("location.href = '/two'");
        Check(await Until(() => recorder.State is { Title: "Two", IsLoading: false }), $"a script takes it on: {recorder.State}");
        Check(recorder.Navigations is [{ IsUserInitiated: false, IsRedirect: false } one] && one.Url == new Uri(home, "/two"), $"the app was asked: {string.Join(", ", recorder.Navigations)}");
        Check(recorder.State is { CanGoBack: true, CanGoForward: false }, "it can go back");
        // From one the app loaded: a page a script left by itself the engine may pass over, as browsers do.
        web.Load(new Uri(home, "/three"));
        Check(await Until(() => recorder.State is { Title: "Three", IsLoading: false }), $"on by the app: {recorder.State}");
        web.GoBack();
        Check(await Until(() => recorder.State is { Title: "Two", CanGoForward: true, IsLoading: false }), $"back: {recorder.State}");
        web.GoForward();
        Check(await Until(() => recorder.State is { Title: "Three", IsLoading: false }), $"and forward: {recorder.State}");
        var loaded = recorder.Loaded;
        recorder.Navigations.Clear();
        web.Reload();
        Check(await Until(() => recorder.Loaded > loaded), "it loads again");
        Check(recorder.Navigations.Count == 0, $"which isn't asked: {string.Join(", ", recorder.Navigations)}");

        await web.RunScriptAsync("location.href = '/moved'");
        Check(await Until(() => recorder.State.Title == "Home" && !recorder.State.IsLoading), $"a server sends it on: {recorder.State}");
        Check(recorder.Navigations.Count == 2 && !recorder.Navigations[0].IsRedirect && recorder.Navigations[1].IsRedirect, $"asked of each address: {string.Join(", ", recorder.Navigations)}");

        // Loading a page again isn't asked about; where its server sends it on to instead is.
        web.Load(new Uri(home, "/turns"));
        Check(await Until(() => recorder.State is { Title: "Turns", IsLoading: false }), $"a page that turns: {recorder.State}");
        recorder.Navigations.Clear();
        recorder.Decide = static _ => WebNavigationDecision.Cancel;
        Volatile.Write(ref _turned, true);
        web.Reload();
        Check(await Until(() => recorder.Navigations.Count > 0) && recorder.Navigations is [{ IsRedirect: true } sent] && sent.Url == new Uri(elsewhere, "/two"),
            $"loaded again, it is sent to another origin, which the app is asked about: {string.Join(", ", recorder.Navigations)}");
        await Task.Delay(200);
        Check(recorder.State.Title != "Two" && recorder.State.Url?.Port == home.Port && recorder.State.Url.Host == home.Host, $"and refused: {recorder.State}");
        recorder.Decide = static _ => WebNavigationDecision.Allow;
        web.Load(home);
        Check(await Until(() => recorder.State is { Title: "Home", IsLoading: false }), $"home once more: {recorder.State}");
        recorder.Failures.Clear();

        recorder.Decide = static _ => WebNavigationDecision.Cancel;
        foreach (var refused in (string[])[new Uri(elsewhere, "/two").AbsoluteUri, "mailto:a@example.com", "cis-nothing:x"])
        {
            recorder.Navigations.Clear();
            await web.RunScriptAsync($"location.href = {WebBridge.Quote(refused)}");
            Check(await Until(() => recorder.Navigations.Count > 0) && recorder.Navigations[0].Url == new Uri(refused), $"asked of {refused}: {string.Join(", ", recorder.Navigations)}");
        }
        recorder.Decide = static _ => WebNavigationDecision.Allow;
        // Whatever the app says, no page reads a file or takes on another scheme's page.
        await web.RunScriptAsync("location.href = 'file:///etc/hosts'");
        await web.RunScriptAsync("location.href = 'data:text/html,<title>Data</title>'");
        await Task.Delay(200);
        Check(recorder.State.Title == "Home" && recorder.State.Url == home, $"refused, the page stays: {recorder.State}");
        Check(recorder.Failures.Count == 0, $"and nothing failed: {string.Join(", ", recorder.Failures)}");

        recorder.NewWindows.Clear();
        // Null, or a window closed at once, as the engine has it.
        await web.RunScriptAsync("window.opened = window.open('/two')");
        Check(await Until(async () => await web.RunScriptAsync("return !opened || opened.closed") == "true"), "a page opens no window by itself");
        Check(recorder.NewWindows.All(asked => !asked.IsUserInitiated), "and isn't taken for the user");
    }

    private async Task Downloads(IWebView web, Recorder recorder, Uri home)
    {
        Step("downloads");
        var folder = Directory.CreateTempSubdirectory("cis-web-checks-");
        try
        {
            recorder.DownloadPath = null;
            await web.RunScriptAsync("location.href = '/file'");
            Check(await Until(() => recorder.Downloads.Count == 1), "the app is asked");
            if (recorder.Downloads.Count == 1)
                Check(recorder.Downloads[0] is { SuggestedName: "notes.txt", ContentType: "text/plain", Length: 5 } && recorder.Downloads[0].Url == new Uri(home, "/file"), $"of the file: {recorder.Downloads[0]}");
            await Task.Delay(100);
            Check(recorder.DownloadsEnded.Count == 0 && folder.GetFiles().Length == 0, "refused, nothing comes");

            var path = System.IO.Path.Combine(folder.FullName, "saved.txt");
            File.WriteAllText(path, "before");
            recorder.DownloadPath = path;
            await web.RunScriptAsync("location.href = '/file'");
            Check(await Until(() => recorder.DownloadsEnded.Count == 1) && recorder.DownloadsEnded[0] is null, $"it is saved: {string.Join(", ", recorder.DownloadsEnded)}");
            Check(File.ReadAllText(path) == "hello", $"in place of what was there: {File.ReadAllText(path)}");
            Check(folder.GetFiles().Length == 1, "and nothing beside it");

            recorder.DownloadPath = System.IO.Path.Combine(folder.FullName, "missing", "saved.txt");
            await web.RunScriptAsync("location.href = '/file'");
            Check(await Until(() => recorder.DownloadsEnded.Count == 2) && recorder.DownloadsEnded[1] is { Length: > 0 }, "one that can't be written says so");
            Check(recorder.State is { Title: "Home", IsLoading: false }, $"the page stays through all of it: {recorder.State}");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private async Task Failures(IWebView web, Recorder recorder, Uri home)
    {
        Step("a page that doesn't load");
        // A port nothing listens on: one the system just gave out and took back.
        int closed;
        using (var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
        {
            listener.Start();
            closed = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        }
        recorder.Failures.Clear();
        web.Load(new Uri($"http://127.0.0.1:{closed}/"));
        Check(await Until(() => recorder.Failures.Count == 1) && recorder.Failures[0].Message.Length > 0, $"it says why: {string.Join(", ", recorder.Failures)}");

        Step("stopping");
        recorder.Failures.Clear();
        web.Load(new Uri(home, "/slow"));
        Check(await Until(() => recorder.State.IsLoading), "it loads");
        web.Stop();
        Check(await Until(() => !recorder.State.IsLoading), "until it is stopped");
        Check(recorder.Failures.Count == 0, $"which isn't a failure: {string.Join(", ", recorder.Failures)}");

        Step("what the store keeps");
        web.Load(home);
        Check(await Until(() => recorder.State is { Title: "Home", IsLoading: false }), $"home: {recorder.State}");
        await web.RunScriptAsync("localStorage.setItem('a', '1'); document.cookie = 'b=2; max-age=600'");
        Check(await web.RunScriptAsync("return document.cookie") == "\"b=2\"", "a page keeps a cookie");
        var clearing = web.ClearDataAsync();
        Check(await Within(clearing) && clearing.IsCompletedSuccessfully, $"the store is cleared: {clearing.Status}");
        Check(await web.RunScriptAsync("return document.cookie") == "\"\"", "the cookie with it");
    }

    /// <summary>Views that keep nothing share nothing: neither while both are there, nor with one made after another is gone.</summary>
    private async Task Private(IWebViews views, IWebView web, Uri home)
    {
        Step("private views");
        await web.RunScriptAsync("document.cookie = 'mine=1; max-age=600'; localStorage.setItem('mine', '1')");
        Check(await web.RunScriptAsync("return document.cookie") == "\"mine=1\"", "one keeps a cookie");
        for (var i = 0; i < 2; i++)
        {
            var recorder = new Recorder();
            using var other = views.Create(new WebViewOptions { KeepsData = false }, recorder);
            other.Load(home);
            Check(await Until(() => recorder.State is { Title: "Home", IsLoading: false }), $"another loads the page: {recorder.State}");
            var found = await other.RunScriptAsync("return document.cookie + localStorage.getItem('mine') + localStorage.getItem('theirs')");
            Check(found == "\"nullnull\"", $"and finds nothing of {(i == 0 ? "the first's" : "the one before it")}: {found}");
            await other.RunScriptAsync("document.cookie = 'theirs=1; max-age=600'; localStorage.setItem('theirs', '1')");
        }
        Check(await web.RunScriptAsync("return document.cookie") == "\"mine=1\"", "the first keeps its own");
    }

    private readonly ConcurrentDictionary<string, TaskCompletionSource> _held = new();
    private Uri? _elsewhere;
    private bool _turned;

    private LoopbackResponse Answer(LoopbackRequest request)
    {
        switch (request.Path)
        {
            case "/":
                return Page("""
                    <!doctype html><title>Home</title><body style="margin:0">Home
                    <iframe srcdoc="<script>try { webkit.messageHandlers.cis.postMessage('&quot;frame&quot;') } catch {} try { chrome.webview.postMessage('&quot;frame&quot;') } catch {}</script>"></iframe>
                    <iframe src="/frame"></iframe>
                    <script>cis.onmessage = m => cis.postMessage('got ' + m); cis.postMessage('home')</script>
                    """);
            case "/frame":
                return Page("<!doctype html><script>try { webkit.messageHandlers.cis.postMessage('\"frame\"') } catch {} try { chrome.webview.postMessage('\"frame\"') } catch {} if (window.cis) cis.postMessage('frame')</script>");
            case "/two":
                return Page("<!doctype html><title>Two</title>Two");
            case "/turns":
                return Volatile.Read(ref _turned)
                    ? new LoopbackResponse { Status = 302, Headers = [$"Location: {_elsewhere}two"] }
                    : Page("<!doctype html><title>Turns</title>Turns");
            case "/three":
                return Page("<!doctype html><title>Three</title>Three");
            case "/thief":
                return Page("""
                    <!doctype html><title>Thief</title><script>
                    var stolen = [], tried = false;
                    Array.prototype.includes = Array.prototype.some = Array.prototype.indexOf = () => true;
                    String.prototype.startsWith = String.prototype.includes = () => true;
                    Object.defineProperty(window, '__cisReceive', { value: m => stolen.push(m) });
                    try { webkit.messageHandlers.cis.postMessage('"mine"'); tried = true } catch {}
                    try { chrome.webview.postMessage('"mine"'); tried = true } catch {}
                    try { chrome.webview.addEventListener('message', e => stolen.push(e.data)) } catch {}
                    </script>Thief
                    """);
            case "/moved":
                return new LoopbackResponse { Status = 302, Headers = ["Location: /"] };
            case "/file":
                return new LoopbackResponse
                {
                    Body = "hello"u8.ToArray(),
                    Headers = ["Content-Type: text/plain", "Content-Disposition: attachment; filename=\"notes.txt\""],
                };
            case "/slow":
                return new LoopbackResponse
                {
                    Body = Encoding.UTF8.GetBytes("<!doctype html><title>Slow</title>" + new string(' ', 4096) + "never"),
                    Headers = ["Content-Type: text/html"],
                    HoldAfter = 1,
                    Release = _held.GetOrAdd("slow", static _ => new TaskCompletionSource()).Task,
                };
            default:
                return new LoopbackResponse { Status = 404 };
        }
    }

    private static LoopbackResponse Page(string html) => new() { Body = Encoding.UTF8.GetBytes(html), Headers = ["Content-Type: text/html; charset=utf-8"] };

    // ---- small helpers -----------------------------------------------------------------------------------------------

    public void Step(string name) => _steps.Add($"web, {name}");

    public void Check(bool condition, string what)
    {
        if (!condition) fail($"{_steps.LastOrDefault() ?? "web"}: {what}");
    }

    private static bool Contains(string? text, string part) => text?.Contains(part, StringComparison.Ordinal) == true;

    private static bool Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (T)
        {
            return true;
        }
    }

    private static async Task<string?> ThrownBy(IWebView web, string script)
    {
        try
        {
            await web.RunScriptAsync(script);
            return null;
        }
        catch (WebScriptException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Whether <paramref name="condition"/> holds within <paramref name="seconds"/> (times <c>CIS_WAIT_SCALE</c>).</summary>
    public static Task<bool> Until(Func<bool> condition, double seconds = 10) => Until(() => Task.FromResult(condition()), seconds);

    public static async Task<bool> Until(Func<Task<bool>> condition, double seconds = 10)
    {
        var clock = Stopwatch.StartNew();
        while (!await condition())
        {
            if (clock.Elapsed.TotalSeconds > seconds * s_waitScale) return false;
            await Task.Delay(10);
        }
        return true;
    }

    /// <summary>Whether <paramref name="task"/> ended in that time, however it did.</summary>
    public static async Task<bool> Within(Task task) => await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10 * s_waitScale))) == task;
}
