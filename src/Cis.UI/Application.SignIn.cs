using Cis.Platform;

namespace Cis.UI;

public partial class Application
{
    // The sign-in waiting for a URL of the app's own scheme, and what its answer goes to.
    private (Uri Redirect, string State, TaskCompletionSource<string> Answer)? _signInRedirect;

    /// <summary>
    /// Signs the user in with a web service in their browser, where they may be signed in already and what they type
    /// stays between them and it (never in a <see cref="WebView"/>, which many services refuse, for good reason):
    /// OAuth 2's authorization code flow with PKCE, up to the tokens.
    /// </summary>
    /// <returns>The tokens; null when the user cancelled, or didn't come back in time.</returns>
    /// <exception cref="ArgumentException">Something in the request can't be (see its members).</exception>
    /// <exception cref="InvalidOperationException">The system has no browser to open, or another sign-in waits for the app's scheme (in the task).</exception>
    /// <exception cref="SignInException">The service refused, or couldn't be reached (in the task).</exception>
    /// <remarks>
    /// The browser says nothing of its window being closed: show a way to give up, which cancels
    /// <paramref name="cancellation"/>. When the user comes back from the browser, the app comes to the front if the
    /// system lets it.
    /// </remarks>
    public async Task<SignInTokens?> SignInAsync(BrowserSignInRequest request, CancellationToken cancellation = default)
    {
        SignInProtocol.Check(request);
        if (request.TokenEndpoint is null) throw new ArgumentException("The request names no token endpoint: use AuthorizeAsync where the app's server exchanges the code.", nameof(request));
        var time = Platform.Dispatcher.Time;
        if (await AuthorizeAsync(request, cancellation).ConfigureAwait(false) is not { } code) return null;
        return await SignInProtocol.ExchangeAsync(request,
            [
                new("grant_type", "authorization_code"),
                new("code", code.Code),
                new("redirect_uri", code.RedirectUri.OriginalString),
                new("code_verifier", code.Verifier),
            ], time, cancellation).ConfigureAwait(false);
    }

    /// <summary>The first half of <see cref="SignInAsync"/>, up to the code, for a service whose tokens the app's own server gets.</summary>
    /// <returns>The code and what to send with it; null when the user cancelled, or didn't come back in time.</returns>
    /// <inheritdoc cref="SignInAsync"/>
    public async Task<AuthorizationCode?> AuthorizeAsync(BrowserSignInRequest request, CancellationToken cancellation = default)
    {
        SignInProtocol.Check(request);
        var platform = Platform;
        platform.Dispatcher.VerifyAccess();
        var state = SignInProtocol.RandomText();
        var verifier = SignInProtocol.RandomText();
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        ending.CancelAfter(request.Timeout);
        string redirect;
        string? query;
        try
        {
            if (request.RedirectUri is not { } own)
            {
                using var loopback = new LoopbackRedirect(request, state);
                redirect = loopback.RedirectUri;
                OpenSignIn(platform, SignInProtocol.AuthorizationUrl(request, redirect, state, verifier));
                query = await loopback.WaitAsync(ending.Token).ConfigureAwait(false);
            }
            else
            {
                redirect = own.OriginalString;
                var url = SignInProtocol.AuthorizationUrl(request, redirect, state, verifier);
                query = platform.BrowserSignIn is { } system
                    ? (await system.SignInAsync((_windows.Find(static w => w.HasFocus) ?? _windows.Find(static w => w.View is not null))?.View, url, own.Scheme, request.IsPrivate, ending.Token).ConfigureAwait(false))?.Query
                    : await WaitForOwnSchemeAsync(platform, own, state, url, ending.Token).ConfigureAwait(false);
                if (query is null) return null;
                if (!SignInProtocol.Answers(query, state)) throw new SignInException("The answer isn't to this sign-in.");
            }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return null;
        }
        platform.Dispatcher.Post(() => _ = Activate());
        return SignInProtocol.ReadCode(request, query) is { } code ? new AuthorizationCode(code, verifier, new Uri(redirect)) : null;
    }

    /// <summary>Gets new tokens with the refresh token of earlier ones, which the user needn't be asked for.</summary>
    /// <returns>The new tokens, with the same refresh token where the service gave no new one: keep these in place of the old.</returns>
    /// <exception cref="SignInException">The service refused (<c>invalid_grant</c>: the user must sign in again), or couldn't be reached.</exception>
    public async Task<SignInTokens> RefreshSignInAsync(BrowserSignInRequest request, string refreshToken, CancellationToken cancellation = default)
    {
        SignInProtocol.Check(request);
        ArgumentException.ThrowIfNullOrEmpty(refreshToken);
        var tokens = await SignInProtocol.ExchangeAsync(request,
            [new("grant_type", "refresh_token"), new("refresh_token", refreshToken)], Platform.Dispatcher.Time, cancellation).ConfigureAwait(false);
        return tokens.RefreshToken is null ? tokens with { RefreshToken = refreshToken } : tokens;
    }

    /// <summary>Takes the answer to a sign-in out of the URLs the system gives the app.</summary>
    private IReadOnlyList<Uri> TakeSignInAnswer(IReadOnlyList<Uri> urls)
    {
        if (_signInRedirect is not { } waiting) return urls;
        for (var i = 0; i < urls.Count; i++)
        {
            var url = urls[i];
            if (!IsAt(url, waiting.Redirect) || !SignInProtocol.Answers(url.Query, waiting.State)) continue;
            _ = waiting.Answer.TrySetResult(url.Query);
            return [.. urls.Where((_, index) => index != i)];
        }
        return urls;

        static bool IsAt(Uri url, Uri redirect) =>
            url.Scheme == redirect.Scheme && string.Equals(url.Authority, redirect.Authority, StringComparison.OrdinalIgnoreCase) && url.AbsolutePath == redirect.AbsolutePath;
    }

    private async Task<string> WaitForOwnSchemeAsync(IPlatform platform, Uri redirect, string state, Uri url, CancellationToken cancellation)
    {
        if (!UrlSchemes.Contains(redirect.Scheme))
            throw new InvalidOperationException($"The app doesn't declare the scheme {redirect.Scheme}: (CisUrlScheme), so the browser's answer couldn't reach it.");
        if (_signInRedirect is not null) throw new InvalidOperationException("Another sign-in is waiting for its answer.");
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _signInRedirect = (redirect, state, answer);
        try
        {
            OpenSignIn(platform, url);
            return await answer.Task.WaitAsync(cancellation).ConfigureAwait(false);
        }
        finally
        {
            platform.Dispatcher.Post(() =>
            {
                if (_signInRedirect?.Answer == answer) _signInRedirect = null;
            });
        }
    }

    private static void OpenSignIn(IPlatform platform, Uri url)
    {
        if (!platform.OpenUrl(url)) throw new InvalidOperationException("The system has no browser to sign in with.");
    }
}
