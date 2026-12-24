namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    private static readonly Uri s_site = new("https://example.com/");

    private sealed class WebRecorder : IWebViewHandler
    {
        public List<string> Told { get; } = [];

        public WebNavigationDecision Decision { get; set; } = WebNavigationDecision.Allow;

        public string? DownloadPath { get; set; }

        public void OnStateChanged(in WebViewState state) => Told.Add($"{state.Url?.ToString() ?? "html"} '{state.Title}'{(state.IsLoading ? " loading" : "")}{(state.CanGoBack ? " back" : "")}{(state.CanGoForward ? " forward" : "")}");

        public WebNavigationDecision OnNavigating(in WebNavigation navigation)
        {
            Told.Add($"to {navigation.Url}");
            return Decision;
        }

        public void OnNewWindow(in WebNavigation navigation) => Told.Add($"window {navigation.Url}");

        public void OnLoaded() => Told.Add("loaded");

        public void OnLoadFailed(Uri? url, string message) => Told.Add($"failed {url}: {message}");

        public void OnMessage(string json, string origin) => Told.Add($"{origin} says {json}");

        public string? OnDownload(WebDownload download) => DownloadPath;

        public void OnDownloadEnded(WebDownload download, string? error) => Told.Add($"{download.SuggestedName} {error ?? "saved"}");

        public void OnFocused() => Told.Add("focused");

        public void OnFocusLeaving(bool forward) => Told.Add($"focus leaves {(forward ? "forward" : "backward")}");

        public void OnProcessFailed(string reason) => Told.Add(reason);

        public List<string> Take()
        {
            var told = Told.ToList();
            Told.Clear();
            return told;
        }
    }

    private static (HeadlessPlatform Platform, HeadlessView View, HeadlessWebView Web, WebRecorder Told) WebPage(params string[] origins)
    {
        var platform = new HeadlessPlatform();
        platform.Launch(new RecordingApplication());
        var told = new WebRecorder();
        var web = (HeadlessWebView)((IPlatform)platform).WebViews!.Create(new WebViewOptions { MessageOrigins = origins }, told);
        return (platform, platform.Views[0], web, told);
    }

    [Fact]
    public void A_page_loads_when_the_test_says_so_and_the_app_hears_each_step()
    {
        var (platform, _, web, told) = WebPage();
        web.Load(s_site);
        Assert.Empty(told.Told);
        platform.RunPending();
        Assert.Equal(["https://example.com/ '' loading"], told.Take());
        web.FinishLoading("Example");
        Assert.Equal(["https://example.com/ 'Example'", "loaded"], told.Take());

        Assert.Equal(WebNavigationDecision.Allow, web.Navigate(new Uri(s_site, "/two")));
        web.FinishLoading("Two");
        Assert.Equal(["to https://example.com/two", "https://example.com/two 'Two' back", "loaded"], told.Take());
        web.GoBack();
        web.FailLoading("gone");
        Assert.Equal(["to https://example.com/", "https://example.com/two 'Two' back", "failed https://example.com/: gone"], told.Take());

        told.Decision = WebNavigationDecision.Cancel;
        Assert.Equal(WebNavigationDecision.Cancel, web.Navigate(new Uri(s_site, "/three")));
        web.OpenWindow(new Uri(s_site, "/four"));
        web.Crash("ended");
        Assert.Equal(["to https://example.com/three", "window https://example.com/four", "ended"], told.Take());
        Assert.Equal(new Uri(s_site, "/two"), web.Url);
        platform.RunPending();
        Assert.Empty(told.Told);
    }

    [Fact]
    public void Messages_pass_only_with_the_pages_the_app_named()
    {
        var (_, _, web, told) = WebPage("https://example.com");
        web.PostMessage("0");
        web.LoadHtml("<p>Mine");
        web.FinishLoading();
        told.Take();
        web.PostMessage("1");
        Assert.False(web.SendMessage("1"));
        web.Load(s_site);
        // The page before still shows.
        web.PostMessage("2");
        web.FinishLoading();
        told.Take();
        web.PostMessage("3");
        Assert.True(web.SendMessage("""{"a":1}"""));
        Assert.Equal(["3"], web.Messages);
        Assert.Equal(["""https://example.com says {"a":1}"""], told.Take());
        Assert.Throws<ArgumentException>(() => web.PostMessage("not json"));
    }

    [Fact]
    public void A_script_answers_in_posted_work_unless_its_page_goes_first()
    {
        var (platform, _, web, _) = WebPage();
        web.RunsScript = script => script == "throw" ? throw new WebScriptException("thrown") : "42";
        web.LoadHtml("");
        web.FinishLoading();
        var answered = web.RunScriptAsync("return 42");
        var failed = web.RunScriptAsync("throw");
        Assert.False(answered.IsCompleted);
        platform.RunPending();
        Assert.Equal("42", Result(answered));
        Assert.IsType<WebScriptException>(failed.Exception!.InnerException);
        var left = web.RunScriptAsync("return 1");
        web.LoadHtml("");
        web.FinishLoading();
        Assert.True(left.IsCanceled);
    }

    [Fact]
    public void A_page_shown_takes_the_keys_until_Tab_leaves_it()
    {
        var (platform, view, web, told) = WebPage();
        var bounds = new Rect(1, 1, 2, 2);
        Assert.Throws<ArgumentException>(() => web.Show(view, bounds, new Rect(0, 0, 1, 1)));
        Assert.True(web.CaptureAsync().IsFaulted);
        Assert.Throws<InvalidOperationException>(web.Press);
        web.Show(view, bounds, bounds);
        view.SetFocus(true);
        web.Press();
        Assert.Equal(["focused"], told.Take());
        view.SendKey(new KeyEvent(KeyEventKind.Down, Key.A, Key.A, KeyModifiers.None, false, TimeSpan.Zero));
        Assert.Equal(Key.A, Assert.Single(web.Keys).Key);
        view.SendKey(new KeyEvent(KeyEventKind.Down, Key.Tab, Key.Tab, KeyModifiers.Shift, false, TimeSpan.Zero));
        Assert.Equal(["focus leaves backward"], told.Take());
        Assert.False(web.HasKeyboard);
        // Given by the app, which isn't told.
        web.Focus(WebFocus.Last);
        Assert.True(web.HasKeyboard);
        Assert.Empty(told.Told);

        var taking = web.CaptureAsync();
        platform.RunPending();
        var picture = Result(taking);
        Assert.Equal((2, 2), (picture.Width, picture.Height));

        view.Dispose();
        Assert.False(web.IsShown || web.HasKeyboard || web.IsDisposed);
        Assert.Null(web.View);
        web.Dispose();
        Assert.Throws<ObjectDisposedException>(web.Reload);
        Assert.Empty(platform.WebViews!.Views);
    }

    [Fact]
    public void A_download_goes_where_the_app_says_or_nowhere()
    {
        var (_, _, web, told) = WebPage();
        var file = new WebDownload(new Uri(s_site, "/a"), "a.txt", "text/plain", 5);
        Assert.Null(web.RequestDownload(file));
        told.DownloadPath = "/tmp/a.txt";
        Assert.Equal("/tmp/a.txt", web.RequestDownload(file));
        web.EndDownload(file);
        web.EndDownload(file, "lost");
        Assert.Equal(["a.txt saved", "a.txt lost"], told.Take());
    }

    [Fact]
    public void A_platform_may_have_no_pages_or_no_engine()
    {
        Assert.Null(new HeadlessPlatform(new HeadlessOptions { HasWebViews = false }).WebViews);
        var platform = new HeadlessPlatform(new HeadlessOptions { WebViewProblem = "not installed" });
        platform.Launch(new RecordingApplication { ViewCount = 0 });
        var views = platform.WebViews!;
        Assert.Equal("not installed", views.Problem);
        Assert.Throws<InvalidOperationException>(() => views.Create(new WebViewOptions(), new WebRecorder()));
        views.Problem = null;
        views.Create(new WebViewOptions(), new WebRecorder()).Dispose();
    }

    [Fact]
    public void Signing_in_ends_with_the_services_answer_or_the_users_closing_it()
    {
        Assert.Null(new HeadlessPlatform().BrowserSignIn);
        var platform = new HeadlessPlatform(new HeadlessOptions { HasBrowserSignIn = true });
        platform.Launch(new RecordingApplication());
        var signIn = platform.BrowserSignIn!;
        var token = TestContext.Current.CancellationToken;
        var asked = signIn.SignInAsync(null, s_site, "app", isPrivate: true, token);
        Assert.Equal((s_site, true), (signIn.Url, signIn.IsPrivate));
        Assert.True(signIn.SignInAsync(null, s_site, "app", isPrivate: false, token).IsFaulted);
        Assert.Throws<ArgumentException>(() => signIn.Answer(s_site));
        signIn.Answer(new Uri("app:/done?code=1"));
        Assert.False(asked.IsCompleted);
        platform.RunPending();
        Assert.Equal(new Uri("app:/done?code=1"), Result(asked));

        asked = signIn.SignInAsync(null, s_site, "app", isPrivate: false, token);
        signIn.Cancel();
        platform.RunPending();
        Assert.Null(Result(asked));

        using var given = new CancellationTokenSource();
        asked = signIn.SignInAsync(null, s_site, "app", isPrivate: false, given.Token);
        given.Cancel();
        platform.RunPending();
        Assert.True(asked.IsCanceled);
        Assert.Null(signIn.Url);
    }
}
