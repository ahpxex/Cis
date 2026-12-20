using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Cis.Platform;
using Cis.UI.Automation;

namespace Cis.Desktop;

/// <summary>
/// A run's hold on its id (<see cref="DesktopOptions.SingleInstance"/>): it tells of each later run, and lets go of the id
/// when disposed.
/// </summary>
internal interface IInstanceHold : IDisposable
{
    /// <summary>
    /// From now, hands each later run to <paramref name="deliver"/> (on a thread of the hold's: it posts to the UI
    /// thread), those that came before first, in order.
    /// </summary>
    void Deliver(Action<SecondInstance> deliver);
}

/// <summary>
/// One run of an app per id at a time (<see cref="DesktopOptions.SingleInstance"/>): the first run holds a lock file
/// and serves a private channel beside it (<see cref="PrivateChannel"/>: a socket, a named pipe on Windows), in the
/// user's private folder (<see cref="PrivateFolder"/>); a later run, finding the lock held, hands its arguments and
/// folder over the channel (<see cref="SecondInstance"/>), learns the first one's process, and doesn't run.
/// </summary>
/// <remarks>
/// <para>
/// The lock is an exclusive lock on the file (<c>flock</c> on Unix, the file opened unshared on Windows), which the
/// system lets go of when the process ends, however it ends; the channel's presence decides nothing. A run that was
/// killed leaves its channel's file behind, which the next first run removes; two runs starting together can't both
/// hold the lock. A run that quits closes its channel before it lets go of the lock, so a run started meanwhile waits
/// for one or the other (<see cref="Claim"/>) rather than hand itself to a run that is going.
/// </para>
/// <para>
/// Only the user's processes can reach the channel (the folder and the channel are theirs alone), but any of those
/// can: a message is read within limits (<see cref="SecondInstance.MaxArguments"/>, <see cref="SecondInstance.MaxBytes"/>)
/// and a time, as UTF-8 that must be valid, and one that isn't is dropped without stopping the server.
/// </para>
/// </remarks>
internal sealed class SingleInstance : IInstanceHold
{
    /// <summary>How long a client may take to send its message, or wait for the answer.</summary>
    internal static readonly TimeSpan MessageTime = TimeSpan.FromSeconds(5);

    private static ReadOnlySpan<byte> Magic => "CIS1"u8;
    private static readonly UTF8Encoding s_strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly FileStream _lock;
    private readonly PrivateListener _listener;
    private readonly Task _accepting;
    private readonly Lock _gate = new();
    private readonly List<SecondInstance> _waiting = new();
    private Action<SecondInstance>? _deliver;
    // Cancels the wait for the next run: closing a socket doesn't wake a thread blocked in accept on macOS.
    private readonly CancellationTokenSource _stop = new();
    private bool _disposed;

    private SingleInstance(FileStream held, PrivateListener listener)
    {
        _lock = held;
        _listener = listener;
        SocketPath = listener.Path;
        _accepting = Task.Run(AcceptAsync);
    }

    /// <summary>Where this run serves the runs that start after it.</summary>
    public string SocketPath { get; }

