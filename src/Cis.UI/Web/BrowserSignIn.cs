using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// How to sign the user in with a web service in their browser (<see cref="Application.SignInAsync"/>): OAuth 2's
/// authorization code flow for apps on the user's machine (RFC 8252), with PKCE, so the app holds no secret.
/// </summary>
public sealed record BrowserSignInRequest
{
    /// <summary>The service's page that signs the user in: an <c>https</c> URL.</summary>
    public required Uri AuthorizationEndpoint { get; init; }

    /// <summary>
    /// Where the code is exchanged for tokens: an <c>https</c> URL. Null where the app's own server does it, given what
    /// <see cref="Application.AuthorizeAsync"/> returns.
    /// </summary>
    public Uri? TokenEndpoint { get; init; }

    /// <summary>What the service calls the app, registered with it as a native (public) client.</summary>
    public required string ClientId { get; init; }

    /// <summary>What the app asks to do.</summary>
    public IReadOnlyList<string> Scopes { get; init; } = [];

    /// <summary>
    /// A URL of the app's own scheme the service sends the browser back to (<c>com.example.app:/signed-in</c>), registered
    /// with it. On macOS the system's sign-in sheet waits for it; elsewhere the scheme must be one the app declares
    /// (<c>CisUrlScheme</c>, <see cref="Application.UrlSchemes"/>). Null (the default) for a page the app serves on this
    /// machine while it waits: <c>http://127.0.0.1:{port}</c> and <see cref="LoopbackPath"/>, the port the system's
    /// choice, which the service must allow to vary, as RFC 8252 asks of it.
    /// </summary>
    public Uri? RedirectUri { get; init; }

    /// <summary>The path of the page the app serves without a <see cref="RedirectUri"/>.</summary>
    public string LoopbackPath { get; init; } = "/";

    /// <summary>The service's name for itself, checked against the one in its answer where it gives one (RFC 9207); null to check none.</summary>
    public string? Issuer { get; init; }

    /// <summary>More for the service's page: <c>prompt</c>, <c>login_hint</c>, <c>audience</c>.</summary>
    public IReadOnlyDictionary<string, string> Parameters { get; init; } = new Dictionary<string, string>();

    /// <summary>Whether to start without the user's cookies where the system can (the sign-in sheet on macOS).</summary>
    public bool IsPrivate { get; init; }

    /// <summary>What the browser shows once done, on the page the app serves.</summary>
    public string DoneMessage { get; init; } = "Signed in. You can close this page and go back to the app.";

    /// <summary>What the browser shows there when the service refused, or the user did.</summary>
    public string FailedMessage { get; init; } = "Not signed in. You can close this page and go back to the app.";

    /// <summary>How long to wait for the user in the browser, which doesn't tell of being closed; past it, it is as if they cancelled.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);
}

/// <summary>What the service gave once the user signed in, to exchange for tokens, once and soon.</summary>
/// <param name="Code">The authorization code.</param>
/// <param name="Verifier">The PKCE verifier to send with it.</param>
/// <param name="RedirectUri">The redirect URI to send with it.</param>
public sealed record AuthorizationCode(string Code, string Verifier, Uri RedirectUri)
{
    // Records write their members: these are secrets, which a log mustn't get.
    public override string ToString() => $"{nameof(AuthorizationCode)} for {RedirectUri}";
}

/// <summary>What the service gives the app to act for the user. Keep them in <see cref="IPlatform.Secrets"/>, never in a file.</summary>
/// <param name="AccessToken">What the app sends with its requests.</param>
/// <param name="ExpiresAt">When it stops working, where the service said.</param>
/// <param name="RefreshToken">What gets a new one (<see cref="Application.RefreshSignInAsync"/>), where the service gave one.</param>
/// <param name="IdToken">Who the user is, as a signed token (OpenID Connect), where asked for. It came straight from the token endpoint; its signature isn't checked here.</param>
/// <param name="Scopes">What the app may do; what it asked for, unless the service said otherwise.</param>
public sealed record SignInTokens(string AccessToken, DateTimeOffset? ExpiresAt, string? RefreshToken, string? IdToken, IReadOnlyList<string> Scopes)
{
    public override string ToString() => ExpiresAt is { } end ? $"{nameof(SignInTokens)} until {end.ToString("u", CultureInfo.InvariantCulture)}" : nameof(SignInTokens);
}

/// <summary>The service refused a sign-in, or answered it wrongly: the message says why, for the user or a log.</summary>
public sealed class SignInException(string message, string? error = null, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The service's code for it (<c>invalid_grant</c>: sign in again), where it gave one.</summary>
    public string? Error { get; } = error;
}

/// <summary>The protocol's side of a sign-in: what is sent, and what an answer says. Opens nothing.</summary>
internal static class SignInProtocol
{
    private const int MaxAnswerBytes = 1 << 20;

    /// <summary>43 characters of 32 random bytes: a verifier, or a state.</summary>
    public static string RandomText() => Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>What the service keeps of a verifier, to check it by later (PKCE's S256).</summary>
    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static void Check(BrowserSignInRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(request.ClientId);
        CheckEndpoint(request.AuthorizationEndpoint);
        if (request.TokenEndpoint is { } token) CheckEndpoint(token);
        if (!request.LoopbackPath.StartsWith('/') || request.LoopbackPath.AsSpan().ContainsAny("?# \r\n"))
            throw new ArgumentException("The path of the page the app serves starts with a slash and has no query.", nameof(request));
        if (request.RedirectUri is { } redirect && (!redirect.IsAbsoluteUri || redirect.Scheme is "http" or "https" or "file" || redirect.Fragment.Length > 0))
            throw new ArgumentException($"The redirect URI is one of the app's own scheme, not '{redirect}'.", nameof(request));
    }

    // Codes and tokens pass here: plain http only to this machine, for a service under test.
    private static void CheckEndpoint(Uri url)
    {
        if (!url.IsAbsoluteUri || !(url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)))
            throw new ArgumentException($"A sign-in's endpoints are https URLs, not '{url}'.", nameof(url));
    }

