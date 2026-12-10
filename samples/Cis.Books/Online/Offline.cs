namespace Cis.Books.Online;

/// <summary>
/// The network as it is to an app started with <c>--offline</c>: every request fails at once, as with no connection,
/// and nothing leaves the machine. Automated runs use it, so that driving the app never asks a book source for anything.
/// </summary>
public sealed class Offline : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromException<HttpResponseMessage>(new HttpRequestException("The app is offline: it was started with --offline."));
}
