using System.Text;
using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A web page for the app, in the system's browser engine (the platform's <see cref="IWebView"/>): what it shows and
/// does as signals a view binds to (<see cref="Url"/>, <see cref="Title"/>, <see cref="IsLoading"/>...), what the app
/// asks of it, and what it asks of the app. A <see cref="WebView"/> shows it. Used on the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// Made in a block with <c>UseWebPage</c>, it belongs to the block (disposed with it) and comes to life when its window
/// opens: what the app asked it to load before is loaded then. Made with an <see cref="Application"/> that has
/// launched, it is the app's to dispose, and keeps its page while no view shows it.
/// </para>
/// <para>
/// A page is somebody else's code. It gets nothing of the app's unless the app gives it: messages only from the
/// origins named (<see cref="WebPageOptions.MessageOrigins"/>), no files, no permission, no windows, no downloads. By
/// itself a page goes only to web pages; a link that wants a new window opens in the user's browser if the user pressed
/// it, and so do mail and phone links; everything else is dropped. <see cref="Navigating"/>, <see cref="NewWindow"/> and
/// <see cref="Download"/> decide otherwise.
/// </para>
/// <para>
/// Whatever they decide, a URL of a page's leaves the app only when it is a web page's, or one of mail or a phone number
/// the user pressed: another scheme would hand a page's words to whichever program registered it, so the app names those
/// it wants (<see cref="WebPageOptions.OutsideSchemes"/>). A file never does, here or on another computer.
/// </para>
/// <para>
/// Where the system can show none (Linux, or Windows without the WebView2 runtime), <see cref="Problem"/> says why,
/// nothing loads, and the view offers to open the page in the user's browser.
/// </para>
/// </remarks>
public sealed class WebPage : IDisposable
{
    private const string NoWebViews = "Pages don't show inside apps on this system.";
    private const string NotOpen = "The page isn't in an open window yet, so it runs no script.";

    private readonly WebPageOptions _options;
    private readonly Handler _handler;
    private readonly Signal<Uri?> _url = new(null);
    private readonly Signal<string> _title = new("");
    private readonly Signal<bool> _isLoading = new(false);
    private readonly Signal<double> _progress = new(0);
    private readonly Signal<bool> _canGoBack = new(false);
    private readonly Signal<bool> _canGoForward = new(false);
    private readonly Signal<string?> _error = new(null);
    private readonly Signal<string?> _problem = new(null);
    private Application? _app;
    private IPlatform? _platform;
    private IWebView? _view;
    private Action<IWebView>? _loadWhenAttached;
    private float _zoom = 1;
    private bool _disposed;

    /// <summary>A page of <paramref name="app"/>'s platform, nothing loaded. Dispose it when done.</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched.</exception>
    /// <exception cref="ArgumentException">An origin in the options isn't one.</exception>
    public WebPage(Application app, WebPageOptions? options = null)
        : this(options)
    {
        ArgumentNullException.ThrowIfNull(app);
        Attach(app, app.Platform);
    }

    // One that comes to life when its window opens (UseWebPage).
    internal WebPage(WebPageOptions? options)
    {
        _options = options ?? new WebPageOptions();
        foreach (var origin in _options.MessageOrigins)
        {
            if (!WebOrigins.IsValid(origin))
                throw new ArgumentException($"'{origin}' isn't an origin: write https://host, with the port where it isn't the scheme's own, and no path.", nameof(options));
        }
        foreach (var scheme in _options.OutsideSchemes)
        {
            if (!Uri.CheckSchemeName(scheme) || IsNeverOutside(scheme))
                throw new ArgumentException($"'{scheme}' isn't a scheme pages may open other apps with: name an app's own, such as 'zoommtg'.", nameof(options));
        }
        _handler = new Handler(this);
    }

    /// <summary>The page's address, or the one asked for where none shows; null for a page of the app's own HTML. Tracked.</summary>
    public IReadOnlySignal<Uri?> Url => _url;

    /// <summary>The page's title; empty until it has one. Tracked.</summary>
    public IReadOnlySignal<string> Title => _title;