    /// <summary>
    /// The files' name in the folder for <paramref name="id"/>: a hash of it, so any id makes a safe name, and a short
    /// one (64 bits tell apart the ids of one user's apps), as the socket's path must fit where a sandboxed app's
    /// temporary folder is deep in its container.
    /// </summary>
    internal static string NameOf(string id) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..16];

    /// <summary>
    /// Whether the channel for <paramref name="id"/> in <paramref name="folder"/> has a path a channel can have
    /// (<see cref="PrivateChannel.Fits"/>: a socket's on Unix); <paramref name="socketPath"/> is that path either way.
    /// </summary>
    internal static bool Fits(string id, string folder, out string socketPath)
    {
        socketPath = Path.Combine(folder, NameOf(id) + ".sock");
        return PrivateChannel.Fits(socketPath);
    }

    /// <summary>
    /// Makes this run the one for <paramref name="id"/>, or hands <paramref name="arguments"/> and
    /// <paramref name="workingDirectory"/> over to the run that is: tries for the lock, and while another run holds it,
    /// for that run's channel, until <paramref name="wait"/> is up.
    /// </summary>
    /// <param name="folder">The user's private folder (<see cref="PrivateFolder.TryCreate"/>), where the lock and channel go.</param>
    /// <param name="otherProcess">The run handed over to: its process id, or 0 if it didn't say.</param>
    /// <returns>This run's hold, serving later runs; null once handed over.</returns>
    /// <exception cref="ArgumentException">
    /// More arguments, or longer ones, than a run hands over (<see cref="SecondInstance.MaxBytes"/>), or the folder's
    /// path leaves no room for a channel's (<see cref="Fits"/>).
    /// </exception>
    /// <exception cref="InvalidOperationException">Another run holds the lock but didn't answer within <paramref name="wait"/>.</exception>
    public static SingleInstance? Claim(string id, string folder, IReadOnlyList<string> arguments, string workingDirectory, TimeSpan wait, out int otherProcess)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (!Fits(id, folder, out var socketPath))
            throw new ArgumentException($"The folder's path is too long for a socket in it: {socketPath}.", nameof(folder));
        var lockPath = Path.Combine(folder, NameOf(id) + ".lock");
        var message = Encode(arguments, workingDirectory);
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            if (TryLock(lockPath) is { } held)
            {
                otherProcess = 0;
                return Serve(held, socketPath);
            }
            if (TryHandOver(socketPath, message, out otherProcess)) return null;
            if (Stopwatch.GetElapsedTime(started) > wait)
                throw new InvalidOperationException($"Another run of the app holds {lockPath} but doesn't answer at {socketPath}.");
            Thread.Sleep(50);
        }
    }

    /// <summary>
    /// From now, hands each later run to <paramref name="deliver"/> (on the thread that serves: it posts to the UI
    /// thread), those that came before first, in order.
    /// </summary>
    public void Deliver(Action<SecondInstance> deliver)
    {
        ArgumentNullException.ThrowIfNull(deliver);
        SecondInstance[] waiting;
        lock (_gate)
        {
            _deliver = deliver;
            waiting = [.. _waiting];
            _waiting.Clear();
        }
        foreach (var instance in waiting) deliver(instance);
    }

    /// <summary>Stops serving and removes the channel, then lets go of the lock, for the next run to be the first.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _deliver = null;
        }
        _stop.Cancel();
        // Closes the channel and removes its file (or leaves it for the next first run to remove).
        _listener.Dispose();
        _accepting.Wait();
        _stop.Dispose();
        _lock.Dispose();
    }

    private static FileStream? TryLock(string path)
    {
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.OpenOrCreate,
                Access = FileAccess.ReadWrite,
                // Exclusive: on Unix an flock the system lets go of with the process.
                Share = FileShare.None,
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            return new FileStream(path, options);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static SingleInstance Serve(FileStream held, string socketPath)
    {
        try
        {
            // Holding the lock, no run serves here: a channel left there is a killed run's, which Listen takes over.
            return new SingleInstance(held, PrivateChannel.Listen(socketPath, backlog: 16));
        }
        catch
        {
            held.Dispose();
            throw;
        }
    }

    private static bool TryHandOver(string socketPath, byte[] message, out int otherProcess)
    {
        otherProcess = 0;
        Stream? channel;
        try
        {
            channel = PrivateChannel.TryConnect(socketPath);
        }
        catch (UnauthorizedAccessException)
        {
            // Another user's: not a run of this user's app to hand over to.
            return false;
        }
        // Nobody serves there yet (the run holding the lock is starting, or going): try again.
        if (channel is null) return false;
        using (channel)
        using (var timeout = new CancellationTokenSource(MessageTime))
        {
            try
            {
                channel.WriteAsync(message, timeout.Token).AsTask().GetAwaiter().GetResult();
                var answer = new byte[4];
                if (ReadExactlyAsync(channel, answer, timeout.Token).GetAwaiter().GetResult()) otherProcess = BinaryPrimitives.ReadInt32LittleEndian(answer);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException)
            {
                // Sent, or partly: the run that took the connection has it, or is gone; don't hand over twice.
            }
        }
        return true;
    }

    /// <summary>
    /// Takes each later run in turn, off the UI thread; one that is slow to send waits its time (<see cref="MessageTime"/>)
    /// before the next is taken.
    /// </summary>
    private async Task AcceptAsync()
    {
        var answer = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(answer, Environment.ProcessId);
        while (!_stop.IsCancellationRequested)
        {
            Stream client;
            try
            {
                client = await _listener.AcceptAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
            {
                return;
            }
            await using (client.ConfigureAwait(false))
            {
                using var timeout = new CancellationTokenSource(MessageTime);
                if (await ReadAsync(client, timeout.Token).ConfigureAwait(false) is not { } instance) continue;
                Action<SecondInstance>? deliver;
                lock (_gate)
                {
                    deliver = _deliver;
                    if (deliver is null && !_disposed) _waiting.Add(instance);
                }
                deliver?.Invoke(instance);
                try
                {
                    await client.WriteAsync(answer, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or OperationCanceledException)
                {
                    // The other run stopped waiting: it was handed over all the same.
                }
            }
        }
    }

    /// <summary>A client's message, or null when it isn't one, too big, or too slow.</summary>
    private static async Task<SecondInstance?> ReadAsync(Stream client, CancellationToken timeout)
    {
        try
        {
            var header = new byte[8];
            if (!await ReadExactlyAsync(client, header, timeout).ConfigureAwait(false) || !header.AsSpan(0, 4).SequenceEqual(Magic)) return null;
            var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            if (length < 0 || length > MaxPayload) return null;
            var payload = new byte[length];
            return await ReadExactlyAsync(client, payload, timeout).ConfigureAwait(false) ? Decode(payload) : null;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException)
        {
            return null;
        }
    }

    // The strings' bytes, and a length before each and before the count.
    private const int MaxPayload = SecondInstance.MaxBytes + 4 * (SecondInstance.MaxArguments + 2);

    /// <summary>The message a later run sends: "CIS1", the payload's length, then the arguments and the folder.</summary>
    internal static byte[] Encode(IReadOnlyList<string> arguments, string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(workingDirectory);
        if (arguments.Count > SecondInstance.MaxArguments)
            throw new ArgumentException($"A run hands over at most {SecondInstance.MaxArguments} arguments, not {arguments.Count}.", nameof(arguments));
        var bytes = Encoding.UTF8.GetByteCount(workingDirectory);
        foreach (var argument in arguments) bytes += Encoding.UTF8.GetByteCount(argument);
        if (bytes > SecondInstance.MaxBytes)
            throw new ArgumentException($"A run hands over at most {SecondInstance.MaxBytes} bytes of arguments and folder, not {bytes}.", nameof(arguments));
        var payload = 4 * (arguments.Count + 2) + bytes;
        var message = new byte[8 + payload];
        Magic.CopyTo(message);
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(4), payload);
        var at = 8;
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(at), arguments.Count);
        at += 4;
        foreach (var argument in arguments) at = Write(message, at, argument);
        Write(message, at, workingDirectory);
        return message;

        static int Write(byte[] into, int at, string text)
        {
            var length = Encoding.UTF8.GetBytes(text, into.AsSpan(at + 4));
            BinaryPrimitives.WriteInt32LittleEndian(into.AsSpan(at), length);
            return at + 4 + length;
        }
    }

    /// <summary>The run a payload describes, or null when it doesn't describe one within the limits.</summary>
    internal static SecondInstance? Decode(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 8) return null;
        var count = BinaryPrimitives.ReadInt32LittleEndian(payload);
        if (count < 0 || count > SecondInstance.MaxArguments) return null;
        var at = 4;
        var arguments = new string[count];
        try
        {
            for (var i = 0; i < count; i++)
            {
                if (ReadString(payload, ref at) is not { } argument) return null;
                arguments[i] = argument;
            }
            if (ReadString(payload, ref at) is not { } folder || at != payload.Length || !Path.IsPathFullyQualified(folder)) return null;
            return new SecondInstance(arguments, folder);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        static string? ReadString(ReadOnlySpan<byte> payload, ref int at)
        {
            if (payload.Length - at < 4) return null;
            var length = BinaryPrimitives.ReadInt32LittleEndian(payload[at..]);
            at += 4;
            if (length < 0 || length > payload.Length - at) return null;
            var text = s_strictUtf8.GetString(payload.Slice(at, length));
            at += length;
            return text.Contains('\0') ? null : text;
        }
    }

    /// <summary>Fills <paramref name="into"/>; false when the stream ends first.</summary>
    private static async Task<bool> ReadExactlyAsync(Stream stream, Memory<byte> into, CancellationToken cancellation)
    {
        while (into.Length > 0)
        {
            var read = await stream.ReadAsync(into, cancellation).ConfigureAwait(false);
            if (read == 0) return false;
            into = into[read..];
        }
        return true;
    }
}
