using System.Buffers;
using Microsoft.Win32.SafeHandles;

namespace Cis.Interop.Linux;

/// <summary>Reads a method's reply (a <see cref="DBusMessageType.MethodReturn"/>) into what the call returns; the message is disposed after.</summary>
internal delegate T DBusReplyReader<T>(DBusMessage reply);

/// <summary>Handles a signal a subscription matched; the message is valid until it returns.</summary>
internal delegate void DBusSignalHandler(DBusMessage signal);

/// <summary>How a <see cref="DBusConnection"/> connects and delivers.</summary>
internal sealed class DBusConnectionOptions
{
    /// <summary>
    /// Where replies, signals and incoming calls are delivered, in the order they arrived: posted to this context (a
    /// UI thread's dispatcher), or, when null, run on the connection's reader thread, where a handler must not wait
    /// for another reply (it would wait for itself).
    /// </summary>
    public SynchronizationContext? Context { get; init; }

    /// <summary>Whether the other end is a message bus (sends <c>Hello</c>, routes by name) rather than a single peer.</summary>
    public bool IsBus { get; init; } = true;

    /// <summary>How long the server may take to authenticate the connection.</summary>
    public TimeSpan AuthenticationTimeout { get; init; } = TimeSpan.FromSeconds(25);

    /// <summary>Whether to ask to pass file descriptors.</summary>
    public bool NegotiateUnixFds { get; init; } = true;
}

/// <summary>
/// A connection to a D-Bus message bus (or a peer), speaking the protocol itself over a Unix socket: method calls with
/// replies as tasks, messages without replies, signals with match rules, objects exported for others to call, and
/// passing file descriptors.
/// </summary>
/// <remarks>
/// <para>
/// A thread of its own reads the socket. Each message it receives is checked whole before anything sees it; a
/// malformed one (which a bus never forwards) means the other end can't be trusted, so the connection closes. What
/// arrives is delivered on <see cref="DBusConnectionOptions.Context"/> in order: a reply completes its call's task
/// (after the call's reply reader runs there), signals go to the subscriptions whose rules match, calls to the
/// registered objects. An exception a handler throws isn't caught: it ends the context's callback (or the reader
/// thread), as any exception in the application's code does.
/// </para>
/// <para>
/// Messages can be sent from any thread; each is written whole before the next. When the connection closes, by
/// <see cref="Dispose"/> or because the other end went away, calls waiting for replies fail with
/// <see cref="DBusErrors.Disconnected"/>, as do later sends, and <see cref="Disconnected"/> is raised once.
/// </para>
/// </remarks>
internal sealed partial class DBusConnection : IDisposable
{
    public const string BusName = "org.freedesktop.DBus";
    public const string BusPath = "/org/freedesktop/DBus";
    public const string BusInterface = "org.freedesktop.DBus";

    /// <summary>The receive buffer's ordinary size; it grows for a larger message while its bytes arrive and shrinks back after.</summary>
    private const int ReceiveBufferLength = 64 * 1024;

    /// <summary>How many received descriptors may wait for the messages they come with.</summary>
    private const int MaxQueuedUnixFds = 4 * Libc.SCM_MAX_FD;

    private static readonly SendOrPostCallback s_deliver = Deliver;

    private readonly DBusSocket _socket;
    private readonly DBusConnectionOptions _options;
    private readonly Lock _writeLock = new();
    private readonly Lock _stateLock = new();
    private readonly Dictionary<uint, PendingCall> _pending = [];
    private readonly Thread _reader;
    private byte[]? _leftover;
    private uint _serial;
    private bool _closed;
    private bool _disposed;
    private bool _started;
    private DBusException? _closeReason;

