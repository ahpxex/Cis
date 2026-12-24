using Cis.Graphics;

namespace Cis.Platform.Headless;

/// <summary>
/// Web views without an engine (<see cref="IPlatform.WebViews"/>): each loads nothing, records what the app asks of it,
/// and does what the test has its page do (<see cref="HeadlessWebView"/>).
/// </summary>
public sealed class HeadlessWebViews : IWebViews
{
    private readonly List<HeadlessWebView> _views = new();

    internal HeadlessWebViews(HeadlessPlatform platform)
    {
        Platform = platform;
        Problem = platform.Options.WebViewProblem;
    }

    internal HeadlessPlatform Platform { get; }

    /// <summary>The app's web views, in the order made, those disposed left out.</summary>
    public IReadOnlyList<HeadlessWebView> Views => _views;

    /// <inheritdoc/>
    public string Engine => "Headless 1.0";

    /// <summary>
    /// Why none can be shown: <see cref="HeadlessOptions.WebViewProblem"/> until set, as the user installing the engine
    /// or taking it out changes it. Views made before stay.
    /// </summary>
    public string? Problem { get; set; }

    /// <inheritdoc/>
    public IWebView Create(WebViewOptions options, IWebViewHandler handler)
    {
        WebBridge.Check(options);
        ArgumentNullException.ThrowIfNull(handler);
        Platform.Dispatcher.VerifyAccess();
        if (Problem is { } problem) throw new InvalidOperationException(problem);
        var view = new HeadlessWebView(this, options, handler);
        _views.Add(view);
        return view;
    }

    internal void Remove(HeadlessWebView view) => _views.Remove(view);

    /// <summary>The page with the keyboard in <paramref name="view"/>, if one has it.</summary>
    internal HeadlessWebView? WithKeyboard(HeadlessView view)
    {
        foreach (var web in _views)
        {
            if (web.HasKeyboard && web.View == view) return web;
        }
        return null;
    }

    /// <summary><paramref name="view"/> closed: the web views in it are in none, not disposed.</summary>
    internal void Leave(HeadlessView view)
    {
        foreach (var web in _views)
        {
            if (web.View == view) web.LeaveView();
        }
    }
}

/// <summary>
/// A web view without an engine (see <see cref="HeadlessWebViews"/>): what the app asked of it, to check, and what its
/// page and user do, played by the test, which the handler is told as by a real one, on the UI thread, before the call
/// returns.
/// </summary>
/// <remarks>
/// A page has one stop for Tab: while it has the keyboard, keys sent to the view go to it (<see cref="Keys"/>) and Tab
/// leaves it, but a key with Control, Alt or Command goes to the view's handler and the menu bar first, as with a real one.
/// </remarks>
public sealed class HeadlessWebView : IWebView
{
    private readonly HeadlessWebViews _owner;
    private readonly IWebViewHandler _handler;
    private readonly List<HeadlessPageEntry> _history = new();
    private readonly List<string> _messages = new();
    private readonly List<string> _scripts = new();
    private readonly List<KeyEvent> _keys = new();
    private readonly List<TaskCompletionSource<string?>> _runningScripts = new();
    private readonly List<TaskCompletionSource<Bitmap>> _captures = new();
    private int _at = -1;
    private HeadlessPageEntry? _coming;
    private int _comingAt;
    private WebViewState _state = new(null, "", false, 0, false, false);
    private float _zoom = 1;

    internal HeadlessWebView(HeadlessWebViews owner, WebViewOptions options, IWebViewHandler handler)
    {
        _owner = owner;
        _handler = handler;
        Options = options;
    }

    private HeadlessPlatform Platform => _owner.Platform;

    // ---- what the app asked ------------------------------------------------------------------------------------

    /// <summary>What the app made it with.</summary>
    public WebViewOptions Options { get; }

    /// <summary>What it shows and does, as last told the handler.</summary>
    public WebViewState State => _state;

