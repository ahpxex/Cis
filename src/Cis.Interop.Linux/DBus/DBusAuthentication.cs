using System.Globalization;
using System.Text;

namespace Cis.Interop.Linux;

/// <summary>
/// The client's side of the D-Bus authentication conversation, as lines in and lines out with no I/O of its own:
/// <c>AUTH EXTERNAL</c> with the user ID (the server checks it against the socket's credentials), then, if asked for,
/// <c>NEGOTIATE_UNIX_FD</c>, then <c>BEGIN</c>, after which the connection carries messages.
/// </summary>
/// <remarks>
/// The server's lines are untrusted: a line that isn't one of the answers the protocol allows at that point, or one
/// longer than <see cref="MaxLineLength"/>, ends the conversation with <see cref="DBusException"/>
/// (<see cref="DBusErrors.AuthFailed"/>).
/// </remarks>
internal sealed class DBusAuthentication
{
    /// <summary>The longest line accepted from the server (the reference implementation's limit).</summary>
    public const int MaxLineLength = 16384;

    private readonly bool _negotiateUnixFds;
    private State _state = State.WaitingForOk;

    /// <param name="userId">The user ID to authenticate as: the process's real one, which the server sees on the socket.</param>
    /// <param name="negotiateUnixFds">Whether to ask to pass file descriptors (only over a Unix socket).</param>
    public DBusAuthentication(uint userId, bool negotiateUnixFds)
    {
        _negotiateUnixFds = negotiateUnixFds;
        var hex = Convert.ToHexStringLower(Encoding.ASCII.GetBytes(userId.ToString(CultureInfo.InvariantCulture)));
        // The conversation opens with one NUL byte (which once carried credentials on some systems), then AUTH.
        InitialBytes = Encoding.ASCII.GetBytes("\0AUTH EXTERNAL " + hex + "\r\n");
    }

    /// <summary>What the client sends first.</summary>
    public byte[] InitialBytes { get; }

    /// <summary>The server's GUID, from its <c>OK</c>.</summary>
    public string? ServerGuid { get; private set; }

    /// <summary>Whether the server agreed to pass file descriptors.</summary>
    public bool UnixFdsAgreed { get; private set; }

    /// <summary>Whether the client has sent <c>BEGIN</c>: messages follow.</summary>
    public bool IsComplete => _state == State.Complete;

    /// <summary>
    /// Takes the server's next line (without its CR LF) and returns what to send back (with CR LF); after
    /// <c>BEGIN</c>, <see cref="IsComplete"/> is true.
    /// </summary>
    public byte[] Receive(ReadOnlySpan<byte> line)
    {
        if (line.Length > MaxLineLength) throw Failed("The server sent an overlong line.");
        foreach (var b in line)
            if (b is < 0x20 or > 0x7e) throw Failed("The server sent a line that isn't printable ASCII.");
        var text = Encoding.ASCII.GetString(line);
        var space = text.IndexOf(' ', StringComparison.Ordinal);
        var command = space < 0 ? text : text[..space];
        var argument = space < 0 ? "" : text[(space + 1)..];
        switch (_state)
        {
            case State.WaitingForOk when command == "OK":
                if (argument.Length != 32 || !argument.All(char.IsAsciiHexDigit)) throw Failed($"The server's OK has no valid GUID: \"{argument}\".");
                ServerGuid = argument;
                if (_negotiateUnixFds)
                {
                    _state = State.WaitingForAgreement;
                    return Line("NEGOTIATE_UNIX_FD");
                }
                _state = State.Complete;
                return Line("BEGIN");
            case State.WaitingForOk when command == "REJECTED":
                throw Failed(argument.Length == 0
                    ? "The server rejected the EXTERNAL mechanism and offers no other."
                    : $"The server rejected the EXTERNAL mechanism; it offers {argument}.");
            case State.WaitingForAgreement when command == "AGREE_UNIX_FD":
                UnixFdsAgreed = true;
                _state = State.Complete;
                return Line("BEGIN");
            case State.WaitingForAgreement when command == "ERROR":
                // The server can't pass descriptors (not a Unix socket, or it doesn't want to): carry on without.
                _state = State.Complete;
                return Line("BEGIN");
            case State.Complete:
                throw new InvalidOperationException("The conversation is over.");
            default:
                throw Failed(command == "ERROR"
                    ? $"The server answered with an error: {argument}"
                    : $"The server answered \"{text}\", which the protocol doesn't allow here.");
        }
    }

    private static byte[] Line(string command) => Encoding.ASCII.GetBytes(command + "\r\n");

    private static DBusException Failed(string message) => new(DBusErrors.AuthFailed, message);

    private enum State
    {
        WaitingForOk,
        WaitingForAgreement,
        Complete,
    }
}