    private DBusConnection(Handshake handshake, DBusConnectionOptions options)
    {
        _socket = handshake.Socket;
        _options = options;
        _leftover = handshake.Leftover;
        ServerGuid = handshake.ServerGuid;
        UnixFdsSupported = handshake.UnixFds;
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "D-Bus reader" };
    }

    /// <summary>The connection's unique name on the bus (<c>:1.42</c>); null on a peer-to-peer connection.</summary>
    public string? UniqueName { get; private set; }

    /// <summary>The server's GUID, from authentication.</summary>
    public string ServerGuid { get; }

    /// <summary>Whether the connection can pass file descriptors.</summary>
    public bool UnixFdsSupported { get; }

    /// <summary>Whether the other end is a message bus.</summary>
    public bool IsBus => _options.IsBus;

    /// <summary>Where deliveries run; null for the reader thread.</summary>
    public SynchronizationContext? Context => _options.Context;

    /// <summary>Whether the connection is still open.</summary>
    public bool IsConnected => !Volatile.Read(ref _closed);

    /// <summary>Raised once, on the delivery context, when the connection closes, with why.</summary>
    public event Action<DBusException>? Disconnected;

    /// <summary>Connects to the session bus (<see cref="DBusAddress.SessionBusAddress"/>).</summary>
    public static Task<DBusConnection> ConnectSessionBusAsync(DBusConnectionOptions? options = null, CancellationToken cancellationToken = default)
    {
        var address = DBusAddress.SessionBusAddress();
        return address is null
            ? Task.FromException<DBusConnection>(new DBusException(DBusErrors.NoServer, "There is no session bus: DBUS_SESSION_BUS_ADDRESS isn't set and XDG_RUNTIME_DIR has no bus socket."))
            : ConnectAsync(address, options, cancellationToken);
    }

    /// <summary>Connects to the system bus (<see cref="DBusAddress.SystemBusAddress"/>).</summary>
    public static Task<DBusConnection> ConnectSystemBusAsync(DBusConnectionOptions? options = null, CancellationToken cancellationToken = default) =>
        ConnectAsync(DBusAddress.SystemBusAddress(), options, cancellationToken);

    /// <summary>
    /// Connects to the first entry of <paramref name="address"/> that accepts a connection, authenticates and, for a
    /// bus, says <c>Hello</c>. Fails with <see cref="DBusException"/>: <see cref="DBusErrors.BadAddress"/>,
    /// <see cref="DBusErrors.NoServer"/>, <see cref="DBusErrors.AuthFailed"/>, ...
    /// </summary>
    public static async Task<DBusConnection> ConnectAsync(string address, DBusConnectionOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new();
        var entries = DBusAddress.Parse(address);
        var handshake = await Task.Run(() => ConnectAndAuthenticate(entries, options, cancellationToken), cancellationToken).ConfigureAwait(false);
        return await StartAsync(handshake, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Authenticates over <paramref name="socket"/>, already connected (one end of <see cref="DBusSocket.Pair"/>), which the connection then owns.</summary>
    internal static async Task<DBusConnection> ConnectAsync(DBusSocket socket, DBusConnectionOptions options, CancellationToken cancellationToken = default)
    {
        Handshake handshake;
        try
        {
            handshake = await Task.Run(() => Authenticate(socket, options, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        return await StartAsync(handshake, options, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends <paramref name="call"/> (a method call, which this takes and disposes) and completes with what
    /// <paramref name="readReply"/> reads from the reply, run on the delivery context. Fails with
    /// <see cref="DBusException"/>: the error the callee answered with, <see cref="DBusErrors.InvalidArgs"/> when
    /// the reply isn't what <paramref name="readReply"/> expects (it threw <see cref="InvalidDBusMessageException"/>),
    /// or <see cref="DBusErrors.Disconnected"/>; canceled by <paramref name="cancellationToken"/> (a reply that comes
    /// after is dropped).
    /// </summary>
    public Task<T> CallAsync<T>(DBusMessageWriter call, DBusReplyReader<T> readReply, CancellationToken cancellationToken = default) =>
        Call(call, readReply, PendingCall.Mode.Context, cancellationToken);

    /// <summary>As <see cref="CallAsync{T}"/>, for a call whose reply carries nothing the caller needs.</summary>
    public Task CallAsync(DBusMessageWriter call, CancellationToken cancellationToken = default) =>
        Call(call, static _ => true, PendingCall.Mode.Context, cancellationToken);

    /// <summary>
    /// As <see cref="CallAsync{T}"/>, but <paramref name="readReply"/> runs on the reader thread as the reply is read,
    /// before any later message is handled: for the connection's own bookkeeping, which must happen in order (and
    /// must not wait on the delivery context).
    /// </summary>
    internal Task<T> CallInlineAsync<T>(DBusMessageWriter call, DBusReplyReader<T> readReply, bool readErrors = false, CancellationToken cancellationToken = default) =>
        Call(call, readReply, readErrors ? PendingCall.Mode.InlineWithErrors : PendingCall.Mode.Inline, cancellationToken);

    /// <summary>
    /// Sends <paramref name="message"/> (which this takes and disposes) without waiting for anything: a signal, a
    /// reply, or a call that wants no reply (marked so). Throws <see cref="DBusException"/>
    /// (<see cref="DBusErrors.Disconnected"/>) when the connection has closed.
    /// </summary>
    public void Send(DBusMessageWriter message)
    {
        ArgumentNullException.ThrowIfNull(message);
        try
        {
            if (message.MessageType == DBusMessageType.MethodCall) message.Flags |= DBusMessageFlags.NoReplyExpected;
            SendCore(message, pending: null);
        }
        finally
        {
            message.Dispose();
        }
    }

    /// <summary>As <see cref="Send"/>, but returns false rather than throwing when the connection has closed.</summary>
    internal bool TrySend(DBusMessageWriter message)
    {
        try
        {
            Send(message);
            return true;
        }
        catch (DBusException exception) when (exception.ErrorName == DBusErrors.Disconnected)
        {
            return false;
        }
    }

    /// <summary>
    /// Closes the connection: wakes the reader thread and waits for it to finish (unless called on it), which fails
    /// the calls still waiting. Deliveries already posted to the context still run, but signals and calls among them
    /// are dropped.
    /// </summary>
    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
            _closeReason ??= new DBusException(DBusErrors.Disconnected, "The connection was closed.");
        }
        _socket.Shutdown();
        if (!_started)
        {
            Close();
            return;
        }
        if (Thread.CurrentThread != _reader) _reader.Join();
    }

    private Task<T> Call<T>(DBusMessageWriter call, DBusReplyReader<T> readReply, PendingCall.Mode mode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        PendingCall<T>? pending = null;
        try
        {
            ArgumentNullException.ThrowIfNull(readReply);
            if (call.MessageType != DBusMessageType.MethodCall) throw new ArgumentException("Only method calls have replies to wait for.", nameof(call));
            if ((call.Flags & DBusMessageFlags.NoReplyExpected) != 0) throw new ArgumentException("The call says it wants no reply; send it with Send.", nameof(call));
            if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<T>(cancellationToken);
            pending = new PendingCall<T>(this, readReply, mode, call.Interface, call.Member!, cancellationToken);
            SendCore(call, pending);
            // Registered after the call is pending, so a cancellation takes it back out.
            pending.WatchCancellation();
            return pending.Task;
        }
        catch (DBusException exception)
        {
            return Task.FromException<T>(exception);
        }
        finally
        {
            call.Dispose();
        }
    }

    private void SendCore(DBusMessageWriter message, PendingCall? pending)
    {
        lock (_writeLock)
        {
            if (Volatile.Read(ref _closed)) throw Closed();
            if (message.UnixFds.Count > 0 && !UnixFdsSupported)
                throw new DBusException(DBusErrors.NotSupported, "The connection can't pass file descriptors: the other end didn't agree to.");
            var serial = NextSerial();
            var header = message.WriteHeader(serial);
            if (pending is not null)
            {
                lock (_stateLock)
                {
                    if (_closed) throw Closed();
                    pending.Serial = serial;
                    _pending.Add(serial, pending);
                }
            }
            try
            {
                _socket.Send(header, message.Body, message.UnixFds);
            }
            catch (DBusException exception)
            {
                if (pending is not null) RemovePending(pending);
                // The socket is broken: close the connection, which fails everything else waiting.
                lock (_stateLock) _closeReason ??= exception;
                _socket.Shutdown();
                throw;
            }
        }
    }

    /// <summary>The next serial number (never 0, and never one a call is still waiting on). Called under the write lock.</summary>
    private uint NextSerial()
    {
        while (true)
        {
            var serial = ++_serial;
            if (serial == 0) continue;
            lock (_stateLock)
                if (!_pending.ContainsKey(serial)) return serial;
        }
    }

    private void RemovePending(PendingCall pending)
    {
        lock (_stateLock)
        {
            if (_pending.TryGetValue(pending.Serial, out var current) && current == pending) _pending.Remove(pending.Serial);
        }
    }

    private DBusException Closed()
    {
        var reason = _closeReason;
        return new DBusException(DBusErrors.Disconnected, reason is null ? "The connection is closed." : $"The connection is closed: {reason.ErrorMessage}", reason);
    }

    private static async Task<DBusConnection> StartAsync(Handshake handshake, DBusConnectionOptions options, CancellationToken cancellationToken)
    {
        var connection = new DBusConnection(handshake, options);
        connection._started = true;
        connection._reader.Start();
        if (!options.IsBus) return connection;
        try
        {
            var hello = DBusMessageWriter.MethodCall(BusName, BusPath, BusInterface, "Hello");
            // Read on the reader thread, so the name is known before anything after the reply is handled.
            await connection.CallInlineAsync(hello, reply =>
            {
                reply.ExpectSignature("s");
                connection.UniqueName = reply.GetReader().ReadString();
                return true;
            }, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
        return connection;
    }

    private static Handshake ConnectAndAuthenticate(IReadOnlyList<DBusAddress> entries, DBusConnectionOptions options, CancellationToken cancellationToken)
    {
        DBusException? failure = null;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DBusSocket socket;
            try
            {
                socket = DBusSocket.Connect(entry);
            }
            catch (DBusException exception)
            {
                failure = exception;
                continue;
            }
            try
            {
                return Authenticate(socket, options, cancellationToken);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        throw failure ?? new DBusException(DBusErrors.NoServer, "The address has no entry to connect to.");
    }

    /// <summary>The authentication conversation, on a pool thread: blocking reads, each waiting no longer than the time left.</summary>
    private static Handshake Authenticate(DBusSocket socket, DBusConnectionOptions options, CancellationToken cancellationToken)
    {
        var authentication = new DBusAuthentication(Libc.getuid(), options.NegotiateUnixFds);
        // Canceling stops the socket, which ends a wait or read at once.
        using var registration = cancellationToken.Register(static state => ((DBusSocket)state!).Shutdown(), socket);
        var deadline = Environment.TickCount64 + (long)options.AuthenticationTimeout.TotalMilliseconds;
        var buffer = new byte[256];
        var length = 0;
        var unixFds = new Queue<SafeFileHandle>();
        try
        {
            socket.Send(authentication.InitialBytes);
            while (!authentication.IsComplete)
            {
                int lineEnd;
                while ((lineEnd = buffer.AsSpan(0, length).IndexOf("\r\n"u8)) < 0)
                {
                    if (length > DBusAuthentication.MaxLineLength) throw new DBusException(DBusErrors.AuthFailed, "The server sent an overlong line.");
                    if (length == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2);
                    var left = deadline - Environment.TickCount64;
                    if (left <= 0) throw new DBusException(DBusErrors.Timeout, $"The server didn't authenticate the connection within {options.AuthenticationTimeout.TotalSeconds:0.#} seconds.");
                    if (!socket.WaitReadable((int)Math.Min(left, int.MaxValue))) continue;
                    var received = socket.Receive(buffer.AsSpan(length), unixFds);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (received == 0) throw new DBusException(DBusErrors.AuthFailed, "The server closed the connection while authenticating it.");
                    if (unixFds.Count > 0) throw new DBusException(DBusErrors.AuthFailed, "The server sent file descriptors while authenticating.");
                    length += received;
                }
                var reply = authentication.Receive(buffer.AsSpan(0, lineEnd));
                buffer.AsSpan(lineEnd + 2, length - lineEnd - 2).CopyTo(buffer);
                length -= lineEnd + 2;
                socket.Send(reply);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new Handshake(socket, authentication.ServerGuid!, authentication.UnixFdsAgreed, buffer.AsSpan(0, length).ToArray());
        }
        catch (InvalidDBusMessageException exception)
        {
            throw new DBusException(DBusErrors.AuthFailed, exception.Message, exception);
        }
        finally
        {
            while (unixFds.Count > 0) unixFds.Dequeue().Dispose();
        }
    }

    private void ReadLoop()
    {
        var unixFds = new Queue<SafeFileHandle>();
        var buffer = ArrayPool<byte>.Shared.Rent(ReceiveBufferLength);
        var start = 0;
        var end = 0;
        if (_leftover is { Length: > 0 } leftover)
        {
            if (leftover.Length > buffer.Length)
            {
                ArrayPool<byte>.Shared.Return(buffer);
                buffer = ArrayPool<byte>.Shared.Rent(leftover.Length);
            }
            leftover.CopyTo(buffer, 0);
            end = leftover.Length;
        }
        _leftover = null;
        DBusException? failure = null;
        try
        {
            while (true)
            {
                DBusMessage? message;
                try
                {
                    message = NextMessage(ref buffer, ref start, ref end, unixFds);
                }
                catch (InvalidDBusMessageException exception)
                {
                    failure = new DBusException(DBusErrors.Disconnected, $"The connection received a malformed message and was closed: {exception.Message}", exception);
                    break;
                }
                catch (DBusException exception)
                {
                    failure = exception;
                    break;
                }
                if (message is null)
                {
                    failure = new DBusException(DBusErrors.Disconnected, "The other end closed the connection.");
                    break;
                }
                // Outside the try: an exception from a handler run here is the application's, not a broken connection.
                Dispatch(message);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            while (unixFds.Count > 0) unixFds.Dequeue().Dispose();
            lock (_stateLock) _closeReason ??= failure;
            Close();
        }
    }

    /// <summary>
    /// The next whole message, reading as much as it takes; null when the other end has closed. The buffer grows
    /// toward a large message's length only as its bytes arrive, so a length alone can't make it allocate.
    /// </summary>
    private DBusMessage? NextMessage(ref byte[] buffer, ref int start, ref int end, Queue<SafeFileHandle> unixFds)
    {
        while (true)
        {
            var available = end - start;
            var needed = DBusMessage.FixedHeaderLength;
            if (available >= needed)
            {
                needed = DBusMessage.GetLength(buffer.AsSpan(start, DBusMessage.FixedHeaderLength));
                if (available >= needed)
                {
                    var bytes = ArrayPool<byte>.Shared.Rent(needed);
                    buffer.AsSpan(start, needed).CopyTo(bytes);
                    start += needed;
                    if (start == end)
                    {
                        start = end = 0;
                        if (buffer.Length > ReceiveBufferLength)
                        {
                            ArrayPool<byte>.Shared.Return(buffer);
                            buffer = ArrayPool<byte>.Shared.Rent(ReceiveBufferLength);
                        }
                    }
                    return DBusMessage.Parse(bytes, needed, UnixFdsSupported ? unixFds : null);
                }
            }
            if (start > 0 && buffer.Length - start < needed)
            {
                buffer.AsSpan(start, available).CopyTo(buffer);
                start = 0;
                end = available;
            }
            if (end == buffer.Length)
            {
                var larger = ArrayPool<byte>.Shared.Rent(Math.Min(needed, buffer.Length * 2));
                buffer.AsSpan(0, end).CopyTo(larger);
                ArrayPool<byte>.Shared.Return(buffer);
                buffer = larger;
            }
            var received = _socket.Receive(buffer.AsSpan(end), unixFds);
            if (received == 0) return null;
            end += received;
            if (unixFds.Count > MaxQueuedUnixFds) throw new InvalidDBusMessageException("The other end sent more file descriptors than its messages carry.");
        }
    }

    /// <summary>Hands a received message on; on the reader thread.</summary>
    private void Dispatch(DBusMessage message)
    {
        switch (message.Type)
        {
            case DBusMessageType.MethodReturn or DBusMessageType.Error:
                PendingCall? pending;
                lock (_stateLock) _pending.Remove(message.ReplySerial, out pending);
                if (pending is null)
                {
                    // A reply to a call that was canceled, or that nobody made.
                    message.Dispose();
                    return;
                }
                if (pending.RunsInline) pending.Complete(message);
                else Deliver(message, pending);
                return;
            case DBusMessageType.Signal:
                TrackNameOwner(message);
                var target = MatchSubscriptions(message);
                if (target is null) message.Dispose();
                else Deliver(message, target);
                return;
            case DBusMessageType.MethodCall:
                Deliver(message, this);
                return;
            default:
                // A kind of message added after this was written: ignored, as the specification says.
                message.Dispose();
                return;
        }
    }

    private void Deliver(DBusMessage message, object target)
    {
        message.DeliveryTarget = target;
        if (Context is { } context) context.Post(s_deliver, message);
        else Deliver(message);
    }

    private static void Deliver(object? state)
    {
        var message = (DBusMessage)state!;
        switch (message.DeliveryTarget)
        {
            case PendingCall pending:
                pending.Complete(message);
                break;
            case SignalSubscription subscription:
                try
                {
                    subscription.Invoke(message);
                }
                finally
                {
                    message.Dispose();
                }
                break;
            case SignalSubscription[] subscriptions:
                try
                {
                    foreach (var subscription in subscriptions) subscription.Invoke(message);
                }
                finally
                {
                    message.Dispose();
                }
                break;
            case DBusConnection connection:
                connection.DispatchCall(message);
                break;
        }
    }

    /// <summary>The reader thread's last act: fails what still waits, closes the socket and says the connection closed.</summary>
    private void Close()
    {
        PendingCall[] pending;
        DBusException reason;
        lock (_stateLock)
        {
            if (_closed) return;
            Volatile.Write(ref _closed, true);
            reason = _closeReason ??= new DBusException(DBusErrors.Disconnected, "The connection was closed.");
            pending = [.. _pending.Values];
            _pending.Clear();
        }
        foreach (var call in pending)
            call.Fail(new DBusException(DBusErrors.Disconnected, $"The connection closed before the reply came: {reason.ErrorMessage}", reason));
        // Wait for a send in progress (which fails now that the socket is shut down) before closing it.
        lock (_writeLock) _socket.Dispose();
        if (Disconnected is null) return;
        if (Context is { } context) context.Post(static state => ((DBusConnection)state!).RaiseDisconnected(), this);
        else RaiseDisconnected();
    }

    private void RaiseDisconnected() => Disconnected?.Invoke(_closeReason!);

    /// <summary>What authentication leaves: the socket, what the server said, and any bytes read past the last line.</summary>
    private sealed record Handshake(DBusSocket Socket, string ServerGuid, bool UnixFds, byte[] Leftover);

    /// <summary>A call waiting for its reply.</summary>
    private abstract class PendingCall(DBusConnection connection, PendingCall.Mode mode, string? @interface, string member, CancellationToken cancellationToken)
    {
        public enum Mode
        {
            /// <summary>The reply is read on the delivery context.</summary>
            Context,

            /// <summary>The reply is read on the reader thread, as it arrives.</summary>
            Inline,

            /// <summary>Inline, and the reply reader also reads errors.</summary>
            InlineWithErrors,
        }

        private CancellationTokenRegistration _registration;

        protected DBusConnection Connection { get; } = connection;

        protected CancellationToken CancellationToken { get; } = cancellationToken;

        protected Mode ReadMode { get; } = mode;

        public uint Serial { get; set; }

        public bool RunsInline => ReadMode != Mode.Context;

        /// <summary>The method, for messages: <c>org.example.Interface.Method</c>.</summary>
        protected string Method => @interface is null ? member : @interface + "." + member;

        public void WatchCancellation()
        {
            if (!CancellationToken.CanBeCanceled) return;
            var registration = CancellationToken.UnsafeRegister(static state =>
            {
                var pending = (PendingCall)state!;
                pending.Connection.RemovePending(pending);
                pending.Cancel();
            }, this);
            lock (this)
            {
                // The reply may have come already, while this was registering.
                if (IsCompleted) registration.Dispose();
                else _registration = registration;
            }
        }

        /// <summary>Completes the call with <paramref name="reply"/>, which this disposes.</summary>
        public void Complete(DBusMessage reply)
        {
            try
            {
                CompleteCore(reply);
            }
            finally
            {
                reply.Dispose();
                StopWatching();
            }
        }

        public void Fail(Exception exception)
        {
            SetException(exception);
            StopWatching();
        }

        private void StopWatching()
        {
            CancellationTokenRegistration registration;
            lock (this)
            {
                registration = _registration;
                _registration = default;
            }
            registration.Dispose();
        }

        protected abstract bool IsCompleted { get; }

        protected abstract void CompleteCore(DBusMessage reply);

        protected abstract void SetException(Exception exception);

        protected abstract void Cancel();
    }

    private sealed class PendingCall<T>(DBusConnection connection, DBusReplyReader<T> readReply, PendingCall.Mode mode, string? @interface, string member, CancellationToken cancellationToken)
        : PendingCall(connection, mode, @interface, member, cancellationToken)
    {
        private readonly TaskCompletionSource<T> _source = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<T> Task => _source.Task;

        protected override bool IsCompleted => _source.Task.IsCompleted;

        protected override void CompleteCore(DBusMessage reply)
        {
            if (_source.Task.IsCompleted) return;
            if (reply.Type == DBusMessageType.Error && ReadMode != Mode.InlineWithErrors)
            {
                _source.TrySetException(new DBusException(reply.ErrorName!, reply.ErrorMessage ?? ""));
                return;
            }
            T result;
            try
            {
                result = readReply(reply);
            }
            catch (InvalidDBusMessageException exception)
            {
                _source.TrySetException(new DBusException(DBusErrors.InvalidArgs, $"The reply to {Method} isn't what was expected: {exception.Message}", exception));
                return;
            }
            catch (Exception exception)
            {
                // The reader is the caller's own code: its failure fails the caller's call.
                _source.TrySetException(exception);
                return;
            }
            _source.TrySetResult(result);
        }

        protected override void SetException(Exception exception) => _source.TrySetException(exception);

        protected override void Cancel() => _source.TrySetCanceled(CancellationToken);
    }
}
