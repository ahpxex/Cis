using System.Buffers;
using System.Diagnostics;
using System.Globalization;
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
    // One request at a time on the connection; the ids added to requests that have none.
    private readonly SemaphoreSlim _sending = new(1, 1);
    private long _lastId;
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

    /// <summary>
    /// Sends a request (a JSON object, on one line) and reads its reply. Callers may overlap: requests go one at a
    /// time, in the order they come. Each carries an <c>"id"</c> (one is added if it has none) and is answered by
    /// the reply with the same one, so a reply to a request whose caller stopped waiting (cancelled) is no one's.
    /// </summary>
    /// <exception cref="IOException">The app closed the connection: it quit or failed.</exception>
    public async Task<AutomationReply> SendAsync(string request, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Contains('\n', StringComparison.Ordinal)) throw new ArgumentException("A request is one line.", nameof(request));
        var (line, id) = WithId(request, Interlocked.Increment(ref _lastId));
        await _sending.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(line, cancellation).ConfigureAwait(false);
            while (true)
            {
                var reply = await _replies.Reader.ReadAsync(cancellation).ConfigureAwait(false);
                if (IdOf(reply) == id) return AutomationReply.Parse(reply);
                // The reply to an earlier request whose caller stopped waiting for it.
            }
        }
        catch (ChannelClosedException)
        {
            throw new IOException("The app closed the connection: it quit, or failed (see its output).");
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>
    /// The request as a line to send, with an id: its own, or <paramref name="next"/> added; and that id, as JSON text.
    /// A request that isn't a JSON object goes as it is (the server says what is wrong with it, in a reply with no id).
    /// </summary>
    private static (byte[] Line, string? Id) WithId(string request, long next)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(request);
        }
        catch (JsonException)
        {
            return (Encoding.UTF8.GetBytes(request + "\n"), null);
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (Encoding.UTF8.GetBytes(request + "\n"), null);
            if (root.TryGetProperty("id", out var own)) return (Encoding.UTF8.GetBytes(request + "\n"), own.GetRawText());
            var buffer = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteNumber("id", next);
                foreach (var property in root.EnumerateObject()) property.WriteTo(json);
                json.WriteEndObject();
            }
            buffer.Write("\n"u8);
            return (buffer.WrittenSpan.ToArray(), next.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>A reply's id, as JSON text; null if it has none.</summary>
    private static string? IdOf(string reply)
    {
        try
        {
            using var document = JsonDocument.Parse(reply);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("id", out var id) ? id.GetRawText() : null;
        }
        catch (JsonException)
        {
            return null;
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
        // _sending isn't disposed: a send still under way releases it as it fails, and a SemaphoreSlim whose wait
        // handle was never asked for holds nothing to free.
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

    /// <summary>
    /// What happened: "frames", "tree", "focus", "windows", "reload", "pick" (the element a <c>pick</c> got), or
    /// "dropped" (events lost, the client being slow).
    /// </summary>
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
