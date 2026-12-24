using Cis.Graphics;

namespace Cis.Platform;

/// <summary>
/// Web pages shown inside the app's windows by the system's own browser engine: WebKit on macOS, WebView2 (the
/// Evergreen runtime installed with Windows and Edge) on Windows. The framework ships no engine.
/// </summary>
/// <remarks>
/// <para>
/// A page runs in the engine's own processes, sandboxed as the system's browser is. What it can do of the app is what
/// the app gives it: nothing at first. It can't read files, isn't told anything, gets no permission (camera,
/// microphone, location, notifications are refused without asking the user), opens no windows and downloads nothing;
/// each is the handler's to allow (<see cref="IWebViewHandler"/>).
/// </para>
/// <para>
/// Linux has none (<see cref="IPlatform.WebViews"/> is null): WebKitGTK draws only inside GTK's own windows, and on
/// Wayland nothing embeds one client's surface in another's; WPE WebKit can draw into an app's buffers, but no desktop
/// installs it. An app offers to open the page in the user's browser there.
/// </para>
/// </remarks>
public interface IWebViews
{
    /// <summary>The engine and its version, for what the app shows about itself: <c>WebKit 623.1</c>, <c>WebView2 148.0</c>.</summary>
    string Engine { get; }

    /// <summary>
    /// Why no page can be shown now, in words for the user; null when they can. On Windows the runtime may have been
    /// taken out: read again each time, as it may be installed while the app runs.
    /// </summary>
    string? Problem { get; }

    /// <summary>
    /// Makes a web view, in no window yet (<see cref="IWebView.Show"/> puts it in one); it can load a page before it
    /// is shown. On the UI thread, as is everything of it and what it tells <paramref name="handler"/>, which hears
    /// nothing before this returned.
    /// </summary>
    /// <exception cref="InvalidOperationException">None can be shown now (<see cref="Problem"/>).</exception>
    /// <exception cref="ArgumentException">An origin in the options isn't one (<see cref="WebOrigins.IsValid"/>).</exception>
    IWebView Create(WebViewOptions options, IWebViewHandler handler);
}

/// <summary>What a web view is made with, for as long as it lives.</summary>
public sealed record WebViewOptions
{
    /// <summary>
    /// Whether what its pages keep (cookies, local storage, caches) stays for later runs, shared by the app's web views
    /// that keep it; false for a view with a store of its own, in memory, gone with it.
    /// </summary>
    public bool KeepsData { get; init; } = true;

    /// <summary>What it calls itself to servers; null for the engine's own user agent.</summary>
    public string? UserAgent { get; init; }

    /// <summary>
    /// The origins whose pages may talk with the app (<c>https://example.com</c>, <c>http://127.0.0.1:8080</c>, or
    /// <see cref="WebOrigins.Html"/> for what <see cref="IWebView.LoadHtml"/> loads); none at first. Only the page
    /// itself may, never a frame in it.
    /// </summary>
    public IReadOnlyList<string> MessageOrigins { get; init; } = [];

    /// <summary>Whether the engine's developer tools open on it (Inspect Element, F12): for the app's developers, not its users.</summary>
    public bool AllowsDeveloperTools { get; init; }
}

/// <summary>A web page in one of the app's windows (see <see cref="IWebViews"/>).</summary>
/// <remarks>
/// It is a view of the system's over what the window draws: nothing of the window's shows above it (popup windows do,
/// being windows). Where the window draws something over its place, the app shows a picture of it instead
/// (<see cref="CaptureAsync"/>) and hides it meanwhile, which is what Cis.UI's <c>WebView</c> does.
/// </remarks>
public interface IWebView : IDisposable
{
    /// <summary>The longest page <see cref="LoadHtml"/> takes, in bytes of UTF-8: what every engine takes.</summary>
    const int MaxHtmlBytes = 2 << 20;

    /// <summary>Loads the page at <paramref name="url"/>, replacing the one shown. Isn't asked of <see cref="IWebViewHandler.OnNavigating"/>.</summary>
    /// <exception cref="ArgumentException">The URL isn't an absolute <c>https</c> or <c>http</c> one.</exception>
    void Load(Uri url);

