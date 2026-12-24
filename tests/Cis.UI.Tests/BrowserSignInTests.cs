using System.Net;
using System.Net.Sockets;
using System.Text;
using Cis.Platform.Headless;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// Signing in through the browser: what the service is sent, whose answers are taken, and the exchange for tokens. The
/// browser and the service are the test's, on this machine.
/// </summary>
public class BrowserSignInTests
{
    private sealed class Run
    {
        public Run(HeadlessOptions? options = null)
        {
            App = new Application(() => Window("Sign in", size: new Size(200, 100), content: () => Label("App")));
            Platform = new HeadlessPlatform(TestSystemFonts.With(options ?? new HeadlessOptions()));
            Platform.Launch(App);
        }

        public Application App { get; }

        public Task<SignInTokens?> SignIn(BrowserSignInRequest request) => Platform.RunAsApp(() => App.SignInAsync(request, TestContext.Current.CancellationToken));

        public Task<AuthorizationCode?> Authorize(BrowserSignInRequest request) => Platform.RunAsApp(() => App.AuthorizeAsync(request, TestContext.Current.CancellationToken));

        public Task<SignInTokens> Refresh(BrowserSignInRequest request, string token) => App.RefreshSignInAsync(request, token, TestContext.Current.CancellationToken);

        public HeadlessPlatform Platform { get; }

        /// <summary>What the page the app opened in the browser was asked for.</summary>
        public Dictionary<string, string> Asked()
        {
            var query = Platform.OpenedUrls[^1].Query.TrimStart('?').Split('&').Select(part => part.Split('=', 2));
            return query.ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        }

        /// <summary>The browser going to <paramref name="url"/>.</summary>
        public (int Status, string Body) Get(string url) => Wait(GetAsync(url));

        public T Wait<T>(Task<T> task)
        {
            Platform.RunUntil(task);
            return task.GetAwaiter().GetResult();
        }
    }

    private static BrowserSignInRequest Request(Uri? token = null) => new()
    {
        AuthorizationEndpoint = new Uri("https://login.example.com/authorize?tenant=a"),
        TokenEndpoint = token ?? new Uri("https://login.example.com/token"),
        ClientId = "app 1",
        Scopes = ["openid", "mail.read"],
        Parameters = new Dictionary<string, string> { ["prompt"] = "login" },
    };

