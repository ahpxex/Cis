using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Cis.UI;

/// <summary>
/// The page the app serves on this machine while it waits for a sign-in in the browser (RFC 8252, 7.3): on 127.0.0.1
/// only, at a port the system gives, until the answer with the right state comes. Anything else that calls it (another
/// app of the user's, a page trying ports) is told there is nothing there, and doesn't end the wait.
/// </summary>
internal sealed class LoopbackRedirect : IDisposable
{
    private const int MaxHeadBytes = 16 << 10;
    // The browser may open connections it then doesn't use.
    private const int MaxConnections = 32;
    private static readonly TimeSpan s_readTime = TimeSpan.FromSeconds(10);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly BrowserSignInRequest _request;
    private readonly string _state;

    public LoopbackRedirect(BrowserSignInRequest request, string state)
    {
        _request = request;
        _state = state;
        _listener.Start();
        RedirectUri = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}{request.LoopbackPath}";
    }

    /// <summary>What the service sends the browser to.</summary>
    public string RedirectUri { get; }

    /// <summary>The query of the answer, once it came and the browser was given its page.</summary>
    public async Task<string> WaitAsync(CancellationToken cancellation)
    {
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var ending = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        using var slots = new SemaphoreSlim(MaxConnections);
        var accepting = AcceptAsync(answer, slots, ending.Token);
        try
        {
            return await answer.Task.WaitAsync(cancellation).ConfigureAwait(false);
        }
        finally
        {
            await ending.CancelAsync().ConfigureAwait(false);
            _listener.Stop();
            await accepting.ConfigureAwait(false);
        }
    }

    public void Dispose() => _listener.Dispose();

    // Ends, with every connection it took, once the wait does.
    private async Task AcceptAsync(TaskCompletionSource<string> answer, SemaphoreSlim slots, CancellationToken ending)
    {
        var serving = new List<Task>();
        try
        {
            while (true)
            {
                await slots.WaitAsync(ending).ConfigureAwait(false);
                var client = await _listener.AcceptTcpClientAsync(ending).ConfigureAwait(false);
                serving.RemoveAll(static task => task.IsCompleted);
                serving.Add(ServeAsync(client, answer, slots, ending));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Not a failure while it is ending; before, nothing can answer any more.
            if (!ending.IsCancellationRequested) _ = answer.TrySetException(new SignInException("The app can't listen for the browser's answer any more.", null, ex));
        }
        await Task.WhenAll(serving).ConfigureAwait(false);
    }

    private async Task ServeAsync(TcpClient client, TaskCompletionSource<string> answer, SemaphoreSlim slots, CancellationToken ending)
    {
        try
        {
            using (client)
            {
                using var late = CancellationTokenSource.CreateLinkedTokenSource(ending);
                late.CancelAfter(s_readTime);
                var stream = client.GetStream();
                if (await ReadTargetAsync(stream, late.Token).ConfigureAwait(false) is not { } target) return;
                var question = target.IndexOf('?', StringComparison.Ordinal);
                var path = question < 0 ? target : target[..question];
                var query = question < 0 ? "" : target[question..];
                if (path != _request.LoopbackPath || !SignInProtocol.Answers(query, _state))
                {
                    await WriteAsync(stream, "404 Not Found", "Nothing here.", late.Token).ConfigureAwait(false);
                    return;
                }
                var message = SignInProtocol.QueryValue(query, "code") is null ? _request.FailedMessage : _request.DoneMessage;
                try
                {
                    await WriteAsync(stream, "200 OK", message, late.Token).ConfigureAwait(false);
                }
                finally
                {
                    // The answer is here, whether or not the browser stayed for its page.
                    _ = answer.TrySetResult(query);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The connection went, or said nothing in time: others may come.
        }
        finally
        {
            slots.Release();
        }
    }

    /// <summary>The target of the GET request the connection brings; null for anything else.</summary>
    private static async Task<string?> ReadTargetAsync(NetworkStream stream, CancellationToken cancellation)
    {
        var buffer = new byte[MaxHeadBytes];
        var length = 0;
        while (buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8) < 0)
        {
            if (length == buffer.Length) return null;
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellation).ConfigureAwait(false);
            if (read == 0) return null;
            length += read;
        }
        var line = Encoding.ASCII.GetString(buffer, 0, buffer.AsSpan(0, length).IndexOf("\r\n"u8)).Split(' ');
        return line is ["GET", ['/', ..] target, "HTTP/1.1" or "HTTP/1.0"] ? target : null;
    }

    private static async Task WriteAsync(NetworkStream stream, string status, string message, CancellationToken cancellation)
    {
        var body = Encoding.UTF8.GetBytes($$"""
            <!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><meta name="color-scheme" content="light dark"><title>{{WebUtility.HtmlEncode(message)}}</title>
            <style>body{font:16px system-ui,sans-serif;display:grid;place-content:center;min-height:90vh;margin:0 24px;text-align:center}</style></head>
            <body><p>{{WebUtility.HtmlEncode(message)}}</p></body></html>
            """);
        // The address holds the code: it is kept nowhere and told no one.
        var head = $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n" +
            "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n" +
            "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cancellation).ConfigureAwait(false);
        await stream.WriteAsync(body, cancellation).ConfigureAwait(false);
        await stream.FlushAsync(cancellation).ConfigureAwait(false);
        stream.Socket.Shutdown(SocketShutdown.Send);
    }
}