    /// <summary>Whether a page is loading. Tracked.</summary>
    public IReadOnlySignal<bool> IsLoading => _isLoading;

    /// <summary>How much of it loaded, 0 to 1, as the engine estimates; 0 while it loads where the engine estimates none (Windows). Tracked.</summary>
    public IReadOnlySignal<double> Progress => _progress;

    /// <summary>Whether there is a page to go back to. Tracked.</summary>
    public IReadOnlySignal<bool> CanGoBack => _canGoBack;

    /// <summary>Whether there is a page to go forward to. Tracked.</summary>
    public IReadOnlySignal<bool> CanGoForward => _canGoForward;

    /// <summary>
    /// Why the page asked for last didn't load, or that its process ended, in the system's words; null once another
    /// starts to load. Tracked.
    /// </summary>
    public IReadOnlySignal<string?> Error => _error;

    /// <summary>Why the system can show no page here (see the remarks); null where it can, and before the window opens. Tracked.</summary>
    public IReadOnlySignal<string?> Problem => _problem;

    /// <summary>
    /// Decides where the page goes when it is going somewhere itself (a link pressed, a script, a redirect); null for
    /// what the remarks say. Not asked of what the app loads.
    /// </summary>
    public Func<WebNavigation, WebNavigationDecision>? Navigating { get; set; }

    /// <summary>What to do when the page wants a new window; null opens a web page the user pressed a link to in their browser, and drops the rest.</summary>
    public Action<WebNavigation>? NewWindow { get; set; }

    /// <summary>Where to save a file the page wants downloaded, as a full path, or null to refuse it; null refuses all.</summary>
    public Func<WebDownload, string?>? Download { get; set; }

    /// <summary>A download given a path ended: saved, or not, with the reason.</summary>
    public event Action<WebDownload, string?>? DownloadEnded;

    /// <summary>A page finished loading.</summary>
    public event Action? Loaded;

    /// <summary>
    /// The page sent the app a message (<c>cis.postMessage(value)</c> in its script), from one of the origins that may.
    /// What it says is still the page's to say: read it as untrusted input.
    /// </summary>
    public event Action<WebMessage>? MessageReceived;

    /// <summary>How large the page shows, 1 being its own size; 0.25 to 5.</summary>
    public float Zoom
    {
        get => _zoom;
        set
        {
            if (value is not (>= 0.25f and <= 5)) throw new ArgumentOutOfRangeException(nameof(value), value, "A page's zoom is from 0.25 to 5.");
            _zoom = value;
            _view?.Zoom = value;
        }
    }

    /// <summary>The platform's view, once there is one.</summary>
    internal IWebView? View => _view;

    /// <summary>The element showing it, one at a time.</summary>
    internal WebView? Element { get; set; }

    /// <summary>There is a platform's view now, or none can be made: the element showing it draws again.</summary>
    internal event Action? Attached;

