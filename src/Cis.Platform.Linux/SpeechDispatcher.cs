using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace Cis.Platform.Linux;

/// <summary>
/// A connection to Speech Dispatcher, the desktops' speech service, over its socket and its text protocol (SSIP): a
/// command a line, answered by lines that start with a three-digit code, the last with a space after it and those before
/// with a dash; events (codes from 700) come between answers. One thread uses it, but for <see cref="Post"/>.
/// </summary>
/// <remarks>
/// The socket is where <c>libspeechd</c> finds it: <c>SPEECHD_ADDRESS</c>, else the one in the user's runtime folder,
/// which systemd may start the service by. Where nothing listens the service is started as <c>libspeechd</c> starts it
/// (<c>speech-dispatcher --spawn</c>).
/// </remarks>
internal sealed class SpeechDispatcher : IDisposable
{
    private const string Program = "speech-dispatcher";

    /// <summary>How long an answer may take: a service that hangs fails the text rather than keep its thread.</summary>
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(10);

    /// <summary>How long a service just started may take to listen.</summary>
    private static readonly TimeSpan s_starting = TimeSpan.FromSeconds(5);

    private readonly Socket _socket;
    private readonly byte[] _buffer = new byte[4096];
    private readonly Queue<Reply> _events = new();
    private int _start;
    private int _end;

    private SpeechDispatcher(Socket socket) => _socket = socket;

    /// <summary>An answer or an event: its code, and the text of each of its lines.</summary>
    public readonly record struct Reply(int Code, IReadOnlyList<string> Lines);

    /// <summary>Whether the system has the service: it listens, or can be started.</summary>
    public static bool IsInstalled => EndPoint() is { } end && ((end is UnixDomainSocketEndPoint && File.Exists(end.ToString())) || end is not UnixDomainSocketEndPoint || LinuxPrograms.IsInstalled(Program));