    /// <summary>The page shown, or loading; null before the first.</summary>
    public Uri? Url => (_coming ?? Current)?.Url;

    /// <summary>The HTML of the app's that is shown or loading, if it is that.</summary>
    public string? Html => (_coming ?? Current)?.Html;

    /// <summary>The view it is in; null while it is in none.</summary>
    public HeadlessView? View { get; private set; }

    /// <summary>Whether it shows (<see cref="IWebView.Show"/>, <see cref="IWebView.Hide"/>).</summary>
    public bool IsShown { get; private set; }

    /// <summary>Where it was shown last, in its view.</summary>
    public Rect Bounds { get; private set; }

    /// <summary>What of the view it may show in.</summary>
    public Rect Clip { get; private set; }

    /// <summary>Whether the page has the keyboard.</summary>
    public bool HasKeyboard { get; private set; }

    /// <summary>Where in the page the app last sent the keyboard.</summary>
    public WebFocus? FocusedAt { get; private set; }

    /// <summary>The messages the app sent, as JSON, that the page got: those sent while it showed a page that may talk with the app.</summary>
    public IReadOnlyList<string> Messages => _messages;

    /// <summary>The scripts the app ran, in order.</summary>
    public IReadOnlyList<string> Scripts => _scripts;

    /// <summary>The keys the page got.</summary>
    public IReadOnlyList<KeyEvent> Keys => _keys;

    /// <summary>How many times the app cleared the data.</summary>
    public int Clears { get; private set; }

    /// <summary>Whether the app disposed it.</summary>
    public bool IsDisposed { get; private set; }

    /// <summary>
    /// What a script the app runs gives, as JSON, or throws (a <see cref="WebScriptException"/>); it answers in posted
    /// work. Null (at first) for scripts that return nothing.
    /// </summary>
    public Func<string, string?>? RunsScript { get; set; }

    /// <summary>What pictures of the page show: one color, <see cref="PageColor"/>.</summary>
    public Color PageColor { get; set; } = Color.FromRgb(0xDD, 0xE8, 0xF5);

    /// <summary>Whether a picture asked for is given at once (in posted work); set to false to keep them waiting, as a slow page does.</summary>
    public bool GivesPictures { get; set; } = true;

    /// <summary>How many pictures were asked for.</summary>
    public int PicturesTaken { get; private set; }

    /// <inheritdoc/>
    public float Zoom
    {
        get => _zoom;
        set => _zoom = WebBridge.CheckZoom(value);
    }

    /// <inheritdoc/>
    public void Load(Uri url)
    {
        Check();
        WebBridge.Check(url);
        Start(new HeadlessPageEntry(url, null), _at + 1);
    }

    /// <inheritdoc/>
    public void LoadHtml(string html)
    {
        Check();
        WebBridge.Check(html);
        Start(new HeadlessPageEntry(null, html), _at + 1);
    }

    /// <inheritdoc/>
    public void GoBack()
    {
        Check();
        if (_at > 0) Go(_at - 1);
    }

    /// <inheritdoc/>
    public void GoForward()
    {
        Check();
        if (_at >= 0 && _at < _history.Count - 1) Go(_at + 1);
    }

    /// <inheritdoc/>
    public void Reload()
    {
        Check();
        if (Current is { } page) Start(page, _at);
    }

    /// <inheritdoc/>
    public void Stop()
    {
        Check();
        if (_coming is null) return;
        _coming = null;
        Tell();
    }

    /// <inheritdoc/>
    public Task<string?> RunScriptAsync(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        Check();
        _scripts.Add(script);
        var running = new TaskCompletionSource<string?>();
        _runningScripts.Add(running);
        Platform.Dispatcher.Post(() =>
        {
            if (!_runningScripts.Remove(running)) return;
            try
            {
                running.SetResult(RunsScript?.Invoke(script));
            }
            catch (WebScriptException ex)
            {
                running.SetException(ex);
            }
        });
        return running.Task;
    }

