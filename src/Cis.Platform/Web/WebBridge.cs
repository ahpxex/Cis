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
        if (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) || url.Host.Length == 0) return null;
        string host;
        try
        {
            host = url.HostNameType == UriHostNameType.IPv6 ? $"[{url.IdnHost}]" : url.IdnHost;
        }
        catch (UriFormatException)
        {
            // Letters no host may have: a browser has no such page.
            return null;
        }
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

    /// <summary>
    /// The script that gives the page <paramref name="json"/>; null where the page shown may not have it, by what the
    /// engine says of it (as for <see cref="AllowedSender"/>): then nothing is sent, so a page of another origin never
    /// has the message in its hands.
    /// </summary>
    /// <remarks>
    /// The script asks again, for the one origin it was made for: the page may have gone on before it ran. It runs among
    /// the page's own objects, which the page may have changed, so it asks only of what no page can change (the window,
    /// its top and its location) and calls nothing before it has its answer.
    /// </remarks>
    public static string? MessageScript(IReadOnlyList<string> origins, string json, string? documentUrl, string? engineOrigin, bool showsHtml) =>
        AllowedSender(origins, documentUrl, engineOrigin, showsHtml) is { } origin
            ? $"(() => {{ {OriginTest([origin])} window.__cisReceive({Quote(json)}); }})();"
            : null;

    /// <summary>
    /// The message in what a page sent: null where it isn't JSON, or is too long. A page can use the engine's channel
    /// without <c>cis</c>.
    /// </summary>
    public static string? ReadMessage(string? sent) => sent is null || sent.Length > MaxMessageLength ? null : ReadJson(sent);

    /// <summary>
    /// The function body that runs the app's <paramref name="script"/> and returns a string: its result as JSON, or an
    /// empty one for none; read with <see cref="ReadResult"/>.
    /// </summary>
    public static string ResultScript(string script) =>
        // On lines of its own, so a comment it ends in ends too. The page may have a JSON of its own, which writes anything.
        $"const cisResult = await (async () => {{\n{script}\n}})(); const cisJson = cisResult === undefined ? '' : JSON.stringify(cisResult); return typeof cisJson === 'string' ? cisJson : '';";

    /// <summary>What <see cref="ResultScript"/> returned: the result as JSON, null for none.</summary>
    /// <exception cref="WebScriptException">It isn't JSON, which the page's own objects can make it.</exception>
    public static string? ReadResult(string? returned) =>
        string.IsNullOrEmpty(returned) ? null : ReadJson(returned) ?? throw new WebScriptException("The script's result isn't JSON.");

    /// <summary>
    /// <paramref name="text"/> if it is JSON, else null. Half a character, which a page's strings can have and .NET's
    /// JSON reader throws at as the string is read, long after it was taken for JSON, is the replacement character.
    /// </summary>
    private static string? ReadJson(string text)
    {
        try
        {
            CheckMessage(text);
        }
        catch (ArgumentException)
        {
            return null;
        }
        return WithWholeCharacters(text);
    }

    private static string WithWholeCharacters(string json)
    {
        StringBuilder? result = null;
        for (var i = json.IndexOf('\\'); i >= 0 && i < json.Length; i = json.IndexOf('\\', i))
        {
            var unit = EscapedUnit(json, i);
            if (char.IsHighSurrogate(unit) && char.IsLowSurrogate(EscapedUnit(json, i + 6)))
            {
                i += 12;
                continue;
            }
            // Any other escape is a backslash and one more, or six in all; the rest of those holds no backslash.
            if (char.IsSurrogate(unit)) (result ??= new StringBuilder(json)).Remove(i, 6).Insert(i, "\\uFFFD");
            i += 2;
        }
        return result?.ToString() ?? json;
    }

    /// <summary>The UTF-16 unit written <c>\uXXXX</c> at <paramref name="at"/>, or 0 for anything else there.</summary>
    private static char EscapedUnit(string json, int at) =>
        at + 6 <= json.Length && json[at] == '\\' && json[at + 1] == 'u' ? (char)ushort.Parse(json.AsSpan(at + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture) : '\0';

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

    // Returns from the function it is in, unless the page is the top one and of one of the origins. window, top and
    // location, with all it has, can't be redefined by a page (they are [LegacyUnforgeable] in the HTML standard), and
    // === calls nothing: no method of a prototype, which the page could have replaced, is used.
    private static string OriginTest(IReadOnlyList<string> origins)
    {
        var test = new StringBuilder();
        foreach (var origin in origins)
        {
            if (test.Length > 0) test.Append(" || ");
            // A page given as HTML is at about:blank, whatever the engine says of its origin.
            test.Append(origin == WebOrigins.Html ? "location.protocol === \"about:\" && location.pathname === \"blank\"" : $"location.origin === {Quote(origin)}");
        }
        return $"if (window !== window.top || !({(test.Length > 0 ? test : "false")})) return;";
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
        if (IsHtmlUrl(documentUrl))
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

    /// <summary>Whether <paramref name="url"/> is where the engines show a page given as HTML: <c>about:blank</c>, at any of its anchors, or none.</summary>
    public static bool IsHtmlUrl(string? url) =>
        string.IsNullOrEmpty(url) || url == "about:blank" || url.StartsWith("about:blank#", StringComparison.Ordinal);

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
