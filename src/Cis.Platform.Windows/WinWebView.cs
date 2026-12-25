using Cis.Interop.Windows;
using Cis.Threading;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// A web page in one of the app's windows (<see cref="IWebView"/>): WebView2's window in a child window of the backend's
/// own, which clips it.
/// </summary>
/// <remarks>
/// <para>
/// The engine starts beside the app: until its controller is there (<see cref="Attach"/>), what is asked of the view
/// waits in order. Its browser process can end too, and the controller with it; the next page loaded starts another.
/// </para>
/// <para>
/// Scripts, pictures and automation's input go over the engine's DevTools protocol (<c>CallDevToolsProtocolMethod</c>):
/// its <c>Runtime.evaluate</c> awaits what a script returns and says what it threw, which <c>ExecuteScript</c> doesn't.
/// So does the page's origin: <c>Page.getFrameTree</c> has it as the browser judges it, apart from the page's address,
/// which a page kept in a sandbox by its server shares with those that aren't.
/// </para>
/// <para>
/// UI Automation finds the page under the window, beside the root of the handler's tree, as Windows places any child
/// window; not inside the element that shows it.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinWebView : IWebView
{
    /// <summary>The child window that clips the engine's to what isn't scrolled away; it draws nothing.</summary>
    private sealed class Host : WindowTarget
    {
        protected internal override nint OnMessage(nint hwnd, uint message, nuint wParam, nint lParam) =>
            message == WM_ERASEBKGND ? 1 : DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private readonly WinWebViews _owner;
    private readonly WinPlatform _platform;
    private readonly WebViewOptions _options;
    private readonly IWebViewHandler _handler;
    private readonly string[] _origins;
    private readonly Host _host = new();
    // Null for one that keeps its data.
    private readonly PrivateProfile? _privateProfile;

    private ICoreWebView2Controller* _controller;
    private ICoreWebView2* _web;
    // Lets go of an engine whose browser process ended, once the call of its that told so has returned.
    private Action? _releaseEnded;
    private bool _starting;
    // What was asked before the controller was there, in order.
    private readonly List<Action> _whenAttached = [];

    private WebViewState _told = new(null, "", false, 0, false, false);
    // The navigation under way, and the page shown: its address (null before the first, and for the app's HTML), whether it
    // is the app's HTML, and its origin as the engine judges it, once it said (what waits for that is kept, in order).
    private ulong _navigation;
    private bool _loading;
    private bool _contentCame;
    private Uri? _document;
    private bool _showsHtml;
    private bool _committed;
    private int _documentNumber;
    private string? _engineOrigin;
    private readonly List<Action> _whenOriginKnown = [];

    // What the app asked to load, in order, until the engine tells of it: not the page's doing. Null is the app's HTML.
    private readonly List<(Uri? Url, bool Stopped)> _ownLoads = [];
    private ulong _htmlNavigation;
    // What to load again in a new browser process.
    private Action? _lastLoad;

    private float _zoom = 1;
    private readonly List<TaskCompletionSource<string?>> _running = [];
    private readonly List<Download> _downloads = [];

    internal WinWebView(WinWebViews owner, WebViewOptions options, IWebViewHandler handler)
    {
        _owner = owner;
        _platform = owner.Platform;
        _options = options;
        _handler = handler;
        _origins = [.. options.MessageOrigins];
        if (!options.KeepsData) _privateProfile = new PrivateProfile();
        WindowClass.Create(_host, "", WS_CHILD | WS_CLIPCHILDREN, 0, 0, 0, 1, 1, _platform.HiddenWindow);
        Start();
    }

    internal bool IsDisposed { get; private set; }

    private Dispatcher Dispatcher => _platform.Dispatcher;

    private void Check()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        Dispatcher.VerifyAccess();
    }

    // ---- the engine's start and end --------------------------------------------------------------------------------

    private void Start()
    {
        if (_starting) return;
        _starting = true;
        _owner.WithEnvironment(MakeController, FailToStart);
    }

    private void FailToStart(string problem)
    {
        _starting = false;
        if (IsDisposed) return;
        var url = _ownLoads.Count > 0 ? _ownLoads[^1].Url : null;
        var asked = _ownLoads.Count > 0;
        _whenAttached.Clear();
        _ownLoads.Clear();
        CancelScripts();
        if (asked) _handler.OnLoadFailed(url, problem);
    }

    private void MakeController(nint made)
    {
        if (IsDisposed) return;
        var environment = Com.Query<IUnknown, ICoreWebView2Environment10>((IUnknown*)made, ICoreWebView2Environment10.IID);
        var completion = ComObjects.InterfaceOf<IControllerCreatedHandler>(new WebViewCompletion((result, controller) =>
        {
            if (IsDisposed)
            {
                if (result >= 0 && controller != 0) _ = ((ICoreWebView2Controller*)controller)->Close();
                return;
            }
            if (result < 0 || controller == 0) FailToStart($"The page's window couldn't be made: 0x{result:X8}.");
            else Attach((ICoreWebView2Controller*)controller);
        }));
        ICoreWebView2ControllerOptions* options = null;
        try
        {
            int result;
            if (_privateProfile is null)
            {
                result = ((ICoreWebView2Environment*)made)->CreateController(_host.Handle, completion);
            }
            else
            {
                // Never one that keeps data in its place.
                if (environment is null)
                {
                    FailToStart("This WebView2 Runtime can't show a page without keeping its data: it needs an update.");
                    return;
                }
                Com.ThrowIfFailed(environment->CreateControllerOptions(&options), "CreateCoreWebView2ControllerOptions");
                fixed (char* name = _privateProfile.Name) Com.ThrowIfFailed(options->SetProfileName(name), "put_ProfileName");
                Com.ThrowIfFailed(options->SetIsInPrivateMode(1), "put_IsInPrivateModeEnabled");
                result = environment->CreateControllerWithOptions(_host.Handle, options, completion);
            }
            if (result < 0) FailToStart($"The page's window couldn't be made: 0x{result:X8}.");
        }
        finally
        {
            Com.Release(ref options);
            Com.Release(ref environment);
            _ = ((IUnknown*)completion)->Release();
        }
    }

    private void Attach(ICoreWebView2Controller* controller)
    {
        _ = ((IUnknown*)controller)->AddRef();
        _controller = controller;
        ICoreWebView2* web = null;
        Com.ThrowIfFailed(controller->GetWebView(&web), "get_CoreWebView2");
        _web = web;
        ApplySettings();
        AddEvents();
        ApplyPlace();
        if (_zoom != 1) _ = controller->SetZoomFactor(_zoom);
        // The page's side of the messages runs in every page from the first on: what waits, waits for it too.
        if (_origins.Length == 0)
        {
            Ready();
            return;
        }
        var added = ComObjects.InterfaceOf<IScriptAddedHandler>(new WebViewCompletion((_, _) =>
        {
            if (!IsDisposed && _controller is not null) Ready();
        }));
        fixed (char* script = WebBridge.StartScript(_origins, "chrome.webview.postMessage(s)"))
            Com.ThrowIfFailed(web->AddScriptToExecuteOnDocumentCreated(script, added), "AddScriptToExecuteOnDocumentCreated");
        _ = ((IUnknown*)added)->Release();
    }

    private void Ready()
    {
        _starting = false;
        var asked = _whenAttached.ToArray();
        _whenAttached.Clear();
        foreach (var action in asked)
        {
            if (IsDisposed) return;
            action();
        }
    }

    /// <summary>Runs <paramref name="action"/> with the controller there: now, or once it is.</summary>
    private void WhenAttached(Action action)
    {
        if (_controller is not null && !_starting)
        {
            action();
            return;
        }
        _whenAttached.Add(action);
        Start();
    }

    private void ApplySettings()
    {
        ICoreWebView2Settings* settings = null;
        Com.ThrowIfFailed(_web->GetSettings(&settings), "get_Settings");
        _ = settings->SetIsWebMessageEnabled(_origins.Length > 0 ? 1 : 0);
        _ = settings->SetIsStatusBarEnabled(0);
        _ = settings->SetAreDevToolsEnabled(_options.AllowsDeveloperTools ? 1 : 0);
        _ = settings->SetAreHostObjectsAllowed(0);
        // Its zoom is the app's (Zoom), not the wheel's.
        _ = settings->SetIsZoomControlEnabled(0);
        if (_options.UserAgent is { } agent)
        {
            var agents = Com.Query<ICoreWebView2Settings, ICoreWebView2Settings2>(settings, ICoreWebView2Settings2.IID);
            if (agents is not null)
            {
                fixed (char* text = agent) _ = agents->SetUserAgent(text);
            }
            Com.Release(ref agents);
        }
        // A page in an app is no browser: its shortcuts (find, print, reload) are the app's to have. Editing's work.
        var keys = Com.Query<ICoreWebView2Settings, ICoreWebView2Settings3>(settings, ICoreWebView2Settings3.IID);
        if (keys is not null) _ = keys->SetAreBrowserAcceleratorKeysEnabled(0);
        Com.Release(ref keys);
        var fills = Com.Query<ICoreWebView2Settings, ICoreWebView2Settings4>(settings, ICoreWebView2Settings4.IID);
        if (fills is not null)
        {
            _ = fills->SetIsPasswordAutosaveEnabled(0);
            _ = fills->SetIsGeneralAutofillEnabled(0);
        }
        Com.Release(ref fills);
        Com.Release(ref settings);
    }

    /// <summary>Hears an event for as long as the controller lives; what comes once the view, or this engine of its, is gone is dropped.</summary>
    private WebViewEvent On(Action<nint> raised)
    {
        var engine = (nint)_web;
        return new(args =>
        {
            if (!IsDisposed && !_platform.Failed && (nint)_web == engine) raised(args);
        });
    }

    private void AddEvents()
    {
        Add<INavigationStartingHandler>(OnNavigationStarting, (handler, token) => _web->AddNavigationStarting((void*)handler, (long*)token));
        Add<IContentLoadingHandler>(OnContentLoading, (handler, token) => _web->AddContentLoading((void*)handler, (long*)token));
        Add<ISourceChangedHandler>(_ => OnSourceChanged(), (handler, token) => _web->AddSourceChanged((void*)handler, (long*)token));
        Add<IHistoryChangedHandler>(_ => UpdateState(), (handler, token) => _web->AddHistoryChanged((void*)handler, (long*)token));
        Add<IDocumentTitleChangedHandler>(_ => UpdateState(), (handler, token) => _web->AddDocumentTitleChanged((void*)handler, (long*)token));
        Add<INavigationCompletedHandler>(OnNavigationCompleted, (handler, token) => _web->AddNavigationCompleted((void*)handler, (long*)token));
        Add<IPermissionRequestedHandler>(static args => Answer((ICoreWebView2PermissionRequestedEventArgs*)args),
            (handler, token) => _web->AddPermissionRequested((void*)handler, (long*)token));
        Add<IProcessFailedHandler>(OnProcessFailed, (handler, token) => _web->AddProcessFailed((void*)handler, (long*)token));
        Add<IWebMessageReceivedHandler>(OnWebMessage, (handler, token) => _web->AddWebMessageReceived((void*)handler, (long*)token));
        Add<INewWindowRequestedHandler>(OnNewWindowRequested, (handler, token) => _web->AddNewWindowRequested((void*)handler, (long*)token));
        Add<IMoveFocusRequestedHandler>(OnMoveFocusRequested, (handler, token) => _controller->AddMoveFocusRequested((void*)handler, (long*)token));
        Add<IFocusChangedHandler>(_ => OnFocusChanged(true), (handler, token) => _controller->AddGotFocus((void*)handler, (long*)token));
        Add<IFocusChangedHandler>(_ => OnFocusChanged(false), (handler, token) => _controller->AddLostFocus((void*)handler, (long*)token));
        Add<IAcceleratorKeyPressedHandler>(OnAcceleratorKey, (handler, token) => _controller->AddAcceleratorKeyPressed((void*)handler, (long*)token));
        // Without its downloads told, the engine would save them where it likes: those come with every runtime since 2021.
        var downloads = Com.Query<ICoreWebView2, ICoreWebView2_4>(_web, ICoreWebView2_4.IID);
        if (downloads is null) throw new InvalidOperationException("This WebView2 Runtime is too old to be used: it doesn't ask about downloads.");
        Add<IDownloadStartingHandler>(OnDownloadStarting, (handler, token) => downloads->AddDownloadStarting((void*)handler, (long*)token));
        Com.Release(ref downloads);
        // Another app is the handler's to open, asked of a page as it navigates; a frame in it opens none.
        var schemes = Com.Query<ICoreWebView2, ICoreWebView2_18>(_web, ICoreWebView2_18.IID);
        if (schemes is not null)
        {
            Add<ILaunchingExternalUriSchemeHandler>(static args => ((ICoreWebView2LaunchingExternalUriSchemeEventArgs*)args)->SetCancel(1),
                (handler, token) => schemes->AddLaunchingExternalUriScheme((void*)handler, (long*)token));
        }
        Com.Release(ref schemes);
    }

    // A page gets nothing of the user's: no camera, place, notifications or clipboard. Another download without the user's
    // press is the handler's to refuse, as each is.
    private static void Answer(ICoreWebView2PermissionRequestedEventArgs* request)
    {
        int kind;
        _ = request->GetPermissionKind(&kind);
        _ = request->SetState(kind == WebView2.PermissionForSeveralDownloads ? WebView2.PermissionAllow : WebView2.PermissionDeny);
    }

    private void Add<T>(Action<nint> raised, Func<nint, nint, int> add)
        where T : class
    {
        var handler = (nint)ComObjects.InterfaceOf<T>((T)(object)On(raised));
        try
        {
            // The controller takes its handlers with it: nothing removes them by their tokens.
            long token;
            Com.ThrowIfFailed(add(handler, (nint)(&token)), $"Adding {typeof(T).Name}");
        }
        finally
        {
            _ = ((IUnknown*)handler)->Release();
        }
    }

    /// <summary>
    /// Calls the DevTools protocol's <paramref name="method"/>; <paramref name="done"/> hears its result, or null where it
    /// failed (the page went, the process ended).
    /// </summary>
    internal void Call(string method, string parameters, Action<string?> done)
    {
        if (_web is null)
        {
            done(null);
            return;
        }
        var completion = ComObjects.InterfaceOf<IProtocolMethodCalledHandler>(new WebViewCompletion((result, json) =>
            done(result >= 0 && json != 0 ? new string((char*)json) : null)));
        fixed (char* name = method)
        fixed (char* json = parameters)
        {
            var result = _web->CallDevToolsProtocolMethod(name, json, completion);
            _ = ((IUnknown*)completion)->Release();
            if (result < 0) done(null);
        }
    }

    // ---- loading ------------------------------------------------------------------------------------------------

    /// <inheritdoc/>
    public void Load(Uri url)
    {
        WebBridge.Check(url);
        Check();
        _lastLoad = () => Load(url);
        Begin(url);
        WhenAttached(() => Go(url, () =>
        {
            fixed (char* text = url.AbsoluteUri) return _web->Navigate(text);
        }));
    }

    /// <inheritdoc/>
    public void LoadHtml(string html)
    {
        WebBridge.Check(html);
        Check();
        _lastLoad = () => LoadHtml(html);
        Begin(null);
        WhenAttached(() => Go(null, () =>
        {
            fixed (char* text = html) return _web->NavigateToString(text);
        }));
    }

    // One asked for while the engine starts counts as loading from now on.
    private void Begin(Uri? url)
    {
        _ownLoads.Add((url, false));
        _loading = true;
        _contentCame = false;
        // Told as WebKit tells it: once the call that asked returned.
        Dispatcher.Post(UpdateState);
    }

    private void Go(Uri? url, Func<int> navigate)
    {
        // Stopped before the engine was there: it never begins.
        if (_ownLoads.Find(load => load.Url == url) is { Stopped: true } stopped)
        {
            _ownLoads.Remove(stopped);
            return;
        }
        var result = navigate();
        if (result >= 0) return;
        _ownLoads.Clear();
        _loading = false;
        UpdateState();
        if (!IsDisposed) _handler.OnLoadFailed(url, $"The page couldn't be loaded: 0x{result:X8}.");
    }

    /// <inheritdoc/>
    public void GoBack()
    {
        Check();
        WhenAttached(() => _web->GoBack());
    }

    /// <inheritdoc/>
    public void GoForward()
    {
        Check();
        WhenAttached(() => _web->GoForward());
    }

    /// <inheritdoc/>
    public void Reload()
    {
        Check();
        // The browser process went, and its history: the last page the app asked for comes back.
        if (_controller is null && !_starting && _lastLoad is { } again) again();
        else WhenAttached(() => _web->Reload());
    }

    /// <inheritdoc/>
    public void Stop()
    {
        Check();
        for (var i = 0; i < _ownLoads.Count; i++) _ownLoads[i] = _ownLoads[i] with { Stopped = true };
        if (_controller is not null && !_starting) _ = _web->Stop();
        // One stopped before the engine began it ends without a word of it.
        _loading = false;
        Dispatcher.Post(UpdateState);
    }

    /// <inheritdoc/>
    public float Zoom
    {
        get => _zoom;
        set
        {
            WebBridge.CheckZoom(value);
            Check();
            if (_zoom == value) return;
            _zoom = value;
            if (_controller is not null) _ = _controller->SetZoomFactor(value);
        }
    }

    private void OnNavigationStarting(nint raised)
    {
        var args = (ICoreWebView2NavigationStartingEventArgs*)raised;
        char* taken = null;
        _ = args->GetUri(&taken);
        var text = WebView2.Take(taken);
        int users, redirected;
        ulong id;
        _ = args->GetIsUserInitiated(&users);
        _ = args->GetIsRedirected(&redirected);
        _ = args->GetNavigationId(&id);
        var kind = -1;
        var kinds = Com.Query<ICoreWebView2NavigationStartingEventArgs, ICoreWebView2NavigationStartingEventArgs3>(args, ICoreWebView2NavigationStartingEventArgs3.IID);
        if (kinds is not null) _ = kinds->GetNavigationKind(&kind);
        Com.Release(ref kinds);

        if (!MayGo(text, users != 0, redirected != 0, kind, id))
        {
            _ = args->SetCancel(1);
            return;
        }
        if (IsDisposed) return;
        _navigation = id;
        _loading = true;
        _contentCame = false;
        UpdateState();
    }

    private bool MayGo(string text, bool users, bool redirected, int kind, ulong id)
    {
        // The app's HTML goes by as a data: URL, which a page can't take itself to.
        var html = text.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase);
        var parsed = Uri.TryCreate(text, UriKind.Absolute, out var url);
        if (!redirected && kind != WebView2.NavigationBackOrForward && kind != WebView2.NavigationReload)
        {
            // One stopped may never come: the same loaded again goes first.
            var own = _ownLoads.FindIndex(load => !load.Stopped && IsOf(load.Url));
            if (own < 0) own = _ownLoads.FindIndex(load => IsOf(load.Url));
            if (own >= 0)
            {
                var stopped = _ownLoads[own].Stopped;
                _ownLoads.RemoveRange(0, own + 1);
                if (html) _htmlNavigation = id;
                if (stopped)
                {
                    _loading = false;
                    UpdateState();
                }
                return !stopped;
            }
        }
        // The page again, but not where its server sends it on to instead.
        if (kind == WebView2.NavigationReload && !redirected)
        {
            if (_showsHtml) _htmlNavigation = id;
            return true;
        }
        if (html && kind == WebView2.NavigationBackOrForward)
        {
            _htmlNavigation = id;
            return true;
        }
        if (!parsed || WebBridge.IsHtmlUrl(text)) return false;
        var web = url!.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp;
        return _handler.OnNavigating(new WebNavigation(url, users, redirected)) == WebNavigationDecision.Allow && web;

        bool IsOf(Uri? asked) => asked is null ? html : parsed && asked == url;
    }

    // The page's document is there now, before anything of it ran.
    private void OnContentLoading(nint raised)
    {
        ulong id;
        _ = ((ICoreWebView2ContentLoadingEventArgs*)raised)->GetNavigationId(&id);
        _committed = true;
        _contentCame = true;
        _showsHtml = id == _htmlNavigation;
        _document = _showsHtml ? null : ReadSource();
        _engineOrigin = null;
        _whenOriginKnown.Clear();
        CancelScripts();
        if (_origins.Length > 0) AskOrigin(++_documentNumber);
        UpdateState();
    }

    // Within the page (an anchor, history.pushState): the same page at another address, never of another origin.
    private void OnSourceChanged()
    {
        if (_document is { } document && ReadSource() is { } now && now != document && WebOrigins.Of(now) == WebOrigins.Of(document)) _document = now;
        UpdateState();
    }

    private Uri? ReadSource()
    {
        char* taken = null;
        _ = _web->GetSource(&taken);
        var text = WebView2.Take(taken);
        return !WebBridge.IsHtmlUrl(text) && Uri.TryCreate(text, UriKind.Absolute, out var url) ? url : null;
    }

    private void OnNavigationCompleted(nint raised)
    {
        var args = (ICoreWebView2NavigationCompletedEventArgs*)raised;
        int succeeded, status;
        ulong id;
        _ = args->GetIsSuccess(&succeeded);
        _ = args->GetWebErrorStatus(&status);
        _ = args->GetNavigationId(&id);
        // One refused as it started, or that another took the place of: that one tells of itself.
        if (id != _navigation) return;
        _loading = false;
        UpdateState();
        if (IsDisposed) return;
        if (succeeded != 0) _handler.OnLoaded();
        // Stopped, or a download now.
        else if (status is not (WebView2.ErrorOperationCanceled or WebView2.ErrorConnectionAborted)) _handler.OnLoadFailed(ReadSource(), Describe(status));
    }

    private void UpdateState()
    {
        if (IsDisposed || _platform.Failed) return;
        int back = 0, forward = 0;
        char* title = null;
        if (_web is not null)
        {
            _ = _web->GetCanGoBack(&back);
            _ = _web->GetCanGoForward(&forward);
            if (_committed) _ = _web->GetDocumentTitle(&title);
        }
        // The engine titles a page that names none by its address, and the app's HTML as about:blank.
        var name = WebView2.Take(title);
        if (_showsHtml && (WebBridge.IsHtmlUrl(name) || name.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase))) name = "";
        // It estimates no progress: none while it loads, half once the page is coming in.
        var progress = _loading ? _contentCame ? 0.5 : 0 : _committed ? 1 : 0;
        var state = new WebViewState(_document, name, _loading, progress, back != 0, forward != 0);
        if (state == _told) return;
        _told = state;
        _handler.OnStateChanged(state);
    }

    private void OnNewWindowRequested(nint raised)
    {
        var args = (ICoreWebView2NewWindowRequestedEventArgs*)raised;
        _ = args->SetHandled(1);
        char* taken = null;
        int users;
        _ = args->GetUri(&taken);
        _ = args->GetIsUserInitiated(&users);
        if (Uri.TryCreate(WebView2.Take(taken), UriKind.Absolute, out var url)) _handler.OnNewWindow(new WebNavigation(url, users != 0, false));
    }

    private void OnProcessFailed(nint raised)
    {
        int kind;
        _ = ((ICoreWebView2ProcessFailedEventArgs*)raised)->GetProcessFailedKind(&kind);
        if (kind is not (WebView2.BrowserProcessExited or WebView2.RenderProcessExited)) return;
        _loading = false;
        CancelScripts();
        if (kind == WebView2.BrowserProcessExited)
        {
            _owner.ForgetEnvironment();
            LeaveEngine();
        }
        UpdateState();
        if (!IsDisposed) _handler.OnProcessFailed("The page stopped working: its process ended.");
    }

    // ---- scripts and messages ------------------------------------------------------------------------------------

    /// <inheritdoc/>
    /// <remarks>The DevTools protocol's <c>Runtime.evaluate</c> among the page's own objects, the result written as JSON there.</remarks>
    public Task<string?> RunScriptAsync(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        Check();
        var source = new TaskCompletionSource<string?>();
        _running.Add(source);
        var body = $"(async () => {{ {WebBridge.ResultScript(script)} }})()";
        WhenAttached(() => Call("Runtime.evaluate", $"{{\"expression\":{WebBridge.Quote(body)},\"awaitPromise\":true,\"returnByValue\":true}}", json => EndScript(source, json)));
        return source.Task;
    }

    private void EndScript(TaskCompletionSource<string?> source, string? json)
    {
        // One the page left behind was cancelled when another came.
        if (!_running.Remove(source)) return;
        if (json is null)
        {
            Dispatcher.Post(() => source.TrySetCanceled());
            return;
        }
        try
        {
            var result = WebBridge.ReadResult(DevToolsAnswers.ReadScript(json));
            Dispatcher.Post(() => source.TrySetResult(result));
        }
        catch (WebScriptException ex)
        {
            Dispatcher.Post(() => source.TrySetException(ex));
        }
    }

    private void CancelScripts()
    {
        var left = _running.ToArray();
        _running.Clear();
        foreach (var script in left) Dispatcher.Post(() => script.TrySetCanceled());
    }

    /// <inheritdoc/>
    public void PostMessage(string json)
    {
        WebBridge.CheckMessage(json);
        Check();
        if (_controller is null || !_committed) return;
        WhenOriginKnown(() =>
        {
            if (WebBridge.MessageScript(_origins, json, _document?.AbsoluteUri, _engineOrigin, _showsHtml) is not { } script) return;
            Call("Runtime.evaluate", $"{{\"expression\":{WebBridge.Quote(script)}}}", static _ => { });
        });
    }

    // Runs with the origin of the page shown known, or not at all if another page comes first.
    private void WhenOriginKnown(Action action)
    {
        if (_engineOrigin is not null) action();
        else if (_origins.Length > 0) _whenOriginKnown.Add(action);
    }

    private void AskOrigin(int document) => Call("Page.getFrameTree", "{}", json =>
    {
        if (IsDisposed || document != _documentNumber) return;
        // Unknown, the page and the app don't talk.
        _engineOrigin = DevToolsAnswers.ReadOrigin(json);
        if (_engineOrigin is null) return;
        var waiting = _whenOriginKnown.ToArray();
        _whenOriginKnown.Clear();
        foreach (var action in waiting)
        {
            if (IsDisposed || document != _documentNumber) return;
            action();
        }
    });

    private void OnWebMessage(nint raised)
    {
        var args = (ICoreWebView2WebMessageReceivedEventArgs*)raised;
        char* taken = null;
        // The bridge sends strings; what isn't one is the page's own doing.
        if (args->TryGetString(&taken) < 0) return;
        var message = WebView2.Take(taken);
        char* from = null;
        _ = args->GetSource(&from);
        var sender = WebView2.Take(from);
        if (message.Length > WebBridge.MaxMessageLength) return;
        WhenOriginKnown(() =>
        {
            if (WebBridge.AllowedSender(_origins, sender, _engineOrigin, _showsHtml) is not { } origin) return;
            if (WebBridge.ReadMessage(message) is { } json) _handler.OnMessage(json, origin);
        });
    }

    // ---- what the store keeps ---------------------------------------------------------------------------------------

    /// <inheritdoc/>
    public Task ClearDataAsync()
    {
        Check();
        var source = new TaskCompletionSource();
        WhenAttached(() =>
        {
            var data = Profile<ICoreWebView2Profile2>(ICoreWebView2Profile2.IID);
            if (data is null)
            {
                source.TrySetException(new InvalidOperationException("This WebView2 Runtime can't clear what pages kept: it needs an update."));
                return;
            }
            var cleared = ComObjects.InterfaceOf<IBrowsingDataClearedHandler>(new WebViewDataCleared(result => Dispatcher.Post(() =>
            {
                if (result < 0) source.TrySetException(new InvalidOperationException($"What pages kept couldn't be cleared: 0x{result:X8}."));
                else source.TrySetResult();
            })));
            var asked = data->ClearBrowsingDataAll(cleared);
            _ = ((IUnknown*)cleared)->Release();
            Com.Release(ref data);
            if (asked < 0) source.TrySetException(new InvalidOperationException($"What pages kept couldn't be cleared: 0x{asked:X8}."));
        });
        return source.Task;
    }

    // ---- the end ------------------------------------------------------------------------------------------------------

    public void Dispose()
    {
        if (IsDisposed) return;
        Dispatcher.VerifyAccess();
        TakeOut();
        IsDisposed = true;
        _whenAttached.Clear();
        _whenOriginKnown.Clear();
        CancelScripts();
        // It may be let go of from inside one of its own calls, which the engine finishes with it.
        Dispatcher.Post(End);
    }

    /// <summary>Closes the engine's page and the window it is in.</summary>
    internal void End()
    {
        TakeOut();
        IsDisposed = true;
        _owner.Remove(this);
        DeletePrivateProfile();
        ReleaseEngine();
        _privateProfile?.Dispose();
        if (_host.Handle != 0) _ = DestroyWindow(_host.Handle);
    }

    // With the folder the engine makes for it, as its process ends.
    private void DeletePrivateProfile()
    {
        if (_privateProfile is null || _web is null) return;
        var profile = Profile<ICoreWebView2Profile8>(ICoreWebView2Profile8.IID);
        if (profile is not null) _ = profile->Delete();
        Com.Release(ref profile);
    }

    /// <summary>The profile the page's data is in, as the interface <typeparamref name="T"/>; null in a runtime without it.</summary>
    private T* Profile<T>(Guid iid)
        where T : unmanaged
    {
        var pages = Com.Query<ICoreWebView2, ICoreWebView2_13>(_web, ICoreWebView2_13.IID);
        IUnknown* profile = null;
        if (pages is not null) _ = pages->GetProfile(&profile);
        Com.Release(ref pages);
        var result = profile is null ? null : Com.Query<IUnknown, T>(profile, iid);
        Com.Release(ref profile);
        return result;
    }

    /// <summary>
    /// The browser process ended, and the controller with it: from now on there is none, so that the page loaded again,
    /// by the app as it is told or right after, has a new one made. Asked of the old one, it would never come. The old
    /// one is let go of once this call of it returned.
    /// </summary>
    private void LeaveEngine()
    {
        var (controller, web, downloads) = ((nint)_controller, (nint)_web, _downloads.ToArray());
        _controller = null;
        _web = null;
        _downloads.Clear();
        _ownLoads.Clear();
        if (_starting)
        {
            // It ended before it was ready for what was asked of it.
            _starting = false;
            _whenAttached.Clear();
        }
        ForgetPage();
        _releaseEnded += () => Release((ICoreWebView2Controller*)controller, (ICoreWebView2*)web, downloads);
        Dispatcher.Post(ReleaseEnded);
    }

    private void ReleaseEnded()
    {
        var release = _releaseEnded;
        _releaseEnded = null;
        release?.Invoke();
    }

    private void ReleaseEngine()
    {
        ReleaseEnded();
        var (controller, web, downloads) = ((nint)_controller, (nint)_web, _downloads.ToArray());
        _controller = null;
        _web = null;
        Release((ICoreWebView2Controller*)controller, (ICoreWebView2*)web, downloads);
        ForgetPage();
        UpdateState();
    }

    private void Release(ICoreWebView2Controller* controller, ICoreWebView2* web, Download[] downloads)
    {
        foreach (var download in downloads) Forget(download, cancel: true);
        if (controller is not null) _ = controller->Close();
        Com.Release(ref web);
        Com.Release(ref controller);
    }

    private void ForgetPage()
    {
        _committed = false;
        _showsHtml = false;
        _document = null;
        _pageFocused = false;
        _whenOriginKnown.Clear();
    }

    private static string Describe(int status) => status switch
    {
        1 => "The server's certificate is for another site.",
        2 => "The server's certificate has expired.",
        3 => "The certificate this computer showed the server isn't right.",
        4 => "The server's certificate was revoked.",
        5 => "The server's certificate can't be trusted.",
        6 => "The server can't be reached.",
        7 => "The server took too long to answer.",
        8 => "The server's answer isn't a web page's.",
        10 => "The server broke the connection off.",
        11 => "The computer isn't connected to the internet.",
        12 => "The server can't be connected to.",
        13 => "The server can't be found.",
        15 => "The server sent the page on without end.",
        17 => "The server asks for a name and a password.",
        18 => "The proxy asks for a name and a password.",
        _ => "The page couldn't be loaded.",
    };
}
