using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// Web pages in the app's windows with WebKit, which is part of macOS: each a <c>WKWebView</c> (<see cref="MacWebView"/>).
/// </summary>
/// <remarks>
/// <c>AllowsDeveloperTools</c> makes a page inspectable (<c>inspectable</c>, macOS 13.3 and later): Safari's Develop menu
/// lists the app with it, once the user turned that menu on.
/// </remarks>
internal sealed class MacWebViews(MacPlatform platform) : IWebViews
{
    private string? _engine;

    /// <inheritdoc/>
    public string Engine => _engine ??= ReadEngine();

    /// <inheritdoc/>
    /// <remarks>None: WebKit is always there.</remarks>
    public string? Problem => null;

    /// <inheritdoc/>
    public IWebView Create(WebViewOptions options, IWebViewHandler handler)
    {
        WebBridge.Check(options);
        ArgumentNullException.ThrowIfNull(handler);
        platform.Dispatcher.VerifyAccess();
        return new MacWebView(platform, options, handler);
    }

    // The framework's version as Safari names WebKit's: its build carries the system's in front (20623.1.14 is WebKit
    // 623.1.14 for macOS 20's sources).
    private static string ReadEngine()
    {
        Frameworks.EnsureWebKitLoaded();
        using var pool = AutoreleasePool.Push();
        var bundle = Msg.Send(ObjCRuntime.GetClass("NSBundle"), Sel.Get("bundleForClass:"), ObjCRuntime.GetClass("WKWebView"));
        var version = Msg.Send(bundle, Sel.Get("objectForInfoDictionaryKey:"), NSString.Create("CFBundleVersion"));
        return EngineOf(version == 0 ? "" : NSString.ToManaged(version));
    }

    internal static string EngineOf(string build)
    {
        var major = build.IndexOf('.', StringComparison.Ordinal);
        if (major == 5) build = build[2..];
        return build.Length == 0 ? "WebKit" : $"WebKit {build}";
    }
}
