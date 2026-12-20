using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Cis.Interop.Linux.Tests;

/// <summary>
/// A connection over one end of a socket pair, the other end played by the test byte for byte: the authentication
/// conversation, messages both ways without a bus, and what the connection does with a peer that breaks the rules.
/// </summary>
public sealed class PeerTests
{
    private const string Guid = "00112233445566778899aabbccddeeff";

    private static readonly DBusInterfaceInfo s_echo = new("org.example.Echo", [new DBusMethodInfo("Echo", [new("text", "s")], [new("text", "s")])]);

    /// <summary>The server's end: reads what the client sends and answers as a script says.</summary>
    private sealed class Server(DBusSocket socket) : IDisposable
    {
        private readonly List<byte> _received = [];

        public DBusSocket Socket { get; } = socket;

        /// <summary>The next line the client sent, without its CR LF.</summary>
        public string ReadLine()
        {
            while (true)
            {
                var text = Encoding.ASCII.GetString([.. _received]);
                var end = text.IndexOf("\r\n", StringComparison.Ordinal);
                if (end >= 0)
                {
                    _received.RemoveRange(0, end + 2);
                    return text[..end];
                }
                Receive();
            }
        }

        public void WriteLine(string line) => Socket.Send(Encoding.ASCII.GetBytes(line + "\r\n"));

        /// <summary>Plays a server that accepts the client: OK, then agrees to pass descriptors.</summary>
        public void Accept()
        {
            Assert.Equal(0, Receive(1)[0]);
            Assert.StartsWith("AUTH EXTERNAL ", ReadLine(), StringComparison.Ordinal);
            WriteLine("OK " + Guid);
            Assert.Equal("NEGOTIATE_UNIX_FD", ReadLine());
            WriteLine("AGREE_UNIX_FD");
            Assert.Equal("BEGIN", ReadLine());
        }

        /// <summary>The next message the client sent.</summary>
        public DBusMessage ReadMessage()
        {
            while (_received.Count < DBusMessage.FixedHeaderLength) Receive();
            var length = DBusMessage.GetLength([.. _received[..DBusMessage.FixedHeaderLength]]);
            var bytes = Receive(length);
            return DBusMessage.Parse(bytes);
        }

        public void Dispose() => Socket.Dispose();

        private byte[] Receive(int count)
        {
            while (_received.Count < count) Receive();
            var bytes = _received[..count].ToArray();
            _received.RemoveRange(0, count);
            return bytes;
        }

        private void Receive()
        {
            var buffer = new byte[4096];
            var unixFds = new Queue<SafeFileHandle>();
            var received = Socket.Receive(buffer, unixFds);
            while (unixFds.Count > 0) unixFds.Dequeue().Dispose();
            if (received == 0) throw new InvalidOperationException("The client closed the connection.");
            _received.AddRange(buffer.AsSpan(0, received));
        }
    }

    private static async Task<(DBusConnection Client, Server Server)> ConnectAsync(SynchronizationContext? context = null)
    {
        var (clientEnd, serverEnd) = DBusSocket.Pair();
        var server = new Server(serverEnd);
        var connecting = DBusConnection.ConnectAsync(clientEnd, new DBusConnectionOptions { IsBus = false, Context = context });
        await Task.Run(server.Accept).Within();
        return (await connecting.Within(), server);
    }