    /// <summary>
    /// Shows <paramref name="html"/>, a whole page of the app's making, with an origin of its own: it can load what is on
    /// the web by full URLs, but no files. At most <see cref="MaxHtmlBytes"/>.
    /// </summary>
    /// <exception cref="ArgumentException">It is longer.</exception>
    void LoadHtml(string html);

    /// <summary>Goes back in the pages visited, where there is one (<see cref="WebViewState.CanGoBack"/>).</summary>
    void GoBack();

    /// <summary>Goes forward again, where there is a page to go to.</summary>
    void GoForward();

    /// <summary>Loads the page shown again; after its process ended (<see cref="IWebViewHandler.OnProcessFailed"/>), brings it back.</summary>
    void Reload();

    /// <summary>Stops loading: the page shows what it has.</summary>
    void Stop();

    /// <summary>
    /// Runs <paramref name="script"/> in the page: the body of an async function, so it returns its result
    /// (<c>return document.title</c>) and may await.
    /// </summary>
    /// <returns>The result as JSON; null where it returned nothing.</returns>
    /// <exception cref="WebScriptException">The script threw, or its result can't be written as JSON (in the task).</exception>
    /// <exception cref="OperationCanceledException">The page went (another loaded, the view closed) before it finished (in the task).</exception>
    Task<string?> RunScriptAsync(string script);

    /// <summary>
    /// Sends the page a message, which its <c>cis.onmessage</c> gets: <paramref name="json"/>, parsed. Dropped where the
    /// page shown isn't of an origin that may talk with the app (<see cref="WebViewOptions.MessageOrigins"/>), as the
    /// engine tells it, not the page.
    /// </summary>
    void PostMessage(string json);

    /// <summary>How large the page shows, 1 being its own size; 0.25 to 5.</summary>
    float Zoom { get; set; }

    /// <summary>
    /// Shows it in <paramref name="view"/> at <paramref name="bounds"/> (in the view's logical units), only what is
    /// inside <paramref name="clip"/> showing; moves it there if it shows already, in this view or another. A view
    /// that closes takes out the web views in it, which aren't disposed.
    /// </summary>
    void Show(IPlatformView view, Rect bounds, Rect clip);

    /// <summary>Hides it, keeping its page as it is.</summary>
    void Hide();

    /// <summary>
    /// Gives the page the keyboard, in the view it shows in: where it was, or at its first or last stop, as Tab comes in
    /// from before or after it.
    /// </summary>
    void Focus(WebFocus at);

    /// <summary>Gives the keyboard back to the view the page shows in, if the page has it.</summary>
    void Unfocus();

    /// <summary>A picture of the page as it shows, in device pixels; also while it is hidden, as it last showed.</summary>
    /// <exception cref="InvalidOperationException">It never showed, or the engine has no picture to give (in the task).</exception>
    Task<Bitmap> CaptureAsync();

    /// <summary>Clears what the store this view uses kept: cookies, storage, caches; all the app's web views that keep data share one.</summary>
    Task ClearDataAsync();
}

/// <summary>Where in a page the keyboard goes (<see cref="IWebView.Focus"/>).</summary>
public enum WebFocus : byte
{
    /// <summary>Where it was.</summary>
    Current,

    /// <summary>Its first stop, as Tab comes in from before it.</summary>
    First,

    /// <summary>Its last stop, as Shift+Tab comes in from after it.</summary>
    Last,
}

/// <summary>What a web view shows and does (<see cref="IWebViewHandler.OnStateChanged"/>).</summary>
/// <param name="Url">The page's address; null before the first, and for a page of the app's own HTML.</param>
/// <param name="Title">The page's title; empty until it has one.</param>
/// <param name="IsLoading">Whether a page is loading.</param>
/// <param name="Progress">How much of it, 0 to 1, as the engine estimates; one that estimates none says 0 while it loads.</param>
/// <param name="CanGoBack">Whether there is a page to go back to.</param>
/// <param name="CanGoForward">Whether there is a page to go forward to.</param>
public readonly record struct WebViewState(Uri? Url, string Title, bool IsLoading, double Progress, bool CanGoBack, bool CanGoForward);

