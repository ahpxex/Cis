using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// A web page (<see cref="IWebView"/>) in a <c>WKWebView</c>, inside a clipping view of the framework's own among the
/// subviews of the window's content view: AppKit draws it over what the window draws.
/// </summary>
/// <remarks>
/// <para>
/// WebKit tells and asks on the main thread, through one delegate object (<see cref="MacWebViewClasses.Delegate"/>), and
/// runs the page in processes of its own. The view's state is read whenever a property observed changes and told when it
/// differs.
/// </para>
/// <para>
/// Which page is shown is taken from what WebKit committed (<c>didCommitNavigation:</c>), never from the view's
/// <c>URL</c> while another loads: that one is the page coming, whose origin the page still showing doesn't have.
/// </para>
/// <para>
/// A page is asked for by its own code all the time; the user is behind it when they pressed or typed in it in the last
/// seconds (<see cref="UserInput"/>), as a browser judges it before letting a page open a window.
/// </para>
/// </remarks>
internal sealed unsafe partial class MacWebView : IWebView
{
    /// <summary>What the page posts on: <c>window.webkit.messageHandlers.cis</c>.</summary>
    internal const string MessageHandler = "cis";

    // How long what the page does counts as the user's doing after they pressed or typed in it, as browsers have it.
    private static readonly TimeSpan s_userInputLasts = TimeSpan.FromSeconds(5);

    private static readonly string[] s_observed = ["URL", "title", "loading", "estimatedProgress", "canGoBack", "canGoForward"];

    private readonly MacPlatform _platform;
    private readonly IReadOnlyList<string> _origins;
    private readonly IWebViewHandler _handler;
    private readonly List<PendingScript> _running = [];
    private readonly List<Download> _downloads = [];
    private nint _web;
    private nint _clip;
    private nint _delegate;
    private MacView? _view;
    private bool _shown;
    private bool _everShown;
    // Where the two views are: the clipping one in the content view, the web view in it.
    private Rect _clipFrame;
    private Rect _webFrame;
    private float _zoom = 1;
    private WebViewState _told = new(null, "", false, 0, false, false);

    // The page shown: its address (null before the first, and for the app's HTML), and whether it is the app's HTML.
    private Uri? _document;
    private bool _showsHtml;

    // What the app asked to load, in order, until WebKit asks about it: not the page's doing. One stopped before then
    // is refused when it asks: stopping what hasn't begun does nothing.
    private readonly List<(Uri Url, bool Stopped)> _ownLoads = [];

    // The navigation of the app's HTML (retained), known again when it is committed.
    private nint _htmlNavigation;

    // A navigation started and hasn't shown its page yet, and whether the user was behind it.
    private bool _provisional;
    private bool _navigationIsUsers;
    private long? _userInput;

