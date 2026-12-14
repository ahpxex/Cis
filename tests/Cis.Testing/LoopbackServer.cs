using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Cis.Testing;

/// <summary>A request the server got: its path and its <c>Range</c> header's start, if it asked for one.</summary>
public sealed record LoopbackRequest(string Path, long? RangeFrom);

/// <summary>
/// What the server answers: a status, headers and a body, of which it may send only the first <see cref="CutAfter"/>
/// bytes before closing the connection (a connection that breaks), or the first <see cref="HoldAfter"/> before waiting
/// for <see cref="Release"/>.
/// </summary>
public sealed class LoopbackResponse
{
    public int Status { get; init; } = 200;

    public byte[] Body { get; init; } = [];

    /// <summary>Extra header lines (<c>Content-Range: …</c>).</summary>
    public IReadOnlyList<string> Headers { get; init; } = [];

    /// <summary>Whether <c>Content-Length</c> is sent; without it the body ends as the connection closes.</summary>
    public bool SendLength { get; init; } = true;

    /// <summary>The length the header claims, when it isn't the body's.</summary>
    public long? ClaimedLength { get; init; }

    public int? CutAfter { get; init; }

    public int? HoldAfter { get; init; }

    public Task Release { get; init; } = Task.CompletedTask;
}

/// <summary>
/// A minimal HTTP/1.1 server on the loopback interface, for tests of what downloads (the update client, an app checking
/// for updates): one request per connection, the answer chosen by the test, never the network. Hand-rolled rather than <c>HttpListener</c>, so a test can break a connection
/// partway through a body.
/// </summary>
public sealed class LoopbackServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;
    private readonly Func<LoopbackRequest, LoopbackResponse> _answer;

    public LoopbackServer(Func<LoopbackRequest, LoopbackResponse> answer)
    {
        _answer = answer;
        _listener.Start();
        Address = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/");
        _accepting = Accept();
    }

    public Uri Address { get; }

    public ConcurrentQueue<LoopbackRequest> Requests { get; } = new();

    /// <summary>A body that serves <paramref name="data"/> whole, or the range asked for.</summary>
    public static LoopbackResponse Serve(LoopbackRequest request, byte[] data, int? cutAfter = null)
    {
        if (request.RangeFrom is { } from)
        {
            if (from >= data.Length) return new LoopbackResponse { Status = 416, Headers = [$"Content-Range: bytes */{data.Length}"] };
            return new LoopbackResponse
            {
                Status = 206,
                Body = data[(int)from..],
                Headers = [$"Content-Range: bytes {from}-{data.Length - 1}/{data.Length}"],
                CutAfter = cutAfter,
            };
        }
        return new LoopbackResponse { Body = data, CutAfter = cutAfter };
    }

    private async Task Accept()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }
            _ = Task.Run(() => Handle(client));
        }
    }

    private async Task Handle(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var request = await ReadRequest(stream);
                if (request is null) return;
                Requests.Enqueue(request);
                var response = _answer(request);
                var head = new StringBuilder();
                head.Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {response.Status} {Reason(response.Status)}\r\n");
                head.Append("Connection: close\r\n");
                if (response.SendLength) head.Append(CultureInfo.InvariantCulture, $"Content-Length: {response.ClaimedLength ?? response.Body.Length}\r\n");
                foreach (var line in response.Headers) head.Append(line).Append("\r\n");
                head.Append("\r\n");
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), _stop.Token);
                var body = response.Body.AsMemory();
                if (response.CutAfter is { } cut) body = body[..Math.Min(cut, body.Length)];
                if (response.HoldAfter is { } hold && hold < body.Length)
                {
                    await stream.WriteAsync(body[..hold], _stop.Token);
                    await stream.FlushAsync(_stop.Token);
                    await response.Release.WaitAsync(_stop.Token);
                    body = body[hold..];
                }
                await stream.WriteAsync(body, _stop.Token);
                await stream.FlushAsync(_stop.Token);
                if (response.CutAfter is not null) client.Client.LingerState = new LingerOption(true, 0);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // The client went away, or the server is stopping.
            }
        }
    }

    private static async Task<LoopbackRequest?> ReadRequest(NetworkStream stream)
    {
        var buffer = new byte[16 * 1024];
        var length = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length));
            if (read == 0) return null;
            length += read;
            var text = Encoding.ASCII.GetString(buffer, 0, length);
            var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end < 0)
            {
                if (length == buffer.Length) return null;
                continue;
            }
            var lines = text[..end].Split("\r\n");
            var path = lines[0].Split(' ')[1];
            long? from = null;
            foreach (var line in lines.Skip(1))
            {
                if (!line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) continue;
                var value = line["Range:".Length..].Trim();
                // bytes=N-
                from = long.Parse(value["bytes=".Length..value.IndexOf('-', StringComparison.Ordinal)], CultureInfo.InvariantCulture);
            }
            return new LoopbackRequest(path, from);
        }
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        206 => "Partial Content",
        404 => "Not Found",
        416 => "Range Not Satisfiable",
        _ => "Status",
    };

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        try
        {
            await _accepting;
        }
        catch (OperationCanceledException)
        {
        }
        _stop.Dispose();
    }
}