    /// <summary>Loads the page at <paramref name="url"/>, an <c>https</c> or <c>http</c> one.</summary>
    /// <exception cref="ArgumentException">It is another kind of URL: a web view reads no files.</exception>
    public void Load(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!IsWeb(url)) throw new ArgumentException($"A web view loads https and http URLs, not '{url}'.", nameof(url));
        Start(url, view => view.Load(url));
    }

    /// <summary>Shows <paramref name="html"/>, a whole page of the app's making (at most 2 MB), which can reach the web but no files.</summary>
    /// <exception cref="ArgumentException">It is longer.</exception>
    public void LoadHtml(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        if (Encoding.UTF8.GetByteCount(html) > IWebView.MaxHtmlBytes) throw new ArgumentException("A page given as HTML is at most 2 MB: serve a larger one.", nameof(html));
        Start(null, view => view.LoadHtml(html));
    }

    /// <inheritdoc cref="IWebView.GoBack"/>
    public void GoBack() => Alive?.GoBack();

    /// <inheritdoc cref="IWebView.GoForward"/>
    public void GoForward() => Alive?.GoForward();

    /// <inheritdoc cref="IWebView.Reload"/>
    public void Reload()
    {
        Alive?.Reload();
        _error.Value = null;
    }

    /// <inheritdoc cref="IWebView.Stop"/>
    public void Stop() => Alive?.Stop();

    /// <inheritdoc cref="IWebView.RunScriptAsync"/>
    /// <exception cref="InvalidOperationException">The page isn't in an open window yet, or can't show here.</exception>
    public Task<string?> RunScriptAsync(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        return Alive is { } view ? view.RunScriptAsync(script) : throw new InvalidOperationException(_problem.Peek() ?? NotOpen);
    }

    /// <inheritdoc cref="IWebView.PostMessage"/>
    public void PostMessage(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        Alive?.PostMessage(json);
    }

    /// <summary>A picture of the page as it shows, in device pixels.</summary>
    /// <exception cref="InvalidOperationException">It shows nowhere yet, or can't here.</exception>
    public Task<Bitmap> CaptureAsync() => Alive?.CaptureAsync() ?? throw new InvalidOperationException(_problem.Peek() ?? "The page doesn't show yet.");

    /// <inheritdoc cref="IWebView.ClearDataAsync"/>
    public Task ClearDataAsync() => Alive?.ClearDataAsync() ?? Task.CompletedTask;

    /// <summary>Opens the page in the user's browser; whether there was one to open.</summary>
    public bool OpenOutside() => _url.Peek() is { } url && OpenInSystem(url, isUserInitiated: false);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _loadWhenAttached = null;
        Element?.OnPageDisposed();
        _view?.Dispose();
        _view = null;
    }

    private IWebView? Alive
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _view;
        }
    }

    /// <summary>The window it is for opened: makes the platform's view and loads what was asked for.</summary>
    internal void Attach(Application? app, IPlatform platform)
    {
        if (_disposed || _platform is not null) return;
        _app = app;
        _platform = platform;
        Make();
    }

    private void Make()
    {
        if (_platform!.WebViews is not { } views)
        {
            _problem.Value = NoWebViews;
        }
        else if (views.Problem is { } problem)
        {
            _problem.Value = problem;
        }
        else
        {
            _problem.Value = null;
            _view = views.Create(new WebViewOptions
            {
                KeepsData = _options.KeepsData,
                UserAgent = _options.UserAgent,
                MessageOrigins = _options.MessageOrigins,
                AllowsDeveloperTools = _options.AllowsDeveloperTools ?? _app?.DeveloperTools is not null,
            }, _handler);
            if (_zoom != 1) _view.Zoom = _zoom;
            _loadWhenAttached?.Invoke(_view);
            _loadWhenAttached = null;
        }
        Attached?.Invoke();
    }

    private void Start(Uri? url, Action<IWebView> load)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // What the system lacked may have been installed since.
        if (_platform is not null && _view is null) Make();
        _error.Value = null;
        if (_view is { } view)
        {
            load(view);
            return;
        }
        _url.Value = url;
        _loadWhenAttached = load;
    }

    private static bool IsWeb(Uri url) => url.IsAbsoluteUri && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp);

    /// <summary>
    /// Opens a URL a page chose in the app the system has for it, if a page may (see the remarks of the class); whether
    /// it did.
    /// </summary>
    private bool OpenInSystem(Uri url, bool isUserInitiated) => MayOpenOutside(url, isUserInitiated) && _platform?.OpenUrl(url) == true;

    private bool MayOpenOutside(Uri url, bool isUserInitiated)
    {
        if (!url.IsAbsoluteUri || url.IsFile || url.IsUnc) return false;
        if (IsWeb(url)) return true;
        if (!isUserInitiated) return false;
        if (url.Scheme is "mailto" or "tel") return true;
        foreach (var scheme in _options.OutsideSchemes)
        {
            if (string.Equals(scheme, url.Scheme, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // Files, and what is a page's own or runs script: no app is behind these, or none should be reached from a page.
    private static bool IsNeverOutside(string scheme) =>
        scheme.ToLowerInvariant() is "file" or "javascript" or "vbscript" or "data" or "blob" or "about";

    /// <summary>What the platform's view tells and asks, apart from the page's own members.</summary>
    private sealed class Handler(WebPage page) : IWebViewHandler
    {
        public void OnStateChanged(in WebViewState state) => Reactive.Reactive.Batch((page, state), static s =>
        {
            var (page, state) = s;
            if (state.IsLoading && !page._isLoading.Peek()) page._error.Value = null;
            page._url.Value = state.Url;
            var titled = page._title.Peek() != state.Title;
            page._title.Value = state.Title;
            if (titled) page.Element?.OnPageTitleChanged();
            page._isLoading.Value = state.IsLoading;
            page._progress.Value = state.Progress;
            page._canGoBack.Value = state.CanGoBack;
            page._canGoForward.Value = state.CanGoForward;
        });

        public WebNavigationDecision OnNavigating(in WebNavigation navigation)
        {
            var url = navigation.Url;
            var web = IsWeb(url);
            // What isn't a web page is offered to the system, which gets it only if a page may open it (OpenInSystem).
            var decision = page.Navigating?.Invoke(navigation) ?? (web ? WebNavigationDecision.Allow : WebNavigationDecision.OpenOutside);
            if (decision == WebNavigationDecision.OpenOutside && !page._disposed) _ = page.OpenInSystem(url, navigation.IsUserInitiated);
            // Whatever the app says, a page goes only to web pages: not to files.
            return web ? decision : WebNavigationDecision.Cancel;
        }

        public void OnNewWindow(in WebNavigation navigation)
        {
            if (page.NewWindow is { } handler) handler(navigation);
            else if (navigation.IsUserInitiated) _ = page.OpenInSystem(navigation.Url, isUserInitiated: true);
        }

        public void OnLoaded() => page.Loaded?.Invoke();

        public void OnLoadFailed(Uri? url, string message) => page._error.Value = message;

        public void OnMessage(string json, string origin) => page.MessageReceived?.Invoke(new WebMessage(json, origin));

        public string? OnDownload(WebDownload download) => page.Download?.Invoke(download);

        public void OnDownloadEnded(WebDownload download, string? error) => page.DownloadEnded?.Invoke(download, error);

        public void OnFocused() => page.Element?.OnPageFocused();

        public void OnFocusLeaving(bool forward) => page.Element?.OnPageFocusLeaving(forward);

        public void OnProcessFailed(string reason)
        {
            page._isLoading.Value = false;
            page._error.Value = reason;
        }
    }
}

/// <summary>How a <see cref="WebPage"/> is made, for as long as it lives.</summary>
public sealed record WebPageOptions
{
    /// <inheritdoc cref="WebViewOptions.KeepsData"/>
    public bool KeepsData { get; init; } = true;

    /// <inheritdoc cref="WebViewOptions.UserAgent"/>
    public string? UserAgent { get; init; }

    /// <inheritdoc cref="WebViewOptions.MessageOrigins"/>
    public IReadOnlyList<string> MessageOrigins { get; init; } = [];

    /// <summary>
    /// The schemes of other apps' URLs a page may open them with, when the user pressed a link to one: <c>zoommtg</c>, the
    /// app's own. None at first, as the program behind a scheme gets whatever the page wrote in the URL; name only those
    /// the app's pages need. Web pages, mail and phone links need no naming; files, <c>javascript</c>, <c>data</c> and
    /// the like can't be named.
    /// </summary>
    public IReadOnlyList<string> OutsideSchemes { get; init; } = [];

    /// <summary>
    /// Whether the engine's own developer tools open on the page; null (the default) where the app's do
    /// (<see cref="Application.DeveloperTools"/>): in development builds, not in published ones.
    /// </summary>
    public bool? AllowsDeveloperTools { get; init; }
}

/// <summary>A message a page sent the app (<see cref="WebPage.MessageReceived"/>).</summary>
/// <param name="Json">What it sent, as JSON.</param>
/// <param name="Origin">Where the page is from: one of <see cref="WebPageOptions.MessageOrigins"/>.</param>
public sealed record WebMessage(string Json, string Origin);