/// <summary>Somewhere a page is going (<see cref="IWebViewHandler.OnNavigating"/>) or wants a new window for.</summary>
/// <param name="Url">Where to.</param>
/// <param name="IsUserInitiated">Whether the user did it (pressed a link, sent a form), rather than the page's script alone.</param>
/// <param name="IsRedirect">Whether a server sent it on from another address.</param>
public readonly record struct WebNavigation(Uri Url, bool IsUserInitiated, bool IsRedirect);

/// <summary>What becomes of a navigation.</summary>
public enum WebNavigationDecision : byte
{
    /// <summary>The page goes there.</summary>
    Allow,

    /// <summary>The page stays.</summary>
    Cancel,

    /// <summary>
    /// The page stays, as for <see cref="Cancel"/>, and the handler opens the URL in the app the system has for it: the
    /// user's browser, the mail app. The web view opens nothing itself: which URLs may leave the app is the handler's
    /// to judge, as a page chose this one.
    /// </summary>
    OpenOutside,
}

/// <summary>A file a page wants downloaded.</summary>
/// <param name="Url">Where it is.</param>
/// <param name="SuggestedName">The name the server or the page gives it, without a folder.</param>
/// <param name="ContentType">Its MIME type, where known.</param>
/// <param name="Length">Its length in bytes, where known.</param>
public sealed record WebDownload(Uri Url, string SuggestedName, string? ContentType, long? Length);

/// <summary>A script run in a page threw (<see cref="IWebView.RunScriptAsync"/>): the message is the script's.</summary>
public sealed class WebScriptException(string message) : Exception(message);

/// <summary>What a web view tells and asks its owner, on the UI thread.</summary>
public interface IWebViewHandler
{
    /// <summary>What it shows or does changed.</summary>
    void OnStateChanged(in WebViewState state);

    /// <summary>
    /// The page is going somewhere: pressed, by script, by a redirect, or back and forward. Not asked of what the app
    /// loads itself, nor of the frames in a page.
    /// </summary>
    WebNavigationDecision OnNavigating(in WebNavigation navigation);

    /// <summary>The page asked for a new window (a link with a target, <c>window.open</c>): none opens; what to do with it is the handler's.</summary>
    void OnNewWindow(in WebNavigation navigation);

    /// <summary>A page finished loading.</summary>
    void OnLoaded();

    /// <summary>
    /// A page didn't load (no connection, no such host, a certificate not to be trusted): <paramref name="message"/> is
    /// the system's words. Not told of one stopped or replaced by another.
    /// </summary>
    void OnLoadFailed(Uri? url, string message);

    /// <summary>
    /// The page sent a message (its <c>cis.postMessage</c>): as JSON, from <paramref name="origin"/>, one of those that may
    /// (<see cref="WebViewOptions.MessageOrigins"/>). What it says is still the page's to say: read it as untrusted input.
    /// </summary>
    void OnMessage(string json, string origin);

    /// <summary>
    /// The page wants a file downloaded: the full path to save it at, replacing what is there, or null to refuse it.
    /// </summary>
    string? OnDownload(WebDownload download);

    /// <summary>A download <see cref="OnDownload"/> gave a path ended: saved, or, with the reason, not.</summary>
    void OnDownloadEnded(WebDownload download, string? error);

    /// <summary>The user pressed in the page: it has the keyboard, which it may have had before.</summary>
    void OnFocused();

    /// <summary>Tab left the page after its last stop (<paramref name="forward"/>), or Shift+Tab before its first: focus goes on in the window.</summary>
    void OnFocusLeaving(bool forward);

    /// <summary>The page's process ended (it crashed, or the system ended it for memory): it is blank until <see cref="IWebView.Reload"/>.</summary>
    void OnProcessFailed(string reason);
}