    public MacWebView(MacPlatform platform, WebViewOptions options, IWebViewHandler handler)
    {
        _platform = platform;
        _origins = [.. options.MessageOrigins];
        _handler = handler;
        Frameworks.EnsureWebKitLoaded();
        using var pool = AutoreleasePool.Push();
        // Laid out as in a window of a usual size until it shows.
        var frame = new Rect(0, 0, 800, 600);
        var configuration = Msg.Send(ObjCRuntime.GetClass("WKWebViewConfiguration"), Sel.Get("new"));
        try
        {
            Msg.SendVoid(configuration, Sel.Get("setWebsiteDataStore:"),
                Msg.Send(ObjCRuntime.GetClass("WKWebsiteDataStore"), Sel.Get(options.KeepsData ? "defaultDataStore" : "nonPersistentDataStore")));
            // As in Safari: no page plays a sound until the user did something in it, nor opens a window.
            Msg.SendVoid(configuration, Sel.Get("setMediaTypesRequiringUserActionForPlayback:"), AudioNeedsUserAction);
            Msg.SendVoid(Msg.Send(configuration, Sel.Get("preferences")), Sel.Get("setJavaScriptCanOpenWindowsAutomatically:"), false);
            _delegate = MacWebViewClasses.Delegate.CreateInstance(this);
            if (_origins.Count > 0)
            {
                var content = Msg.Send(configuration, Sel.Get("userContentController"));
                Msg.SendVoid(content, Sel.Get("addScriptMessageHandler:name:"), _delegate, NSString.Create(MessageHandler));
                var source = NSString.Create(WebBridge.StartScript(_origins, $"window.webkit.messageHandlers.{MessageHandler}.postMessage(s)"));
                var script = Msg.Send(Msg.Send(ObjCRuntime.GetClass("WKUserScript"), Sel.Get("alloc")),
                    Sel.Get("initWithSource:injectionTime:forMainFrameOnly:"), source, InjectAtDocumentStart, true);
                Msg.SendVoid(content, Sel.Get("addUserScript:"), script);
                ObjCRuntime.objc_release(script);
            }
            _web = Msg.Send(Msg.Send(MacWebViewClasses.View.Handle, Sel.Get("alloc")), Sel.Get("initWithFrame:configuration:"), ToCG(frame), configuration);
            MacWebViewClasses.View.SetPeer(_web, this);
        }
        finally
        {
            ObjCRuntime.objc_release(configuration);
        }
        _webFrame = frame;
        if (options.UserAgent is { } agent) Msg.SendVoid(_web, Sel.Get("setCustomUserAgent:"), NSString.Create(agent));
        if (options.AllowsDeveloperTools && Msg.SendBool(_web, Sel.Get("respondsToSelector:"), Sel.Get("setInspectable:")))
            Msg.SendVoid(_web, Sel.Get("setInspectable:"), true);
        Msg.SendVoid(_web, Sel.Get("setNavigationDelegate:"), _delegate);
        Msg.SendVoid(_web, Sel.Get("setUIDelegate:"), _delegate);
        foreach (var key in s_observed) Msg.SendVoid(_web, Sel.Get("addObserver:forKeyPath:options:context:"), _delegate, NSString.Create(key), 0, 0);

        _clip = Msg.Send(Msg.Send(MacWebViewClasses.Clip.Handle, Sel.Get("alloc")), Sel.Get("initWithFrame:"), ToCG(frame));
        _clipFrame = frame;
        Msg.SendVoid(_clip, Sel.Get("setWantsLayer:"), true);
        Msg.SendVoid(_clip, Sel.Get("setClipsToBounds:"), true);
        Msg.SendVoid(_clip, Sel.Get("addSubview:"), _web);
    }

    // WKWebViewConfiguration.h: WKAudiovisualMediaTypeAudio. WKUserScript.h: WKUserScriptInjectionTimeAtDocumentStart.
    private const nint AudioNeedsUserAction = 1;
    private const nint InjectAtDocumentStart = 0;

    internal bool IsDisposed => _web == 0;

    internal bool PlatformFailed => _platform.Failed;

    /// <summary>The <c>WKWebView</c>; 0 once disposed.</summary>
    internal nint NativeView => _web;

    /// <summary>The view it shows in or last showed in; null in none.</summary>
    internal MacView? Owner => _view;

    internal bool IsShown => _shown;

    // ---- loading ------------------------------------------------------------------------------------------------

