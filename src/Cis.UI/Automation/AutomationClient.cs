using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Cis.UI.Automation;

/// <summary>
/// A connection to an app's <see cref="AutomationServer"/>: sends one request at a time and reads its reply, and
/// reads the events the connection subscribed to (<c>subscribe</c>), which come between replies.
/// <c>tools/Cis.Automate</c> is built on it, and tests use it to run walk scripts.
/// </summary>
public sealed class AutomationClient : IDisposable
{
    // Events kept for whoever reads them: past this many, the oldest go.
    private const int EventCapacity = 4096;

    private readonly Socket _socket;
    private readonly NetworkStream _stream;
    private readonly StreamReader _reader;
    private readonly Channel<string> _replies = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly Channel<AutomationEvent> _events = Channel.CreateBounded<AutomationEvent>(
        new BoundedChannelOptions(EventCapacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true });
    private readonly CancellationTokenSource _closing = new();
    private readonly Task _reading;
    private int _disposed;

    private AutomationClient(Socket socket)
    {
        _socket = socket;
        _stream = new NetworkStream(socket, ownsSocket: false);
        _reader = new StreamReader(_stream, new UTF8Encoding(false));
        _reading = Task.Run(ReadAsync);
    }

    /// <summary>Reads lines as they come: events to the events read, the rest (replies) to the requests that wait for them.</summary>
    private async Task ReadAsync()
    {
        try
        {
            while (await _reader.ReadLineAsync(_closing.Token).ConfigureAwait(false) is { } line)
            {
                if (AutomationEvent.TryParse(line) is { } received) _events.Writer.TryWrite(received);
                else _replies.Writer.TryWrite(line);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or SocketException)
        {
            // Closed by either side.
        }
        finally
        {
            _replies.Writer.TryComplete();
            _events.Writer.TryComplete();
        }
    }

    /// <summary>
    /// Connects to the server at <paramref name="socketPath"/>, trying again for up to <paramref name="wait"/> while
    /// nothing serves there yet (the app may still be starting); null if nothing did.
    /// </summary>
    public static async Task<AutomationClient?> ConnectAsync(string socketPath, TimeSpan wait, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(socketPath);
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellation).ConfigureAwait(false);
                return new AutomationClient(socket);
            }
            catch (SocketException)
            {
                socket.Dispose();
                if (clock.Elapsed >= wait) return null;
                await Task.Delay(100, cancellation).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Sends a request (a JSON object, on one line) and reads its reply.</summary>
    /// <exception cref="IOException">The app closed the connection: it quit or failed.</exception>
    public async Task<AutomationReply> SendAsync(string request, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Contains('\n', StringComparison.Ordinal)) throw new ArgumentException("A request is one line.", nameof(request));
        await _stream.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"), cancellation).ConfigureAwait(false);
        try
        {
            return AutomationReply.Parse(await _replies.Reader.ReadAsync(cancellation).ConfigureAwait(false));
        }
        catch (ChannelClosedException)
        {
            throw new IOException("The app closed the connection: it quit, or failed (see its output).");
        }
    }

    /// <summary>
    /// The next event the connection subscribed to, waiting for it; null once the connection closed. Events not read
    /// are kept, the last few thousand.
    /// </summary>
    public async Task<AutomationEvent?> ReadEventAsync(CancellationToken cancellation = default)
    {
        try
        {
            return await _events.Reader.ReadAsync(cancellation).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            return null;
        }
    }

    /// <summary>Closes the connection; again does nothing.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _closing.Cancel();
        try
        {
            _socket.Shutdown(SocketShutdown.Both);
        }
        catch (SocketException)
        {
            // The app closed it already.
        }
        _reader.Dispose();
        _stream.Dispose();
        _socket.Dispose();
        _ = _reading.ContinueWith(static (_, closing) => ((CancellationTokenSource)closing!).Dispose(), _closing, TaskScheduler.Default);
    }
}

/// <summary>An event <see cref="AutomationServer"/> sent on a connection that subscribed to it (see <c>subscribe</c>).</summary>
public sealed class AutomationEvent
{
    private AutomationEvent(string name, string json)
    {
        Name = name;
        Json = json;
    }

    /// <summary>What happened: "frames", "tree", "focus", "windows", or "dropped" (events lost, the client being slow).</summary>
    public string Name { get; }

    /// <summary>The event as it came: a JSON object with <c>"event"</c> and what it says.</summary>
    public string Json { get; }

    internal static AutomationEvent? TryParse(string line)
    {
        // Replies never have "event": only a line that does is one.
        if (!line.Contains("\"event\"", StringComparison.Ordinal)) return null;
        using var document = JsonDocument.Parse(line);
        return document.RootElement.TryGetProperty("event", out var name) && name.ValueKind == JsonValueKind.String
            ? new AutomationEvent(name.GetString()!, line)
            : null;
    }

    public override string ToString() => Json;
}

/// <summary>A reply of <see cref="AutomationServer"/>.</summary>
public sealed class AutomationReply
{
    private AutomationReply(string json, bool ok, string? text, string? error, bool? settled, string? frames)
    {
        FrameRequests = frames;
        Json = json;
        Ok = ok;
        Text = text;
        Error = error;
        Settled = settled;
    }

    /// <summary>The reply as it came: a JSON object.</summary>
    public string Json { get; }

    /// <summary>Whether the command did what it was asked.</summary>
    public bool Ok { get; }

    /// <summary>What the command says it did or found, for people and agents to read.</summary>
    public string? Text { get; }

    /// <summary>Why the command failed.</summary>
    public string? Error { get; }

    /// <summary>For a command that waits for the window to settle, whether it did in the time given.</summary>
    public bool? Settled { get; }

    /// <summary>
    /// When the window didn't settle, why it kept asking for frames (see <see cref="Window.DescribeFrameRequests"/>):
    /// what animates, the per-frame handlers, and what asked last.
    /// </summary>
    public string? FrameRequests { get; }

    internal static AutomationReply Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return new AutomationReply(
            json,
            root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True,
            root.TryGetProperty("text", out var text) ? text.GetString() : null,
            root.TryGetProperty("error", out var error) ? error.GetString() : null,
            root.TryGetProperty("settled", out var settled) ? settled.ValueKind == JsonValueKind.True : null,
            root.TryGetProperty("frames", out var frames) ? frames.GetString() : null);
    }

    public override string ToString() => Ok ? Text ?? Json : $"error: {Error}";
}