    /// <summary>
    /// Where the service listens for <paramref name="address"/>, as <c>SPEECHD_ADDRESS</c> has it
    /// (<c>unix_socket:/path</c>, <c>inet_socket:host:port</c>), or without one in <paramref name="runtime"/>; null when
    /// neither says.
    /// </summary>
    internal static System.Net.EndPoint? EndPoint(string? address, string? runtime)
    {
        if (address is { Length: > 0 })
        {
            var parts = address.Split(':');
            switch (parts[0])
            {
                case "unix_socket" when parts.Length > 1 && parts[1].Length > 0:
                    return new UnixDomainSocketEndPoint(address["unix_socket:".Length..]);
                case "inet_socket":
                    var host = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : "127.0.0.1";
                    var port = parts.Length > 2 && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var given) ? given : 6560;
                    return new System.Net.DnsEndPoint(host, port);
            }
        }
        return runtime is { Length: > 0 } ? new UnixDomainSocketEndPoint(Path.Join(runtime, "speech-dispatcher", "speechd.sock")) : null;
    }

    private static System.Net.EndPoint? EndPoint() => EndPoint(Environment.GetEnvironmentVariable("SPEECHD_ADDRESS"), Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"));

    /// <summary>Connects, starting the service if it isn't there, and introduces the app.</summary>
    /// <exception cref="IOException">It can't be reached, or doesn't answer as it should.</exception>
    public static SpeechDispatcher Connect()
    {
        var end = EndPoint() ?? throw new IOException("Speech Dispatcher can't be found: XDG_RUNTIME_DIR isn't set.");
        Socket socket;
        try
        {
            socket = Open(end);
        }
        catch (SocketException) when (LinuxPrograms.Find(Program) is { } program)
        {
            socket = StartService(program, end);
        }
        catch (SocketException e)
        {
            throw new IOException($"Speech Dispatcher can't be reached: {e.Message}", e);
        }
        var speech = new SpeechDispatcher(socket);
        try
        {
            // user:client:component, none of which may hold a colon.
            var user = Environment.UserName.Replace(':', '_');
            var app = LinuxApp.Id.Replace(':', '_');
            speech.Request($"SET self CLIENT_NAME {user}:{app}:main");
            return speech;
        }
        catch
        {
            speech.Dispose();
            throw;
        }
    }

    private static Socket Open(System.Net.EndPoint end)
    {
        var socket = end is UnixDomainSocketEndPoint ? new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified) : new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.Connect(end);
            socket.ReceiveTimeout = (int)s_patience.TotalMilliseconds;
            socket.SendTimeout = (int)s_patience.TotalMilliseconds;
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static Socket StartService(string program, System.Net.EndPoint end)
    {
        var start = new System.Diagnostics.ProcessStartInfo(program, ["--spawn"]) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        try
        {
            using var process = System.Diagnostics.Process.Start(start);
            // It goes on by itself (a daemon) once it started.
            process?.WaitForExit(s_starting);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new IOException($"Speech Dispatcher can't be started: {e.Message}", e);
        }
        var deadline = Environment.TickCount64 + (long)s_starting.TotalMilliseconds;
        while (true)
        {
            try
            {
                return Open(end);
            }
            catch (SocketException e)
            {
                if (Environment.TickCount64 > deadline) throw new IOException($"Speech Dispatcher doesn't start: {e.Message}", e);
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>Sends <paramref name="command"/> and waits for its answer, keeping the events that come before it.</summary>
    /// <exception cref="IOException">It is refused, or the service is gone.</exception>
    public Reply Request(string command)
    {
        Post(command);
        var reply = Answer();
        return reply.Code < 300 ? reply : throw new IOException($"Speech Dispatcher refused {command.Split(' ')[0]}: {string.Join(' ', reply.Lines)}");
    }

    /// <summary><see cref="Request"/>, for a setting the service may not have: whether it took it.</summary>
    public bool TryRequest(string command)
    {
        Post(command);
        return Answer().Code < 300;
    }

    /// <summary>The answer to what was posted last; null when it is refused.</summary>
    public Reply? TryAnswer() => Answer() is { Code: < 300 } reply ? reply : null;

    private Reply Answer()
    {
        while (true)
        {
            var reply = Read() ?? throw new IOException("Speech Dispatcher closed the connection.");
            if (reply.Code < 700) return reply;
            _events.Enqueue(reply);
        }
    }

    /// <summary>Sends <paramref name="command"/> without waiting for its answer. Any thread.</summary>
    /// <exception cref="IOException">The service is gone.</exception>
    public void Post(string command)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(command + "\r\n");
            for (var sent = 0; sent < bytes.Length;) sent += _socket.Send(bytes, sent, bytes.Length - sent, SocketFlags.None);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            throw new IOException($"Speech Dispatcher is gone: {e.Message}", e);
        }
    }

    /// <summary>
    /// Has <paramref name="text"/> read, after what the connection was given before; events tell of it by the number
    /// returned.
    /// </summary>
    public string Speak(string text)
    {
        Request("SPEAK");
        // A line with a dot alone ends the text, so a dot that starts a line is doubled.
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var reply = Request(string.Join("\r\n", lines.Select(line => line.StartsWith('.') ? "." + line : line)) + "\r\n.");
        return reply.Lines.Count > 1 ? reply.Lines[0] : throw new IOException("Speech Dispatcher didn't number the text.");
    }

    /// <summary>The next event, or the answer to something posted, however long it takes; null once the connection is closed.</summary>
    public Reply? Next()
    {
        if (_events.TryDequeue(out var waiting)) return waiting;
        WaitAtMost(TimeSpan.Zero);
        try
        {
            return Read();
        }
        finally
        {
            WaitAtMost(s_patience);
        }
    }

    // How long an answer is waited for, zero without end. Another thread may close the connection at any moment: reading
    // it then says so.
    private void WaitAtMost(TimeSpan time)
    {
        try
        {
            _socket.ReceiveTimeout = (int)time.TotalMilliseconds;
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
        }
    }

    // A whole answer or event; null at the connection's end.
    private Reply? Read()
    {
        var lines = new List<string>();
        while (ReadLine() is { } line)
        {
            if (line.Length < 4 || !int.TryParse(line.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var code) || line[3] is not (' ' or '-'))
                throw new IOException($"Speech Dispatcher answered what isn't its protocol: {line}");
            lines.Add(line[4..]);
            if (line[3] == ' ') return new Reply(code, lines);
        }
        return null;
    }

    private string? ReadLine()
    {
        var line = new MemoryStream();
        while (true)
        {
            var have = _buffer.AsSpan(_start, _end - _start);
            var at = have.IndexOf((byte)'\n');
            line.Write(at < 0 ? have : have[..at]);
            _start = at < 0 ? _end : _start + at + 1;
            if (at >= 0) return Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length).TrimEnd('\r');
            try
            {
                _end = _socket.Receive(_buffer);
            }
            catch (SocketException e) when (e.SocketErrorCode is SocketError.TimedOut or SocketError.WouldBlock)
            {
                throw new IOException("Speech Dispatcher doesn't answer.", e);
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                return null;
            }
            _start = 0;
            if (_end == 0) return null;
        }
    }

    /// <summary>Closes the connection: what waits on it (<see cref="Next"/>) returns. Any thread.</summary>
    public void Dispose()
    {
        try
        {
            // Closing alone doesn't wake a thread that receives.
            _socket.Shutdown(SocketShutdown.Both);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            // Gone already.
        }
        _socket.Dispose();
    }
}