    private static async Task<(int Status, string Body)> GetAsync(string url)
    {
        using var http = new HttpClient();
        using var response = await http.GetAsync(new Uri(url));
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>A service that answers one exchange with <paramref name="answer"/>, giving what it was sent.</summary>
    private static (Uri Endpoint, Task<string> Sent) Service(string status, string answer)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var sent = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var text = new StringBuilder();
            var buffer = new byte[4096];
            while (true)
            {
                var head = text.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (head >= 0)
                {
                    var length = int.Parse(text.ToString().Split("Content-Length: ")[1].Split("\r\n")[0], System.Globalization.CultureInfo.InvariantCulture);
                    if (text.Length >= head + 4 + length) break;
                }
                text.Append(Encoding.ASCII.GetString(buffer, 0, await stream.ReadAsync(buffer)));
            }
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {answer.Length}\r\nConnection: close\r\n\r\n{answer}"));
            listener.Stop();
            return text.ToString();
        });
        return (new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/token"), sent);
    }

    [Fact]
    public void The_browser_comes_back_to_this_machine_and_the_code_becomes_tokens()
    {
        var run = new Run();
        var (endpoint, sent) = Service("200 OK", """{"access_token":"at","token_type":"bearer","expires_in":3600,"refresh_token":"rt","id_token":"it"}""");
        var signing = run.SignIn(Request(endpoint));
        var asked = run.Asked();
        Assert.Equal(("a", "login", "code", "app 1", "openid mail.read", "S256"),
            (asked["tenant"], asked["prompt"], asked["response_type"], asked["client_id"], asked["scope"], asked["code_challenge_method"]));
        var redirect = asked["redirect_uri"];
        Assert.StartsWith("http://127.0.0.1:", redirect, StringComparison.Ordinal);

        // Others may call too: they are told nothing is there, and the wait goes on.
        Assert.Equal(404, run.Get(redirect + "favicon.ico").Status);
        Assert.Equal(404, run.Get(redirect + "?code=evil&state=guess").Status);
        Assert.False(signing.IsCompleted);
        var (status, body) = run.Get($"{redirect}?code=the%2Fcode&state={asked["state"]}");
        Assert.Equal(200, status);
        Assert.Contains("You can close this page", body, StringComparison.Ordinal);

        var tokens = run.Wait(signing)!;
        Assert.Equal(("at", "rt", "it"), (tokens.AccessToken, tokens.RefreshToken, tokens.IdToken));
        Assert.Equal(["openid", "mail.read"], tokens.Scopes);
        Assert.NotNull(tokens.ExpiresAt);
        Assert.DoesNotContain("at\"", tokens.ToString(), StringComparison.Ordinal);
        var form = run.Wait(sent).Split("\r\n\r\n")[1].Split('&').Select(part => part.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));
        Assert.Equal(("authorization_code", "the/code", redirect, "app 1"), (form["grant_type"], form["code"], form["redirect_uri"], form["client_id"]));
        // The verifier sent now is what the challenge was made of.
        Assert.Equal(asked["code_challenge"], SignInProtocol.Challenge(form["code_verifier"]));
        // Nothing listens any more.
        Assert.Throws<HttpRequestException>(() => run.Get(redirect));
    }

    [Fact]
    public void The_challenge_is_that_of_the_standards_example() =>
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", SignInProtocol.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));

    [Fact]
    public void A_refusal_by_the_user_is_a_cancel_and_one_by_the_service_an_error()
    {
        var run = new Run();
        var refused = run.Authorize(Request());
        var asked = run.Asked();
        Assert.Contains("Not signed in", run.Get($"{asked["redirect_uri"]}?error=access_denied&state={asked["state"]}").Body, StringComparison.Ordinal);
        Assert.Null(run.Wait(refused));

        var failed = run.Authorize(Request());
        asked = run.Asked();
        _ = run.Get($"{asked["redirect_uri"]}?error=invalid_scope&error_description=No+such+scope&state={asked["state"]}");
        var error = Assert.Throws<SignInException>(() => run.Wait(failed));
        Assert.Equal(("invalid_scope", "No such scope"), (error.Error, error.Message));
    }

    [Fact]
    public void It_can_be_given_up_and_gives_up_by_itself()
    {
        var run = new Run();
        using var stop = new CancellationTokenSource();
        var given = run.Platform.RunAsApp(() => run.App.SignInAsync(Request(), stop.Token));
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => run.Wait(given));
        Assert.Null(run.Wait(run.SignIn(Request() with { Timeout = TimeSpan.FromMilliseconds(50) })));
    }

    [Fact]
    public void The_apps_own_scheme_brings_the_answer_where_the_system_has_no_sign_in()
    {
        var run = new Run(new HeadlessOptions { UrlSchemes = ["com.example.app"] });
        var opened = new List<Uri>();
        run.App.UrlsOpened += opened.AddRange;
        var request = Request() with { RedirectUri = new Uri("com.example.app:/signed-in"), Issuer = "https://login.example.com" };
        var signing = run.Authorize(request);
        var state = run.Asked()["state"];
        // A link of the app's own, and an answer to another sign-in, go to the app as ever.
        run.Platform.OpenUrls(new Uri("com.example.app:/note/1"), new Uri("com.example.app:/signed-in?code=x&state=no"));
        Assert.Equal(2, opened.Count);
        Assert.False(signing.IsCompleted);
        run.Platform.OpenUrls(new Uri($"com.example.app:/signed-in?code=abc&state={state}&iss=https%3A%2F%2Flogin.example.com"));
        var code = run.Wait(signing)!;
        Assert.Equal(("abc", request.RedirectUri), (code.Code, code.RedirectUri));
        Assert.Equal(2, opened.Count);
        Assert.DoesNotContain("abc", code.ToString(), StringComparison.Ordinal);

        var undeclared = run.Authorize(request with { RedirectUri = new Uri("other.app:/x") });
        Assert.IsType<InvalidOperationException>(undeclared.Exception!.InnerException);
    }

    [Fact]
    public void The_systems_own_sign_in_is_used_where_there_is_one()
    {
        var run = new Run(new HeadlessOptions { HasBrowserSignIn = true });
        var system = run.Platform.BrowserSignIn!;
        var request = Request() with { RedirectUri = new Uri("com.example.app:/signed-in"), IsPrivate = true };
        var signing = run.Authorize(request);
        Assert.Empty(run.Platform.OpenedUrls);
        Assert.True(system.IsPrivate);
        var state = SignInProtocol.QueryValue(system.Url!.Query, "state");
        system.Answer(new Uri($"com.example.app:/signed-in?code=abc&state={state}"));
        Assert.Equal("abc", run.Wait(signing)!.Code);

        var cancelled = run.Authorize(request);
        system.Cancel();
        Assert.Null(run.Wait(cancelled));
        var forged = run.Authorize(request);
        system.Answer(new Uri("com.example.app:/signed-in?code=abc&state=no"));
        Assert.Throws<SignInException>(() => run.Wait(forged));
    }

    [Fact]
    public void Refreshing_keeps_the_refresh_token_unless_a_new_one_came()
    {
        var run = new Run();
        var (endpoint, _) = Service("200 OK", """{"access_token":"new","token_type":"Bearer","scope":"openid"}""");
        var tokens = run.Wait(run.Refresh(Request(endpoint), "rt"));
        Assert.Equal(("new", "rt", null), (tokens.AccessToken, tokens.RefreshToken, tokens.ExpiresAt));
        Assert.Equal(["openid"], tokens.Scopes);
        (endpoint, _) = Service("400 Bad Request", """{"error":"invalid_grant"}""");
        Assert.Equal("invalid_grant", Assert.Throws<SignInException>(() => run.Wait(run.Refresh(Request(endpoint), "rt"))).Error);
    }

    [Theory]
    [InlineData(200, "not json")]
    [InlineData(200, "[]")]
    [InlineData(200, """{"access_token":"\ud800","token_type":"bearer"}""")]
    [InlineData(200, "{}")]
    [InlineData(200, """{"access_token":"a","token_type":"mac"}""")]
    [InlineData(500, """{"access_token":"a","token_type":"bearer"}""")]
    public void An_answer_that_isnt_one_is_an_error(int status, string body) =>
        Assert.Throws<SignInException>(() => SignInProtocol.ReadTokens(Request(), status, Encoding.UTF8.GetBytes(body), DateTimeOffset.UnixEpoch));

    [Fact]
    public async Task Requests_that_would_give_codes_away_are_refused()
    {
        var run = new Run();
        await Assert.ThrowsAsync<ArgumentException>(() => run.SignIn(Request() with { AuthorizationEndpoint = new Uri("http://login.example.com/") }));
        await Assert.ThrowsAsync<ArgumentException>(() => run.SignIn(Request(new Uri("http://login.example.com/token"))));
        await Assert.ThrowsAsync<ArgumentException>(() => run.SignIn(Request() with { TokenEndpoint = null }));
        await Assert.ThrowsAsync<ArgumentException>(() => run.SignIn(Request() with { RedirectUri = new Uri("https://example.com/") }));
        await Assert.ThrowsAsync<ArgumentException>(() => run.SignIn(Request() with { LoopbackPath = "x" }));
    }
}