    /// <inheritdoc/>
    public void PostMessage(string json)
    {
        WebBridge.CheckMessage(json);
        Check();
        // As the backends decide it: by the page that shows, not the one coming.
        if (Current is { } page && WebBridge.MessageScript(Options.MessageOrigins, json, page.Url?.AbsoluteUri, null, page.Url is null) is not null) _messages.Add(json);
    }

    /// <inheritdoc/>
    public void Show(IPlatformView view, Rect bounds, Rect clip)
    {
        ArgumentNullException.ThrowIfNull(view);
        Check();
        if (view is not HeadlessView headless || headless.IsClosed) throw new ArgumentException("A web view shows in an open view of its own platform.", nameof(view));
        if (bounds.Intersect(clip).IsEmpty) throw new ArgumentException("A web view shown shows something: hide one wholly clipped.", nameof(clip));
        if (View != headless) HasKeyboard = false;
        View = headless;
        IsShown = true;
        Bounds = bounds;
        Clip = clip;
    }

    /// <inheritdoc/>
    public void Hide()
    {
        Check();
        IsShown = false;
        HasKeyboard = false;
    }

    /// <inheritdoc/>
    public void Focus(WebFocus at)
    {
        Check();
        if (!IsShown) return;
        FocusedAt = at;
        HasKeyboard = true;
    }

    /// <inheritdoc/>
    public void Unfocus()
    {
        Check();
        HasKeyboard = false;
    }

    /// <inheritdoc/>
    public Task<Bitmap> CaptureAsync()
    {
        Check();
        if (View is null) return Task.FromException<Bitmap>(new InvalidOperationException("The page hasn't shown yet."));
        PicturesTaken++;
        var capture = new TaskCompletionSource<Bitmap>();
        _captures.Add(capture);
        if (GivesPictures) Platform.Dispatcher.Post(GivePictures);
        return capture.Task;
    }

    /// <inheritdoc/>
    public Task ClearDataAsync()
    {
        Check();
        Clears++;
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (IsDisposed) return;
        Platform.Dispatcher.VerifyAccess();
        IsDisposed = true;
        IsShown = false;
        HasKeyboard = false;
        View = null;
        _owner.Remove(this);
        EndScripts();
        foreach (var capture in _captures) _ = capture.TrySetCanceled();
        _captures.Clear();
    }

    // ---- what the page and its user do -------------------------------------------------------------------------

    /// <summary>The page loading arrived, titled <paramref name="title"/>.</summary>
    /// <exception cref="InvalidOperationException">None is loading.</exception>
    public void FinishLoading(string title = "") => Play(() =>
    {
        var page = _coming ?? throw new InvalidOperationException("No page is loading.");
        _coming = null;
        if (_comingAt < _history.Count && !ReferenceEquals(_history[_comingAt], page)) _history.RemoveRange(_comingAt, _history.Count - _comingAt);
        if (_comingAt == _history.Count) _history.Add(page);
        _at = _comingAt;
        page.Title = title;
        EndScripts();
        Tell();
        _handler.OnLoaded();
    });

    /// <summary>The page loading didn't come: the one before stays.</summary>
    /// <exception cref="InvalidOperationException">None is loading.</exception>
    public void FailLoading(string message = "The server can't be found.") => Play(() =>
    {
        var page = _coming ?? throw new InvalidOperationException("No page is loading.");
        _coming = null;
        Tell();
        _handler.OnLoadFailed(page.Url, message);
    });

    /// <summary>As much of the page loading came.</summary>
    public void SetProgress(double progress) => Play(() => Tell(progress));