    [Fact]
    public async Task A_peer_connection_authenticates_and_carries_calls_both_ways()
    {
        LinuxOnly.Require();
        var (client, server) = await ConnectAsync();
        using var _ = client;
        using var __ = server;
        Assert.False(client.IsBus);
        Assert.Null(client.UniqueName);
        Assert.Equal(Guid, client.ServerGuid);
        Assert.True(client.UnixFdsSupported);

        // The client calls the server, which answers by hand.
        var call = DBusMessageWriter.MethodCall(null, "/org/example/Echo", "org.example.Echo", "Echo", "s");
        call.WriteString("to the server");
        var answer = client.CallAsync(call, reply => reply.GetReader().ReadString(), cancellationToken: TestContext.Current.CancellationToken);
        using (var received = await Task.Run(server.ReadMessage).Within())
        {
            Assert.Equal("Echo", received.Member);
            Assert.Null(received.Destination);
            Assert.Equal("to the server", received.GetReader().ReadString());
            using var reply = DBusMessageWriter.MethodReturn(received.Serial, null, "s");
            reply.WriteString("from the server");
            server.Socket.Send(reply.ToArray(1));
        }
        Assert.Equal("from the server", await answer.Within());

        // The server calls an object the client exports.
        using var registration = client.RegisterObject("/org/example/Echo", DBusObject.Of(new TestInterface(s_echo, echo =>
        {
            var reply = echo.CreateReply("s");
            reply.WriteString(echo.GetReader().ReadString() + " echoed");
            echo.Reply(reply);
            return true;
        })));
        using (var request = DBusMessageWriter.MethodCall(null, "/org/example/Echo", "org.example.Echo", "Echo", "s"))
        {
            request.WriteString("to the client");
            server.Socket.Send(request.ToArray(7));
        }
        using var echoed = await Task.Run(server.ReadMessage).Within();
        Assert.Equal(DBusMessageType.MethodReturn, echoed.Type);
        Assert.Equal(7u, echoed.ReplySerial);
        Assert.Equal("to the client echoed", echoed.GetReader().ReadString());

        // A rule with a sender means nothing without a bus.
        await Assert.ThrowsAsync<ArgumentException>(() => client.AddMatchAsync(new DBusMatchRule { Sender = ":1.1" }, _ => { }, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Signals_from_a_peer_reach_subscriptions_without_a_bus()
    {
        LinuxOnly.Require();
        var (client, server) = await ConnectAsync();
        using var _ = client;
        using var __ = server;
        var heard = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = await client.AddMatchAsync(new DBusMatchRule { Member = "Said" }, signal => heard.TrySetResult(signal.GetReader().ReadString()), cancellationToken: TestContext.Current.CancellationToken).Within();
        using (var other = DBusMessageWriter.Signal("/a", "org.example.Echo", "Other", "s"))
        {
            other.WriteString("not this");
            server.Socket.Send(other.ToArray(1));
        }
        using (var said = DBusMessageWriter.Signal("/a", "org.example.Echo", "Said", "s"))
        {
            said.WriteString("this");
            server.Socket.Send(said.ToArray(2));
        }
        Assert.Equal("this", await heard.Task.Within());
    }

    [Fact]
    public async Task A_malformed_message_closes_the_connection()
    {
        LinuxOnly.Require();
        var (client, server) = await ConnectAsync();
        using var _ = client;
        using var __ = server;
        var disconnected = new TaskCompletionSource<DBusException>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Disconnected += reason => disconnected.TrySetResult(reason);
        var waiting = client.CallAsync(DBusMessageWriter.MethodCall(null, "/a", "a.b", "Wait"), cancellationToken: TestContext.Current.CancellationToken);
        // A boolean of 2.
        server.Socket.Send(RawMessage.Signal("b", RawMessage.Body(b => b.UInt32(2))));
        var reason = await disconnected.Task.Within();
        Assert.Equal(DBusErrors.Disconnected, reason.ErrorName);
        Assert.IsType<InvalidDBusMessageException>(reason.InnerException);
        var failed = await Assert.ThrowsAsync<DBusException>(() => waiting.Within());
        Assert.Equal(DBusErrors.Disconnected, failed.ErrorName);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task A_peer_that_closes_its_end_disconnects_the_connection()
    {
        LinuxOnly.Require();
        var (client, server) = await ConnectAsync();
        using var _ = client;
        var disconnected = new TaskCompletionSource<DBusException>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Disconnected += reason => disconnected.TrySetResult(reason);
        // Half a message, then the end.
        server.Socket.Send(RawMessage.Signal("s", RawMessage.Body(b => b.String("cut short"))).AsSpan(0, 20));
        server.Dispose();
        Assert.Equal(DBusErrors.Disconnected, (await disconnected.Task.Within()).ErrorName);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Messages_of_unknown_kinds_and_unasked_replies_are_ignored()
    {
        LinuxOnly.Require();
        var (client, server) = await ConnectAsync();
        using var _ = client;
        using var __ = server;
        server.Socket.Send(RawMessage.Message(9, f => RawMessage.SignalFields(f, ""), []));
        using (var stray = DBusMessageWriter.MethodReturn(1234, null, "s"))
        {
            stray.WriteString("nobody asked");
            server.Socket.Send(stray.ToArray(3));
        }
        // Still connected: a call goes through.
        var answer = client.CallAsync(DBusMessageWriter.MethodCall(null, "/a", "a.b", "Ping"), cancellationToken: TestContext.Current.CancellationToken);
        using var call = await Task.Run(server.ReadMessage).Within();
        using (var reply = DBusMessageWriter.MethodReturn(call.Serial, null))
        {
            server.Socket.Send(reply.ToArray(4));
        }
        await answer.Within();
        Assert.True(client.IsConnected);
    }

    [Theory]
    [InlineData("REJECTED EXTERNAL", DBusErrors.AuthFailed)]
    [InlineData("OK nonsense", DBusErrors.AuthFailed)]
    [InlineData("CLOSE", DBusErrors.AuthFailed)]
    public async Task A_server_that_refuses_the_client_fails_the_connect(string answer, string error)
    {
        LinuxOnly.Require();
        var (clientEnd, serverEnd) = DBusSocket.Pair();
        using var server = new Server(serverEnd);
        var connecting = DBusConnection.ConnectAsync(clientEnd, new DBusConnectionOptions { IsBus = false }, cancellationToken: TestContext.Current.CancellationToken);
        await Task.Run(() =>
        {
            server.ReadLine();
            if (answer == "CLOSE") server.Socket.Shutdown();
            else server.WriteLine(answer);
        }, cancellationToken: TestContext.Current.CancellationToken).Within();
        Assert.Equal(error, (await Assert.ThrowsAsync<DBusException>(() => connecting.Within())).ErrorName);
    }

    [Fact]
    public async Task A_server_that_never_answers_times_the_connect_out()
    {
        LinuxOnly.Require();
        var (clientEnd, serverEnd) = DBusSocket.Pair();
        using var server = new Server(serverEnd);
        var options = new DBusConnectionOptions { IsBus = false, AuthenticationTimeout = TimeSpan.FromMilliseconds(200) };
        Assert.Equal(DBusErrors.Timeout, (await Assert.ThrowsAsync<DBusException>(() => DBusConnection.ConnectAsync(clientEnd, options, cancellationToken: TestContext.Current.CancellationToken).Within())).ErrorName);

        // Canceling stops the conversation at once.
        var (clientEnd2, serverEnd2) = DBusSocket.Pair();
        using var server2 = new Server(serverEnd2);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DBusConnection.ConnectAsync(clientEnd2, new DBusConnectionOptions { IsBus = false }, cancellation.Token).Within());
    }

    [Fact]
    public async Task Without_descriptor_passing_agreed_messages_with_descriptors_are_refused()
    {
        LinuxOnly.Require();
        var (clientEnd, serverEnd) = DBusSocket.Pair();
        using var server = new Server(serverEnd);
        var connecting = DBusConnection.ConnectAsync(clientEnd, new DBusConnectionOptions { IsBus = false }, cancellationToken: TestContext.Current.CancellationToken);
        await Task.Run(() =>
        {
            server.ReadLine();
            server.WriteLine("OK " + Guid);
            Assert.Equal("NEGOTIATE_UNIX_FD", server.ReadLine());
            server.WriteLine("ERROR");
            Assert.Equal("BEGIN", server.ReadLine());
        }, cancellationToken: TestContext.Current.CancellationToken).Within();
        using var client = await connecting.Within();
        Assert.False(client.UnixFdsSupported);
        using var handle = new SafeFileHandle(0, ownsHandle: false);
        var call = DBusMessageWriter.MethodCall(null, "/a", "a.b", "Take", "h");
        call.WriteUnixFd(handle);
        Assert.Equal(DBusErrors.NotSupported, (await Assert.ThrowsAsync<DBusException>(() => client.CallAsync(call, cancellationToken: TestContext.Current.CancellationToken).Within())).ErrorName);
        Assert.True(client.IsConnected);
    }
}