    /// <summary>The page to open.</summary>
    public static Uri AuthorizationUrl(BrowserSignInRequest request, string redirect, string state, string verifier)
    {
        var query = new StringBuilder(request.AuthorizationEndpoint.Query.TrimStart('?'));
        void Add(string name, string value)
        {
            if (query.Length > 0) query.Append('&');
            query.Append(Uri.EscapeDataString(name)).Append('=').Append(Uri.EscapeDataString(value));
        }
        foreach (var (name, value) in request.Parameters) Add(name, value);
        Add("response_type", "code");
        Add("client_id", request.ClientId);
        Add("redirect_uri", redirect);
        if (request.Scopes.Count > 0) Add("scope", string.Join(' ', request.Scopes));
        Add("state", state);
        Add("code_challenge", Challenge(verifier));
        Add("code_challenge_method", "S256");
        return new UriBuilder(request.AuthorizationEndpoint) { Query = query.ToString() }.Uri;
    }

    /// <summary>The value of <paramref name="name"/> in a URL's query; null without it, or with it twice, which no service sends.</summary>
    public static string? QueryValue(string query, string name)
    {
        string? found = null;
        foreach (var part in query.TrimStart('?').Split('&'))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0 || Decode(part[..equals]) != name) continue;
            if (found is not null) return null;
            found = Decode(part[(equals + 1)..]);
        }
        return found;

        static string Decode(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));
    }

    /// <summary>Whether <paramref name="query"/> answers the request that sent <paramref name="state"/>: anyone may call a URL of the app's.</summary>
    public static bool Answers(string query, string state) =>
        QueryValue(query, "state") is { } given && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(state));

    /// <summary>The code in an answer; null where the user refused.</summary>
    /// <exception cref="SignInException">The service refused, or it isn't the service asked.</exception>
    public static string? ReadCode(BrowserSignInRequest request, string query)
    {
        if (request.Issuer is { } issuer && QueryValue(query, "iss") is { } answered && answered != issuer)
            throw new SignInException("Another service than the one asked answered the sign-in.");
        if (QueryValue(query, "error") is { } error)
        {
            if (error == "access_denied") return null;
            throw new SignInException(QueryValue(query, "error_description") is { Length: > 0 } why ? why : $"The service refused the sign-in ({error}).", error);
        }
        return QueryValue(query, "code") is { Length: > 0 } code ? code : throw new SignInException("The service's answer has no code.");
    }

    /// <summary>Exchanges a code, or a refresh token, for tokens.</summary>
    public static async Task<SignInTokens> ExchangeAsync(BrowserSignInRequest request, IEnumerable<KeyValuePair<string, string>> grant, TimeProvider time, CancellationToken cancellation)
    {
        var endpoint = request.TokenEndpoint ?? throw new ArgumentException("The request names no token endpoint to exchange the code at.", nameof(request));
        CheckEndpoint(endpoint);
        // A redirect would send the code, or the token, somewhere else.
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = MaxAnswerBytes };
        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new FormUrlEncodedContent([.. grant, new("client_id", request.ClientId)]),
        };
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        byte[] body;
        int status;
        try
        {
            using var response = await http.SendAsync(message, cancellation).ConfigureAwait(false);
            status = (int)response.StatusCode;
            body = await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is TaskCanceledException && !cancellation.IsCancellationRequested))
        {
            throw new SignInException($"The service couldn't be reached: {ex.Message}", null, ex);
        }
        return ReadTokens(request, status, body, time.GetUtcNow());
    }

    internal static SignInTokens ReadTokens(BrowserSignInRequest request, int status, ReadOnlyMemory<byte> body, DateTimeOffset now)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new SignInException($"The service answered with something other than tokens (HTTP {status}).");
            if (Text(root, "error") is { } error)
                throw new SignInException(Text(root, "error_description") is { Length: > 0 } why ? why : $"The service refused ({error}).", error);
            if (status is < 200 or > 299) throw new SignInException($"The service refused (HTTP {status}).");
            if (Text(root, "access_token") is not { Length: > 0 } access) throw new SignInException("The service's answer has no access token.");
            if (!string.Equals(Text(root, "token_type"), "Bearer", StringComparison.OrdinalIgnoreCase))
                throw new SignInException("The service gave a token of a kind the app can't use.");
            var scopes = Text(root, "scope") is { } given ? given.Split(' ', StringSplitOptions.RemoveEmptyEntries) : request.Scopes;
            return new SignInTokens(access, Expiry(root, now), Text(root, "refresh_token"), Text(root, "id_token"), scopes);
        }
        // Or JSON with half a character in a string, thrown at as it is read.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new SignInException($"The service answered with something other than tokens (HTTP {status}).", null, ex);
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // Some services write the number as a string.
    private static DateTimeOffset? Expiry(JsonElement root, DateTimeOffset now)
    {
        if (!root.TryGetProperty("expires_in", out var value)) return null;
        var seconds = value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out var number) => number,
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => number,
            _ => double.NaN,
        };
        return seconds is >= 0 and < 1e10 ? now + TimeSpan.FromSeconds(seconds) : null;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
