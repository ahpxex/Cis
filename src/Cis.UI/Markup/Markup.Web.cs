namespace Cis.UI;

public static partial class Markup
{
    /// <summary>
    /// A web page for the block (<see cref="WebPage"/>), shown by <c>WebView</c>: <c>var page = UseWebPage(new
    /// Uri("https://example.com/help")); Button("Back", onClick: page.GoBack, enabled: page.CanGoBack);
    /// WebView(page, grow: 1)</c>.
    /// </summary>
    /// <remarks>
    /// It belongs to the block: when what the block built goes, the page is disposed. It comes to life when the window
    /// opens, and loads then what it was asked to before.
    /// </remarks>
    /// <param name="url">The page to load, an <c>https</c> or <c>http</c> one; none when null, for the app to load later.</param>
    /// <param name="html">A page of the app's own to show instead.</param>
    /// <param name="options">How it is made: what it keeps, which origins may talk with the app.</param>
    /// <exception cref="InvalidOperationException">Called outside a content block, or in one not built for a window.</exception>
    /// <exception cref="ArgumentException">Both a URL and HTML are given, or one that can't be loaded.</exception>
    [RequiresContentBlock]
    public static WebPage UseWebPage(Uri? url = null, string? html = null, WebPageOptions? options = null)
    {
        if (url is not null && html is not null) throw new ArgumentException("A web page starts with a URL or with HTML, not both.", nameof(html));
        var window = UseWindow();
        var page = new WebPage(options);
        OnCleanup(page.Dispose);
        if (url is not null) page.Load(url);
        else if (html is not null) page.LoadHtml(html);
        window.WhenOpened(_ => page.Attach(window.Application, window.Platform ?? throw new InvalidOperationException("An open window has a platform.")));
        return page;
    }

    private static WebView NewWebView(Prop<WebPage?> page)
    {
        var view = new WebView();
        page.Apply(view, static (v, p) => v.Page = p);
        return view;
    }
}