    /// <inheritdoc/>
    public void Load(Uri url)
    {
        WebBridge.Check(url);
        Check();
        using var pool = AutoreleasePool.Push();
        var nsUrl = Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("URLWithString:"), NSString.Create(url.AbsoluteUri));
        if (nsUrl == 0) throw new ArgumentException($"'{url}' isn't a URL the system reads.", nameof(url));
        _ownLoads.Add((url, false));
        Msg.SendVoid(_web, Sel.Get("loadRequest:"), Msg.Send(ObjCRuntime.GetClass("NSURLRequest"), Sel.Get("requestWithURL:"), nsUrl));
    }

    /// <inheritdoc/>
    public void LoadHtml(string html)
    {
        WebBridge.Check(html);
        Check();
        using var pool = AutoreleasePool.Push();
        _ownLoads.Add((s_blank, false));
        // No base URL: the page is at about:blank, of no origin.
        SetHtmlNavigation(Msg.Send(_web, Sel.Get("loadHTMLString:baseURL:"), NSString.Create(html), 0));
    }

    private static readonly Uri s_blank = new("about:blank");

    private void SetHtmlNavigation(nint navigation)
    {
        var last = _htmlNavigation;
        _htmlNavigation = navigation == 0 ? 0 : ObjCRuntime.objc_retain(navigation);
        if (last != 0) ObjCRuntime.objc_release(last);
    }

    /// <inheritdoc/>
    public void GoBack() => Send("goBack");

    /// <inheritdoc/>
    public void GoForward() => Send("goForward");

    /// <inheritdoc/>
    public void Reload() => Send("reload");

    /// <inheritdoc/>
    public void Stop()
    {
        for (var i = 0; i < _ownLoads.Count; i++) _ownLoads[i] = _ownLoads[i] with { Stopped = true };
        Send("stopLoading");
    }

    private void Send(string selector)
    {
        Check();
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(_web, Sel.Get(selector));
    }

    /// <inheritdoc/>
    /// <remarks>WebKit's <c>pageZoom</c>: the page lays out again, as with a browser's Zoom In.</remarks>
    public float Zoom
    {
        get => _zoom;
        set
        {
            WebBridge.CheckZoom(value);
            Check();
            if (_zoom == value) return;
            _zoom = value;
            Msg.SendVoid(_web, Sel.Get("setPageZoom:"), (double)value);
        }
    }

    // ---- scripts and messages ------------------------------------------------------------------------------------

    /// <inheritdoc/>
    /// <remarks><c>callAsyncJavaScript:</c> among the page's own objects, the result written as JSON there.</remarks>
    public Task<string?> RunScriptAsync(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        Check();
        using var pool = AutoreleasePool.Push();
        var pending = new PendingScript(this);
        _running.Add(pending);
        // On lines of its own, so a comment it ends in ends too.
        var body = NSString.Create($"const cisResult = await (async () => {{\n{script}\n}})(); return cisResult === undefined ? null : JSON.stringify(cisResult);");
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, nint, void>)&MacWebViewClasses.ScriptEnded, pending);
        try
        {
            Msg.SendVoid(_web, Sel.Get("callAsyncJavaScript:arguments:inFrame:inContentWorld:completionHandler:"), body, 0, 0,
                Msg.Send(ObjCRuntime.GetClass("WKContentWorld"), Sel.Get("pageWorld")), block);
        }
        finally
        {
            EscapingBlock.Release(block);
        }
        return pending.Task;
    }

    internal void EndScript(PendingScript script, nint result, nint error)
    {
        // One the page left behind was cancelled when another came.
        if (!_running.Remove(script)) return;
        if (error == 0)
        {
            script.Complete(IsString(result) ? NSString.ToManaged(result) : null);
            return;
        }
        // WKError.h: the page's process ended, or the view was let go: the page is gone, and the script with it.
        if (IsError(error, "WKErrorDomain", 2, 3)) script.Cancel();
        else script.Fail(new WebScriptException(ScriptError(error)));
    }

    // What the script threw, which WebKit gives beside its own "A JavaScript exception occurred".
    private static string ScriptError(nint error)
    {
        var message = Msg.Send(Msg.Send(error, Sel.Get("userInfo")), Sel.Get("objectForKey:"), NSString.Create("WKJavaScriptExceptionMessage"));
        return IsString(message) ? NSString.ToManaged(message) : Describe(error);
    }

    private void CancelScripts()
    {
        var left = _running.ToArray();
        _running.Clear();
        foreach (var script in left) script.Cancel();
    }

    /// <inheritdoc/>
    public void PostMessage(string json)
    {
        WebBridge.CheckMessage(json);
        Check();
        if (WebBridge.MessageScript(_origins, json, _document?.AbsoluteUri, null, _showsHtml) is not { } script) return;
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(_web, Sel.Get("evaluateJavaScript:completionHandler:"), NSString.Create(script), 0);
    }

    /// <summary>
    /// The page posted something on the channel (<c>userContentController:didReceiveScriptMessage:</c>): a message if it
    /// is JSON, from the page itself rather than a frame in it, of an origin that may, as WebKit tells them.
    /// </summary>
    internal void OnScriptMessage(nint message)
    {
        var frame = Msg.Send(message, Sel.Get("frameInfo"));
        if (!Msg.SendBool(frame, Sel.Get("isMainFrame"))) return;
        var url = UrlOf(Msg.Send(frame, Sel.Get("request")));
        if (WebBridge.AllowedSender(_origins, url, OriginOf(Msg.Send(frame, Sel.Get("securityOrigin"))), _showsHtml) is not { } origin) return;
        var body = Msg.Send(message, Sel.Get("body"));
        if (!IsString(body) || Msg.Send(body, Sel.Get("length")) > WebBridge.MaxMessageLength) return;
        var json = NSString.ToManaged(body);
        if (WebBridge.IsMessage(json)) _handler.OnMessage(json, origin);
    }

    /// <summary>A <c>WKSecurityOrigin</c> as a browser writes it; empty for a page of none.</summary>
    internal static string OriginOf(nint origin)
    {
        if (origin == 0) return "";
        return OriginOf(NSString.ToManaged(Msg.Send(origin, Sel.Get("protocol"))), NSString.ToManaged(Msg.Send(origin, Sel.Get("host"))),
            Msg.Send(origin, Sel.Get("port")));
    }

    internal static string OriginOf(string scheme, string host, nint port)
    {
        if (host.Length == 0) return "";
        // An IPv6 address goes in brackets, which WebKit may leave off.
        if (host.Contains(':', StringComparison.Ordinal) && host[0] != '[') host = $"[{host}]";
        return port == 0 ? $"{scheme}://{host}" : $"{scheme}://{host}:{port}";
    }

    // ---- where it shows --------------------------------------------------------------------------------------------

    /// <inheritdoc/>
    public void Show(IPlatformView view, Rect bounds, Rect clip)
    {
        ArgumentNullException.ThrowIfNull(view);
        Check();
        if (view is not MacView { IsClosed: false } owner) throw new ArgumentException("A web view shows in an open view of its own platform.", nameof(view));
        var seen = bounds.Intersect(clip);
        if (seen.IsEmpty) throw new ArgumentException("A web view shown shows something: hide one wholly clipped.", nameof(clip));
        using var pool = AutoreleasePool.Push();
        if (_view != owner)
        {
            TakeOut();
            _view = owner;
            owner.AddWebView(this);
        }
        // The content view is flipped, and so is the clipping one: both count from the top, as the bounds do.
        var webFrame = new Rect(bounds.X - seen.X, bounds.Y - seen.Y, bounds.Width, bounds.Height);
        if (seen != _clipFrame) Msg.SendVoid(_clip, Sel.Get("setFrame:"), ToCG(_clipFrame = seen));
        if (webFrame != _webFrame) Msg.SendVoid(_web, Sel.Get("setFrame:"), ToCG(_webFrame = webFrame));
        if (_shown) return;
        _shown = _everShown = true;
        Msg.SendVoid(_clip, Sel.Get("setHidden:"), false);
        if (Msg.Send(_clip, Sel.Get("superview")) == 0) Msg.SendVoid(owner.ContentView, Sel.Get("addSubview:"), _clip);
    }

    /// <inheritdoc/>
    public void Hide()
    {
        Check();
        if (!_shown) return;
        Unfocus();
        _shown = false;
        Msg.SendVoid(_clip, Sel.Get("setHidden:"), true);
    }

    /// <summary>The view it is in closes, or it goes to another: out of it, its page as it was.</summary>
    internal void TakeOut()
    {
        if (_view is not { } view) return;
        if (view.IsClosed) _shown = false;
        else Hide();
        _view = null;
        view.RemoveWebView(this);
        Msg.SendVoid(_clip, Sel.Get("removeFromSuperview"));
    }

    /// <summary>Whether <paramref name="position"/>, in its view, is over what shows of the page.</summary>
    internal bool Covers(Point position) => _shown && _clipFrame.Contains(position);

    private static CGRect ToCG(Rect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    /// <inheritdoc/>
    /// <remarks><c>takeSnapshotWithConfiguration:</c>, which WebKit draws from the page whether or not it is on the screen.</remarks>
    public Task<Bitmap> CaptureAsync()
    {
        Check();
        if (!_everShown) return Task.FromException<Bitmap>(new InvalidOperationException("The page hasn't shown yet."));
        using var pool = AutoreleasePool.Push();
        var pending = new Pending<Bitmap>(_platform.Dispatcher);
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, nint, void>)&MacWebViewClasses.SnapshotTaken, pending);
        try
        {
            Msg.SendVoid(_web, Sel.Get("takeSnapshotWithConfiguration:completionHandler:"), 0, block);
        }
        finally
        {
            EscapingBlock.Release(block);
        }
        return pending.Task;
    }

    /// <summary>The picture in an <c>NSImage</c> of a snapshot, at its own pixels.</summary>
    internal static Bitmap PictureOf(nint image)
    {
        var picture = image == 0 ? 0 : Msg.Send(image, Sel.Get("CGImageForProposedRect:context:hints:"), 0, 0, 0);
        return picture == 0 ? throw new InvalidOperationException("WebKit gave no picture of the page.") : MacScreenCapture.BitmapOf(picture);
    }

    // ---- the keyboard and the pointer --------------------------------------------------------------------------------

    /// <summary>Whether its window's keys go to the page.</summary>
    internal bool HasKeyboard
    {
        get
        {
            if (_view is not { IsClosed: false } view) return false;
            var responder = Msg.Send(view.Window, Sel.Get("firstResponder"));
            return responder != 0 && (responder == _web ||
                (Msg.SendBool(responder, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSView")) && Msg.SendBool(responder, Sel.Get("isDescendantOf:"), _web)));
        }
    }

    /// <inheritdoc/>
    public void Focus(WebFocus at)
    {
        Check();
        if (!_shown || _view is not { } view) return;
        if (at == WebFocus.Current && HasKeyboard) return;
        view.GiveKeyboard(_web, at);
    }

    /// <inheritdoc/>
    public void Unfocus()
    {
        Check();
        if (_view is { IsClosed: false } view && HasKeyboard) view.GiveKeyboard(view.ContentView, WebFocus.Current);
    }

    /// <summary>The user pressed in the page (<paramref name="pressed"/>), which has the keyboard now, or typed in it.</summary>
    internal void UserInput(bool pressed)
    {
        _userInput = _platform.Dispatcher.Time.GetTimestamp();
        if (pressed) _handler.OnFocused();
    }

    /// <summary>Tab went past the page's last stop, or Shift+Tab before its first.</summary>
    internal void FocusLeaving(bool forward) => _handler.OnFocusLeaving(forward);

    // ---- what the store keeps ---------------------------------------------------------------------------------------

    /// <inheritdoc/>
    public Task ClearDataAsync()
    {
        Check();
        using var pool = AutoreleasePool.Push();
        var store = Msg.Send(Msg.Send(_web, Sel.Get("configuration")), Sel.Get("websiteDataStore"));
        var pending = new Pending<bool>(_platform.Dispatcher);
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, void>)&MacWebViewClasses.DataCleared, pending);
        try
        {
            Msg.SendVoid(store, Sel.Get("removeDataOfTypes:modifiedSince:completionHandler:"),
                Msg.Send(ObjCRuntime.GetClass("WKWebsiteDataStore"), Sel.Get("allWebsiteDataTypes")),
                Msg.Send(ObjCRuntime.GetClass("NSDate"), Sel.Get("distantPast")), block);
        }
        finally
        {
            EscapingBlock.Release(block);
        }
        return pending.Task;
    }

    // ---- navigation (WKNavigationDelegate) ---------------------------------------------------------------------------

    // WKNavigationDelegate.h: WKNavigationActionPolicy, and WKNavigationResponsePolicy alike.
    internal const nint PolicyCancel = 0;
    private const nint PolicyAllow = 1;
    private const nint PolicyDownload = 2;

    // WKNavigationAction.h: WKNavigationType.
    private const nint LinkActivated = 0;
    private const nint FormSubmitted = 1;
    private const nint BackForward = 2;
    private const nint Reloaded = 3;
    private const nint FormResubmitted = 4;

    /// <summary>Whether the page may go where <paramref name="action"/> takes it, as a <c>WKNavigationActionPolicy</c>.</summary>
    internal nint DecideNavigation(nint action)
    {
        var download = Msg.SendBool(action, Sel.Get("shouldPerformDownload"));
        var target = Msg.Send(action, Sel.Get("targetFrame"));
        // One for a new window is asked about when WebKit asks for the window.
        if (target == 0) return download ? PolicyDownload : PolicyAllow;
        var text = UrlOf(Msg.Send(action, Sel.Get("request")));
        var parsed = Uri.TryCreate(text, UriKind.Absolute, out var url);
        if (!Msg.SendBool(target, Sel.Get("isMainFrame")))
        {
            // The frames in a page aren't asked about; they read no files either.
            return parsed && url!.IsFile ? PolicyCancel : download ? PolicyDownload : PolicyAllow;
        }
        if (!parsed) return PolicyCancel;
        var own = _ownLoads.FindIndex(load => load.Url == url);
        if (own >= 0)
        {
            var stopped = _ownLoads[own].Stopped;
            _ownLoads.RemoveRange(0, own + 1);
            return stopped ? PolicyCancel : PolicyAllow;
        }
        var type = Msg.Send(action, Sel.Get("navigationType"));
        // The page again, but not where its server sends it on to instead.
        if (type == Reloaded && (!_provisional || IsShownPage(url!) || (_showsHtml && WebBridge.IsHtmlUrl(text)))) return PolicyAllow;
        // To another part of the page shown: it doesn't go anywhere. Otherwise back to a page of the app's HTML, which
        // WebKit kept; no page takes itself to an empty one, whose origin would be its own.
        if (WebBridge.IsHtmlUrl(text)) return type == BackForward || (_showsHtml && text!.Contains('#')) ? PolicyAllow : PolicyCancel;
        if (url!.Fragment.Length > 0 && IsShownPage(url)) return PolicyAllow;
        var web = url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp;

        // Asked again about each address a server sends it on to.
        var redirect = _provisional && type is not (LinkActivated or FormSubmitted or BackForward or FormResubmitted);
        var users = redirect ? _navigationIsUsers : IsUsers(type);
        var decision = _handler.OnNavigating(new WebNavigation(url, users, redirect));
        if (IsDisposed) return PolicyCancel;
        if (decision != WebNavigationDecision.Allow || !web)
        {
            // One press, one app opened.
            _userInput = null;
            return PolicyCancel;
        }
        _navigationIsUsers = users;
        return download ? PolicyDownload : PolicyAllow;
    }

    private bool IsShownPage(Uri url) =>
        _document is { } document && Uri.Compare(url, document, UriComponents.HttpRequestUrl, UriFormat.UriEscaped, StringComparison.Ordinal) == 0;

    /// <summary>
    /// Whether the user is behind what the page does now: they pressed or typed in it just before. What assistive
    /// technology presses comes through WebKit's own processes, unseen here: where it runs, a link followed is the user's.
    /// </summary>
    private bool IsUsers(nint type)
    {
        if (_userInput is { } at && _platform.Dispatcher.Time.GetElapsedTime(at) <= s_userInputLasts) return true;
        if (type is not (LinkActivated or FormSubmitted or FormResubmitted)) return false;
        var workspace = Msg.Send(ObjCRuntime.GetClass("NSWorkspace"), Sel.Get("sharedWorkspace"));
        return Msg.SendBool(workspace, Sel.Get("isVoiceOverEnabled")) || Msg.SendBool(workspace, Sel.Get("isSwitchControlEnabled"));
    }

    /// <summary>What becomes of a response: a page or a picture shows, what WebKit can't show or the server attached is a download.</summary>
    internal static nint DecideResponse(nint navigationResponse)
    {
        if (!Msg.SendBool(navigationResponse, Sel.Get("canShowMIMEType"))) return PolicyDownload;
        var response = Msg.Send(navigationResponse, Sel.Get("response"));
        if (!Msg.SendBool(response, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSHTTPURLResponse"))) return PolicyAllow;
        var disposition = Msg.Send(response, Sel.Get("valueForHTTPHeaderField:"), NSString.Create("Content-Disposition"));
        return disposition != 0 && NSString.ToManaged(disposition).TrimStart().StartsWith("attachment", StringComparison.OrdinalIgnoreCase) ? PolicyDownload : PolicyAllow;
    }

    /// <summary>The page wants a new window (<c>webView:createWebViewWithConfiguration:…</c>): none opens.</summary>
    internal void OnNewWindow(nint action)
    {
        if (!Uri.TryCreate(UrlOf(Msg.Send(action, Sel.Get("request"))), UriKind.Absolute, out var url)) return;
        var users = IsUsers(Msg.Send(action, Sel.Get("navigationType")));
        _userInput = null;
        _handler.OnNewWindow(new WebNavigation(url, users, false));
    }

    internal void OnStarted()
    {
        _provisional = true;
        UpdateState();
    }

    internal void OnCommitted(nint navigation)
    {
        _provisional = false;
        _showsHtml = navigation != 0 && navigation == _htmlNavigation;
        // Another's page may show while the app's HTML is still to come.
        if (_showsHtml) SetHtmlNavigation(0);
        _document = ReadUrl();
        CancelScripts();
        UpdateState();
    }

    internal void OnFinished()
    {
        UpdateState();
        if (!IsDisposed) _handler.OnLoaded();
    }

    internal void OnFailed(nint error)
    {
        _provisional = false;
        UpdateState();
        // NSURLErrorCancelled: stopped, or another took its place. WebKitErrorFrameLoadInterruptedByPolicyChange (102):
        // refused, or a download now.
        if (IsDisposed || IsError(error, "NSURLErrorDomain", -999) || IsError(error, "WebKitErrorDomain", 102)) return;
        var failing = Msg.Send(Msg.Send(error, Sel.Get("userInfo")), Sel.Get("objectForKey:"), NSString.Create("NSErrorFailingURLStringKey"));
        _handler.OnLoadFailed(IsString(failing) && Uri.TryCreate(NSString.ToManaged(failing), UriKind.Absolute, out var url) ? url : null, Describe(error));
    }

    internal void OnProcessEnded()
    {
        _provisional = false;
        CancelScripts();
        UpdateState();
        if (!IsDisposed) _handler.OnProcessFailed("The page stopped working: its process ended.");
    }

    /// <summary>A property observed changed, or a navigation got somewhere: tells what differs from what was told.</summary>
    internal void UpdateState()
    {
        if (IsDisposed) return;
        // Within the page (an anchor, history.pushState): the same page at another address, never of another origin.
        if (!_provisional && _document is { } document && ReadUrl() is { } now && now != document && WebOrigins.Of(now) == WebOrigins.Of(document)) _document = now;
        var loading = Msg.SendBool(_web, Sel.Get("isLoading"));
        var title = Msg.Send(_web, Sel.Get("title"));
        var state = new WebViewState(_document ?? (_showsHtml ? null : ReadUrl()), title == 0 ? "" : NSString.ToManaged(title), loading,
            Math.Clamp(Msg.SendDouble(_web, Sel.Get("estimatedProgress")), 0, 1),
            Msg.SendBool(_web, Sel.Get("canGoBack")), Msg.SendBool(_web, Sel.Get("canGoForward")));
        if (state == _told) return;
        _told = state;
        _handler.OnStateChanged(state);
    }

    // The view's address; null for a page of the app's HTML, and before any.
    private Uri? ReadUrl()
    {
        var text = UrlText(Msg.Send(_web, Sel.Get("URL")));
        return !WebBridge.IsHtmlUrl(text) && Uri.TryCreate(text, UriKind.Absolute, out var read) ? read : null;
    }

    // ---- downloads (WKDownloadDelegate) --------------------------------------------------------------------------------

    /// <summary>A download the app gave a path, or may yet: its file is written beside the path, and moved there once whole.</summary>
    private sealed class Download(nint handle)
    {
        public nint Handle { get; } = handle;
        public WebDownload? File { get; set; }
        public string? Path { get; set; }
        public string? Partial { get; set; }
    }

    /// <summary>A navigation became a download (a <c>WKDownload</c>), which asks where to go next.</summary>
    internal void OnDownload(nint download)
    {
        _downloads.Add(new Download(ObjCRuntime.objc_retain(download)));
        Msg.SendVoid(download, Sel.Get("setDelegate:"), _delegate);
    }

    /// <summary>Where a download goes: the file URL to write, or 0 to give it up.</summary>
    internal nint DecideDestination(nint download, nint response, nint suggestedName)
    {
        if (Find(download) is not { } entry) return 0;
        var length = Msg.Send(response, Sel.Get("expectedContentLength"));
        var type = Msg.Send(response, Sel.Get("MIMEType"));
        var path = Uri.TryCreate(UrlText(Msg.Send(response, Sel.Get("URL"))), UriKind.Absolute, out var url)
            ? _handler.OnDownload(entry.File = new WebDownload(url, WebBridge.SafeFileName(suggestedName == 0 ? null : NSString.ToManaged(suggestedName)),
                type == 0 ? null : NSString.ToManaged(type), length >= 0 ? length : null))
            : null;
        if (IsDisposed) return 0;
        if (path is null)
        {
            Forget(entry);
            return 0;
        }
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException($"A download is saved at a full path, not '{path}'.");
        // WebKit writes only a file that isn't there, and what it replaces should stay unless all of it came.
        entry.Path = path;
        entry.Partial = $"{path}.{Guid.NewGuid():N}.part";
        return MacPlatform.FileUrl(entry.Partial);
    }

    internal void OnDownloadFinished(nint download)
    {
        if (Find(download) is not { File: { } file, Path: { } path, Partial: { } partial } entry) return;
        string? problem = null;
        try
        {
            File.Move(partial, path, overwrite: true);
            entry.Partial = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
        }
        Forget(entry);
        _handler.OnDownloadEnded(file, problem);
    }

    internal void OnDownloadFailed(nint download, nint error)
    {
        if (Find(download) is not { } entry) return;
        Forget(entry);
        if (entry is { File: { } file, Path: not null }) _handler.OnDownloadEnded(file, Describe(error));
    }

    private Download? Find(nint handle) => _downloads.Find(download => download.Handle == handle);

    // Lets go of it, and of what was written of it so far.
    private void Forget(Download download)
    {
        _downloads.Remove(download);
        Msg.SendVoid(download.Handle, Sel.Get("setDelegate:"), 0);
        ObjCRuntime.objc_release(download.Handle);
        if (download.Partial is not { } partial) return;
        try
        {
            File.Delete(partial);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The folder went, or can't be written any more: nothing more can be done with it.
        }
    }

    // ---- the end ----------------------------------------------------------------------------------------------------------

    public void Dispose()
    {
        if (IsDisposed) return;
        _platform.Dispatcher.VerifyAccess();
        using var pool = AutoreleasePool.Push();
        TakeOut();
        var web = _web;
        // Nothing is told from here on: what the calls below cause finds no peer.
        MacWebViewClasses.Delegate.ClearPeer(_delegate);
        MacWebViewClasses.View.ClearPeer(web);
        foreach (var key in s_observed) Msg.SendVoid(web, Sel.Get("removeObserver:forKeyPath:"), _delegate, NSString.Create(key));
        Msg.SendVoid(web, Sel.Get("setNavigationDelegate:"), 0);
        Msg.SendVoid(web, Sel.Get("setUIDelegate:"), 0);
        Msg.SendVoid(web, Sel.Get("stopLoading"));
        // The content controller keeps its message handler.
        Msg.SendVoid(Msg.Send(Msg.Send(web, Sel.Get("configuration")), Sel.Get("userContentController")), Sel.Get("removeAllScriptMessageHandlers"));
        while (_downloads.Count > 0)
        {
            var download = _downloads[^1];
            Msg.SendVoid(download.Handle, Sel.Get("cancel:"), 0);
            Forget(download);
        }
        SetHtmlNavigation(0);
        _web = 0;
        CancelScripts();
        // It may be let go of from inside one of its own calls, which WebKit finishes with it.
        _platform.ReleaseLater(web);
        _platform.ReleaseLater(_clip);
        _platform.ReleaseLater(_delegate);
        _clip = _delegate = 0;
    }

    private void Check()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        _platform.Dispatcher.VerifyAccess();
    }

    // ---- small readings -----------------------------------------------------------------------------------------------------

    /// <summary>The URL of an <c>NSURLRequest</c>, as text; null for none.</summary>
    private static string? UrlOf(nint request) => request == 0 ? null : UrlText(Msg.Send(request, Sel.Get("URL")));

    // WebKit's own address of a part of the app's HTML, about:blank#part, comes out of NSURL with the # escaped.
    private static string? UrlText(nint url)
    {
        const string Escaped = "about:blank%23";
        var text = url == 0 ? null : NSString.ToManaged(Msg.Send(url, Sel.Get("absoluteString")));
        return text?.StartsWith(Escaped, StringComparison.Ordinal) == true ? string.Concat("about:blank#", text.AsSpan(Escaped.Length)) : text;
    }

    private static bool IsString(nint value) => value != 0 && Msg.SendBool(value, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSString"));

    internal static string Describe(nint error) => error == 0 ? "no reason given" : NSString.ToManaged(Msg.Send(error, Sel.Get("localizedDescription")));

    private static bool IsError(nint error, string domain, params ReadOnlySpan<nint> codes) =>
        error != 0 && codes.Contains(Msg.Send(error, Sel.Get("code"))) && NSString.ToManaged(Msg.Send(error, Sel.Get("domain"))) == domain;

    /// <summary>A script running in the page, until it ends or the page goes.</summary>
    internal sealed class PendingScript(MacWebView owner)
    {
        // Continued from work posted: WebKit's own call has returned by then.
        private readonly TaskCompletionSource<string?> _source = new();

        public MacWebView Owner { get; } = owner;

        public Task<string?> Task => _source.Task;

        public void Complete(string? json) => Owner._platform.Dispatcher.Post(() => _source.TrySetResult(json));

        public void Fail(Exception exception) => Owner._platform.Dispatcher.Post(() => _source.TrySetException(exception));

        public void Cancel() => Owner._platform.Dispatcher.Post(() => _source.TrySetCanceled());
    }
}
