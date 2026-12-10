using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Cis.UI.Automation;

/// <summary>
/// A connection to an app's <see cref="AutomationServer"/>: sends one request at a time and reads its reply.
/// <c>tools/Cis.Automate</c> is built on it, and tests use it to run walk scripts.
/// </summary>
public sealed class AutomationClient : IDisposable
{
    private readonly Socket _socket;
    private readonly NetworkStream _stream;
    private readonly StreamReader _reader;

    private AutomationClient(Socket socket)
    {
        _socket = socket;
        _stream = new NetworkStream(socket, ownsSocket: false);
        _reader = new StreamReader(_stream, new UTF8Encoding(false));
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
        var line = await _reader.ReadLineAsync(cancellation).ConfigureAwait(false)
            ?? throw new IOException("The app closed the connection: it quit, or failed (see its output).");
        return AutomationReply.Parse(line);
    }

    public void Dispose()
    {
        _reader.Dispose();
        _stream.Dispose();
        _socket.Dispose();
    }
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