    /// <summary>The page goes to <paramref name="url"/>: the user pressed a link, or its script or a redirect did. The app is asked; where it allows, the page starts loading.</summary>
    /// <returns>What the app decided.</returns>
    public WebNavigationDecision Navigate(Uri url, bool isUserInitiated = true, bool isRedirect = false)
    {
        var decision = WebNavigationDecision.Cancel;
        Play(() =>
        {
            decision = _handler.OnNavigating(new WebNavigation(url, isUserInitiated, isRedirect));
            if (decision == WebNavigationDecision.Allow) Start(new HeadlessPageEntry(url, null), _at + 1);
        });
        return decision;
    }

    /// <summary>The page asks for a new window.</summary>
    public void OpenWindow(Uri url, bool isUserInitiated = true) => Play(() => _handler.OnNewWindow(new WebNavigation(url, isUserInitiated, false)));

    /// <summary>The page sends the app <paramref name="json"/> (<c>cis.postMessage</c>), from its own origin.</summary>
    /// <returns>Whether the app was told: only of a page that may talk with it.</returns>
    public bool SendMessage(string json)
    {
        WebBridge.CheckMessage(json);
        if (Origin is not { } origin || !Options.MessageOrigins.Contains(origin)) return false;
        Play(() => _handler.OnMessage(json, origin));
        return true;
    }

    /// <summary>The page wants a file downloaded; the path the app gave for it, or null as it refused.</summary>
    public string? RequestDownload(WebDownload download)
    {
        string? path = null;
        Play(() => path = _handler.OnDownload(download));
        return path;
    }

    /// <summary>A download the app gave a path ended, saved unless <paramref name="error"/> says why not (nothing is written here).</summary>
    public void EndDownload(WebDownload download, string? error = null) => Play(() => _handler.OnDownloadEnded(download, error));

    /// <summary>The user presses in the page: it gets the keyboard, and the app is told.</summary>
    /// <exception cref="InvalidOperationException">It doesn't show.</exception>
    public void Press()
    {
        if (!IsShown) throw new InvalidOperationException("The page doesn't show: the user can't press in it.");
        Play(() =>
        {
            if (HasKeyboard) return;
            HasKeyboard = true;
            _handler.OnFocused();
        });
    }

    /// <summary>The page's process ends.</summary>
    public void Crash(string reason = "The page stopped working.") => Play(() =>
    {
        _coming = null;
        EndScripts();
        _handler.OnProcessFailed(reason);
    });

    /// <summary>Gives the pictures asked for and kept waiting (<see cref="GivesPictures"/>).</summary>
    public void GivePictures()
    {
        if (_captures.Count == 0) return;
        var scale = View?.Metrics.Scale ?? 1;
        var width = Math.Max(1, (int)MathF.Round(Bounds.Width * scale));
        var height = Math.Max(1, (int)MathF.Round(Bounds.Height * scale));
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)MathF.Round(PageColor.R * 255);
            pixels[i + 1] = (byte)MathF.Round(PageColor.G * 255);
            pixels[i + 2] = (byte)MathF.Round(PageColor.B * 255);
            pixels[i + 3] = 255;
        }
        var picture = new Bitmap(width, height, pixels);
        var captures = _captures.ToArray();
        _captures.Clear();
        foreach (var capture in captures) capture.SetResult(picture);
    }

    /// <summary>A key sent to the view while the page has the keyboard.</summary>
    internal bool TakeKey(in KeyEvent e)
    {
        if (e.Key == Key.Tab)
        {
            if (e.Kind != KeyEventKind.Down) return true;
            var forward = (e.Modifiers & KeyModifiers.Shift) == 0;
            // It has one stop: Tab goes on out of it.
            HasKeyboard = false;
            _handler.OnFocusLeaving(forward);
            return true;
        }
        _keys.Add(e);
        return true;
    }

    internal void LeaveView()
    {
        View = null;
        IsShown = false;
        HasKeyboard = false;
    }

    private HeadlessPageEntry? Current => _at >= 0 ? _history[_at] : null;

    private string? Origin => Current is not { } page ? null : page.Url is { } url ? WebOrigins.Of(url) : WebOrigins.Html;

    private void Go(int index)
    {
        var page = _history[index];
        if (page.Url is { } url && _handler.OnNavigating(new WebNavigation(url, false, false)) != WebNavigationDecision.Allow) return;
        Start(page, index);
    }

    // As an engine's: the app's call returned before it hears of it.
    private void Start(HeadlessPageEntry page, int at)
    {
        _coming = page;
        _comingAt = at;
        Platform.Dispatcher.Post(() =>
        {
            if (!IsDisposed && ReferenceEquals(_coming, page)) Tell(0.1);
        });
    }

    private void Tell(double progress = 1)
    {
        var page = _coming ?? Current;
        _state = new WebViewState(page?.Url, Current?.Title ?? "", _coming is not null, progress, _at > 0, _at >= 0 && _at < _history.Count - 1);
        _handler.OnStateChanged(_state);
    }

    private void EndScripts()
    {
        var running = _runningScripts.ToArray();
        _runningScripts.Clear();
        foreach (var script in running) script.SetCanceled();
    }

    private void Play(Action what)
    {
        Check();
        Platform.RunAsApp(what);
    }

    private void Check()
    {
        Platform.Dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(IsDisposed, this);
    }

    private sealed class HeadlessPageEntry(Uri? url, string? html)
    {
        public Uri? Url { get; } = url;
        public string? Html { get; } = html;
        public string Title { get; set; } = "";
    }
}

