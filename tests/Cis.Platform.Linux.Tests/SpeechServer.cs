using System.Net.Sockets;
using System.Text;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Speech Dispatcher as the tests play it: its socket and protocol (SSIP), two synthesizers with their voices, and
/// reading that goes on only as the test says (<see cref="ReadWord"/>, <see cref="Finish"/>), silently.
/// </summary>
internal sealed class SpeechServer : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cis-speech-").FullName;
    private readonly Socket _listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly Lock _gate = new();
    private readonly List<string> _commands = [];
    private readonly List<Socket> _connections = [];
    private Socket? _reading;
    private string? _text;
    private int _messages;
    private volatile bool _stopped;

    public SpeechServer()
    {
        var path = Path.Combine(_folder, "speechd.sock");
        _listener.Bind(new UnixDomainSocketEndPoint(path));
        _listener.Listen();
        Address = "unix_socket:" + path;
        new Thread(Accept) { IsBackground = true, Name = "Test speech server" }.Start();
    }

    /// <summary>What <c>SPEECHD_ADDRESS</c> is for it.</summary>
    public string Address { get; }

    /// <summary>Whether it takes markup; one that doesn't is an older service.</summary>
    public bool TakesMarkup { get; init; } = true;

    /// <summary>What it was told, but for the texts.</summary>
    public IReadOnlyList<string> Commands
    {
        get
        {
            lock (_gate) return [.. _commands];
        }
    }

    /// <summary>The text it was last given to read, once it has it whole.</summary>
    public string? Text
    {
        get
        {
            lock (_gate) return _text;
        }
    }

    /// <summary>Comes to the mark <paramref name="number"/> in the text it reads.</summary>
    public void ReadWord(int number) => Tell(700, $"{number}", "INDEX MARK");

    /// <summary>Comes to the text's end.</summary>
    public void Finish() => Tell(702, null, "END");

    /// <summary>Goes away: every connection ends.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _stopped = true;
            foreach (var connection in _connections)
            {
                if (connection.Connected) connection.Shutdown(SocketShutdown.Both);
                connection.Dispose();
            }
            _connections.Clear();
        }
        _listener.Dispose();
    }

    public void Dispose()
    {
        Stop();
        Directory.Delete(_folder, recursive: true);
    }

    private void Accept()
    {
        try
        {
            while (true)
            {
                var connection = _listener.Accept();
                lock (_gate)
                {
                    if (_stopped)
                    {
                        connection.Dispose();
                        return;
                    }
                    _connections.Add(connection);
                }
                new Thread(() => Serve(connection)) { IsBackground = true, Name = "Test speech connection" }.Start();
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            // Stopped.
        }
    }

    private void Serve(Socket connection)
    {
        try
        {
            using var reader = new StreamReader(new NetworkStream(connection), Encoding.UTF8);
            var module = "one";
            while (reader.ReadLine() is { } command)
            {
                lock (_gate) _commands.Add(command);
                switch (command)
                {
                    case "LIST OUTPUT_MODULES":
                        Send(connection, "250-one", "250-two", "250-dummy", "250 OK MODULE LIST SENT");
                        break;
                    case "LIST SYNTHESIS_VOICES" when module == "one":
                        Send(connection, "249-Ann\ten-GB\tfemale1", "249-Bo\tzh\tnone", "249 OK VOICE LIST SENT");
                        break;
                    case "LIST SYNTHESIS_VOICES":
                        Send(connection, "249-Ann\tnone\tnone", "249 OK VOICE LIST SENT");
                        break;
                    case "SPEAK":
                        Send(connection, "230 OK RECEIVING DATA");
                        var text = new StringBuilder();
                        while (reader.ReadLine() is { } line && line != ".") text.Append(text.Length > 0 ? "\n" : "").Append(line.StartsWith("..", StringComparison.Ordinal) ? line[1..] : line);
                        lock (_gate)
                        {
                            _messages++;
                            _text = text.ToString();
                            _reading = connection;
                        }
                        Send(connection, $"225-{_messages}", "225 OK MESSAGE QUEUED");
                        Tell(701, null, "BEGIN");
                        break;
                    case "SET self SSML_MODE on" when !TakesMarkup:
                        Send(connection, "500 ERR INVALID COMMAND");
                        break;
                    default:
                        if (command.StartsWith("SET self OUTPUT_MODULE ", StringComparison.Ordinal)) module = command["SET self OUTPUT_MODULE ".Length..];
                        Send(connection, "200 OK");
                        break;
                }
            }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
        {
            // The client, or the server, is gone.
        }
    }

    // An event about the text being read: its number, the client's, and what more it carries.
    private void Tell(int code, string? more, string name)
    {
        lock (_gate)
        {
            if (_reading is not { } connection) throw new InvalidOperationException("Nothing is read.");
            Send(connection, [$"{code}-{_messages}", $"{code}-1", .. more is null ? Array.Empty<string>() : [$"{code}-{more}"], $"{code} {name}"]);
        }
    }

    private static void Send(Socket connection, params string[] lines) => connection.Send(Encoding.UTF8.GetBytes(string.Concat(lines.Select(line => line + "\r\n"))));
}
