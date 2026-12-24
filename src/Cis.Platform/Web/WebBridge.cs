using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Cis.Platform;

/// <summary>The origins of pages: a scheme, a host and a port, as a browser compares them.</summary>
public static class WebOrigins
{
    /// <summary>What <see cref="IWebView.LoadHtml"/> loads, for <see cref="WebViewOptions.MessageOrigins"/>: the app's own page.</summary>
    public const string Html = "html";

    /// <summary>
    /// The origin of <paramref name="url"/>, as a browser writes it (<c>https://example.com</c>, with the port where it
    /// isn't the scheme's own); null for a URL whose page has none (<c>data:</c>, <c>about:</c>).
    /// </summary>
    public static string? Of(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) || url.IdnHost.Length == 0) return null;
        var host = url.HostNameType == UriHostNameType.IPv6 ? $"[{url.IdnHost}]" : url.IdnHost;
        return url.IsDefaultPort ? $"{url.Scheme}://{host}" : string.Create(CultureInfo.InvariantCulture, $"{url.Scheme}://{host}:{url.Port}");
    }

    /// <summary>Whether <paramref name="origin"/> is one written as <see cref="Of"/> writes it, or <see cref="Html"/>: no path, no wildcard.</summary>
    public static bool IsValid(string? origin) =>
        origin == Html || (Uri.TryCreate(origin, UriKind.Absolute, out var url) && Of(url) == origin);
}

/// <summary>
/// The page's side of talking with the app, the same on every engine: the script that gives a page <c>cis</c>, those
/// that hand it a message, and what each engine's message channel carries.
/// </summary>
/// <remarks>
/// The script runs as each page starts, before its own, and does nothing in a frame or a page of another origin. That
/// only keeps <c>cis</c> out of sight there: what comes over the channel is checked by its sender's origin as the
/// engine reports it, whatever a page says of itself.
/// </remarks>
internal static class WebBridge
{
    /// <summary>The longest message taken from a page, in characters of JSON.</summary>
    public const int MaxMessageLength = 16 << 20;

    /// <summary>Checks the options every backend is given.</summary>
    public static void Check(WebViewOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        foreach (var origin in options.MessageOrigins)
        {
            if (!WebOrigins.IsValid(origin))
                throw new ArgumentException($"'{origin}' isn't an origin: write https://host, with the port where it isn't the scheme's own, and no path.", nameof(options));
        }
    }

    /// <summary>Checks a URL a web view is given to load.</summary>
    public static void Check(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException($"A web view loads https and http URLs, not '{url}'.", nameof(url));
    }

    /// <summary>Checks HTML a web view is given to show.</summary>
    public static void Check(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        if (Encoding.UTF8.GetByteCount(html) > IWebView.MaxHtmlBytes)
            throw new ArgumentException("A page given as HTML is at most 2 MB: serve a larger one.", nameof(html));
    }

    public static float CheckZoom(float zoom) =>
        zoom is >= 0.25f and <= 5 ? zoom : throw new ArgumentOutOfRangeException(nameof(zoom), zoom, "A page's zoom is from 0.25 to 5.");

    /// <summary>
    /// The script run as each page starts; <paramref name="post"/> is the engine's expression that sends the string
    /// <c>s</c> to the app.
    /// </summary>
    public static string StartScript(IReadOnlyList<string> origins, string post)
    {
        // The page's own prototypes may be anything by the time it posts: what the bridge uses is taken first.
        return $$"""
            (() => {
              {{OriginTest(origins)}}
              const stringify = JSON.stringify, parse = JSON.parse;
              const waiting = [];
              let listener = null;
              const send = s => {{post}};
              const cis = {
                postMessage(value) { const s = stringify(value); if (s === undefined) throw new TypeError('A message is a value JSON can write.'); send(s); },
                get onmessage() { return listener; },
                set onmessage(f) { listener = typeof f === 'function' ? f : null; while (listener && waiting.length) listener(waiting.shift()); },
              };
              Object.defineProperty(window, 'cis', { value: Object.freeze(cis) });
              Object.defineProperty(window, '__cisReceive', { value: json => { const v = parse(json); if (listener) listener(v); else waiting.push(v); } });
            })();
            """;
    }

    /// <summary>The script that gives the page <paramref name="json"/>, if it is of an origin that may have it.</summary>
    public static string MessageScript(IReadOnlyList<string> origins, string json) =>
        $"(() => {{ {OriginTest(origins)} window.__cisReceive?.({Quote(json)}); }})();";

    /// <summary>Checks that a message the app sends is JSON, as what it isn't would fail in the page, far from the mistake.</summary>
    public static void CheckMessage(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("A message is JSON.", nameof(json), ex);
        }
    }

    // Returns from the function it is in, unless the page is the top one and of one of the origins.
    private static string OriginTest(IReadOnlyList<string> origins)
    {
        var list = new StringBuilder();
        var html = false;
        foreach (var origin in origins)
        {
            if (origin == WebOrigins.Html) html = true;
            else list.Append(list.Length > 0 ? "," : "").Append(Quote(origin));
        }
        // A page given as HTML is at about:blank, whatever the engine says of its origin.
        return $"if (window !== window.top || !([{list}].includes(location.origin){(html ? " || location.href === 'about:blank'" : "")})) return;";
    }

    /// <summary><paramref name="text"/> as a JavaScript string: JSON's writing of it, which is one (what HTML minds is escaped too).</summary>
    public static string Quote(string text) => $"\"{JsonEncodedText.Encode(text)}\"";

    /// <summary>
    /// The origin a message came from, for a sender at <paramref name="documentUrl"/> with the engine's own word for its
    /// origin (null where it gives none), if it may talk with the app; else null.
    /// </summary>
    /// <param name="showsHtml">Whether the page shown is one the app gave as HTML.</param>
    public static string? AllowedSender(IReadOnlyList<string> origins, string? documentUrl, string? engineOrigin, bool showsHtml)
    {
        string? origin;
        if (documentUrl is null or "" or "about:blank")
        {
            // Only the app's own page is there; a page elsewhere that emptied itself keeps its origin, which the engine tells.
            origin = showsHtml && string.IsNullOrEmpty(engineOrigin) ? WebOrigins.Html : null;
        }
        else
        {
            origin = Uri.TryCreate(documentUrl, UriKind.Absolute, out var url) ? WebOrigins.Of(url) : null;
            // One the server put in a sandbox has an origin apart from its address's.
            if (engineOrigin is not null && engineOrigin != origin) origin = null;
        }
        if (origin is null) return null;
        foreach (var allowed in origins)
        {
            if (allowed == origin) return origin;
        }
        return null;
    }

    /// <summary>
    /// A name for a file from what a server called it: no folder, nothing the system minds, never empty; a page can't
    /// choose where a file goes through its name.
    /// </summary>
    public static string SafeFileName(string? name)
    {
        var text = name ?? "";
        text = text[(text.LastIndexOfAny(['/', '\\', ':']) + 1)..];
        var safe = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (!char.IsControl(c) && !"<>\"|?*".Contains(c)) safe.Append(c);
        }
        var result = safe.ToString().Trim().TrimEnd('.', ' ').TrimStart('.');
        if (result.Length > 200) result = result[^200..];
        return result.Length == 0 ? "download" : result;
    }
}