/// <summary>
/// Signing in through the browser (<see cref="IPlatform.BrowserSignIn"/>), played by the test: a request waits for the
/// service's answer (<see cref="Answer"/>) or the user's closing it (<see cref="Cancel"/>).
/// </summary>
public sealed class HeadlessBrowserSignIn : IBrowserSignIn
{
    private readonly HeadlessPlatform _platform;
    private TaskCompletionSource<Uri?>? _asking;
    private string _scheme = "";

    internal HeadlessBrowserSignIn(HeadlessPlatform platform) => _platform = platform;

    /// <summary>The page open for the user to sign in; null while none is.</summary>
    public Uri? Url { get; private set; }

    /// <summary>Whether it was asked to start without the user's cookies.</summary>
    public bool IsPrivate { get; private set; }

    /// <inheritdoc/>
    public Task<Uri?> SignInAsync(IPlatformView? view, Uri url, string callbackScheme, bool isPrivate, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentException.ThrowIfNullOrEmpty(callbackScheme);
        _platform.Dispatcher.VerifyAccess();
        if (_asking is not null) return Task.FromException<Uri?>(new InvalidOperationException("A sign-in is already open."));
        var asking = _asking = new TaskCompletionSource<Uri?>();
        _scheme = callbackScheme;
        Url = url;
        IsPrivate = isPrivate;
        if (cancellation.CanBeCanceled)
        {
            var registration = cancellation.Register(() => _platform.Dispatcher.Post(() =>
            {
                if (_asking == asking) End().SetCanceled(cancellation);
            }));
            _ = asking.Task.ContinueWith(_ => registration.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        return asking.Task;
    }

    /// <summary>The service sends the browser to <paramref name="callback"/>, a URL of the scheme the app waits for: the request completes in posted work.</summary>
    public void Answer(Uri callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (_asking is null) throw new InvalidOperationException("No sign-in is open.");
        if (!string.Equals(callback.Scheme, _scheme, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException($"The app waits for a URL of {_scheme}:, which '{callback}' isn't.", nameof(callback));
        var asking = End();
        _platform.Dispatcher.Post(() => asking.SetResult(callback));
    }

    /// <summary>The user closes it.</summary>
    public void Cancel()
    {
        if (_asking is null) throw new InvalidOperationException("No sign-in is open.");
        var asking = End();
        _platform.Dispatcher.Post(() => asking.SetResult(null));
    }

    private TaskCompletionSource<Uri?> End()
    {
        var asking = _asking!;
        _asking = null;
        Url = null;
        return asking;
    }
}
