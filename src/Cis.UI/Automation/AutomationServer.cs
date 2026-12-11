using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace Cis.UI.Automation;

/// <summary>
/// Lets a client on the same machine, run by the same user, drive an app's windows: read what assistive technology
/// reads, describe the layout, click, type, press keys, scroll, wait for something to show, and capture a window as
/// an image. It is what an agent or a script uses to check an app in real windows.
/// </summary>
/// <remarks>
/// <para>
/// The client connects to a Unix domain socket and writes one request a line, a JSON object naming the command
/// (<c>{"command": "click", "label": "Save"}</c>); the server answers each with one line, a JSON object with
/// <c>"ok"</c>, the request's <c>"id"</c> if it had one, and the command's result (<c>"text"</c> for people and
/// agents to read, and fields for programs), or <c>"error"</c>. The commands are listed in
/// <see cref="AutomationCommands"/>; <c>tools/Cis.Automate</c> is a client for the command line.
/// </para>
/// <para>
/// Only the user who runs the app may connect: the socket's folder must be one only they can open (mode 700), and
/// the socket itself is made readable and writable by them alone. The server never reads out what a password field
/// holds: it shows what assistive technology shows, bullets.
/// </para>
/// <para>
/// Commands run on the UI thread, one step at a time, as work posted to the app's dispatcher; waiting (for a window to
/// settle, for something to appear) happens off it, so the app keeps running while a command waits. What the app
/// throws while taking a command's input takes the platform's failure path, as with the user's own input.
/// </para>
/// </remarks>
public sealed class AutomationServer : IDisposable
{
    // Unix domain socket paths are limited by sockaddr_un (104 bytes on macOS, 108 on Linux).
    private const int MaxPathBytes = 103;

    private readonly Socket _listener;
    private readonly AutomationCommands _commands;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Socket> _clients = new();
    // Each connection, and its task writing its events, which ends once its queue ends and is written out.
    private readonly List<(AutomationConnection Connection, Task Sender)> _senders = new();

    /// <summary>How long stopping waits for what is queued to the connections to be written out.</summary>
    private static readonly TimeSpan s_drain = TimeSpan.FromSeconds(1);
    private readonly Task _accepting;
    private bool _disposed;

    private AutomationServer(Application app, string path, Socket listener)
    {
        SocketPath = path;
        _listener = listener;
        _commands = new AutomationCommands(app);
        _accepting = Task.Run(AcceptAsync);
    }

    /// <summary>The path of the socket clients connect to.</summary>
    public string SocketPath { get; }

    /// <summary>
    /// Serves <paramref name="app"/>'s windows on a socket at <paramref name="socketPath"/>, from now until disposed.
    /// Start it once the app has launched (its dispatcher runs).
    /// </summary>
    /// <exception cref="ArgumentException">The path is relative or too long for a socket.</exception>
    /// <exception cref="InvalidOperationException">
    /// The socket's folder is missing or open to other users, or another app serves at the path.
    /// </exception>
    public static AutomationServer Start(Application app, string socketPath)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(socketPath);
        _ = app.Dispatcher;
        if (!Path.IsPathFullyQualified(socketPath)) throw new ArgumentException($"The automation socket's path must be absolute: '{socketPath}'.", nameof(socketPath));
        if (Encoding.UTF8.GetByteCount(socketPath) > MaxPathBytes)
            throw new ArgumentException($"The automation socket's path is longer than a socket's path may be ({MaxPathBytes} bytes): '{socketPath}'.", nameof(socketPath));
        var folder = Path.GetDirectoryName(socketPath)!;
        if (!Directory.Exists(folder)) throw new InvalidOperationException($"The automation socket's folder doesn't exist: '{folder}'.");
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(folder);
            const UnixFileMode Others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            if ((mode & Others) != 0)
            {
                throw new InvalidOperationException(
                    $"The automation socket's folder '{folder}' is open to other users (mode {Convert.ToString((int)mode, 8)}): use a folder only you can open (mode 700), such as one `mktemp -d` makes.");
            }
        }
        if (File.Exists(socketPath)) RemoveStale(socketPath);

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(socketPath));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            listener.Listen(4);
        }
        catch
        {
            listener.Dispose();
            throw;
        }
        return new AutomationServer(app, socketPath, listener);
    }

    /// <summary>Removes the socket an earlier run left behind, unless an app still serves on it.</summary>
    private static void RemoveStale(string path)
    {
        using (var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
        {
            try
            {
                probe.Connect(new UnixDomainSocketEndPoint(path));
                throw new InvalidOperationException($"Another app serves automation at '{path}'.");
            }
            catch (SocketException)
            {
                // Nobody listens: left behind by a run that ended without removing it.
            }
        }
        File.Delete(path);
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener.AcceptAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }
            lock (_clients)
            {
                if (_disposed)
                {
                    client.Dispose();
                    return;
                }
                _clients.Add(client);
            }
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(Socket client)
    {
        var connection = new AutomationConnection();
        // Replies and events go out on the same stream, one whole line at a time.
        using var writing = new SemaphoreSlim(1, 1);
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        Task? events = null;
        try
        {
            using var stream = new NetworkStream(client, ownsSocket: true);
            using var reader = new StreamReader(stream, new UTF8Encoding(false));
            events = Task.Run(() => SendEventsAsync(connection, stream, writing, ended.Token));
            lock (_clients) _senders.Add((connection, events));
            // The next line is read while a command runs: a client that goes away mid-command (during a pick, a long
            // wait) ends it then, and one that sends its next request early has it run after this one's reply.
            var next = reader.ReadLineAsync(_stop.Token).AsTask();
            while (await next.ConfigureAwait(false) is { } line)
            {
                next = reader.ReadLineAsync(_stop.Token).AsTask();
                if (line.Length == 0) continue;
                using var running = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                var command = _commands.RunAsync(line, connection, running.Token);
                if (await Task.WhenAny(command, next).ConfigureAwait(false) == next && !command.IsCompleted &&
                    (next.IsFaulted || next.IsCanceled || next.Result is null))
                {
                    await running.CancelAsync().ConfigureAwait(false);
                }
                var (reply, afterReply) = await command.ConfigureAwait(false);
                await writing.WaitAsync(_stop.Token).ConfigureAwait(false);
                try
                {
                    await stream.WriteAsync(reply, _stop.Token).ConfigureAwait(false);
                }
                finally
                {
                    writing.Release();
                }
                afterReply?.Invoke();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or SocketException)
        {
            // The client went away, or the server stops.
        }
        finally
        {
            _commands.Disconnected(connection);
            await ended.CancelAsync().ConfigureAwait(false);
            if (events is not null) await events.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            lock (_clients)
            {
                _clients.Remove(client);
                if (events is not null) _senders.Remove((connection, events));
            }
            client.Dispose();
        }
    }

    /// <summary>Writes the events queued for <paramref name="connection"/> as they come, until it ends.</summary>
    private static async Task SendEventsAsync(AutomationConnection connection, NetworkStream stream, SemaphoreSlim writing, CancellationToken ended)
    {
        try
        {
            while (true)
            {
                var line = await connection.NextAsync(ended).ConfigureAwait(false);
                await writing.WaitAsync(ended).ConfigureAwait(false);
                try
                {
                    await stream.WriteAsync(line, ended).ConfigureAwait(false);
                }
                finally
                {
                    writing.Release();
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or SocketException or ChannelClosedException)
        {
            // The connection ended.
        }
    }

    /// <summary>
    /// Stops serving: sends the connections what was noted for them (the last console lines, the failure that stopped
    /// the app), waiting a moment for them to be written, then closes the socket and the clients' connections, and
    /// removes the socket file.
    /// </summary>
    public void Dispose()
    {
        (AutomationConnection Connection, Task Sender)[] senders;
        lock (_clients)
        {
            if (_disposed) return;
            _disposed = true;
            senders = _senders.ToArray();
        }
        // Sends what was noted, then ends each connection's queue after what is in it: its sender writes it out and stops.
        _commands.Dispose();
        foreach (var (connection, _) in senders) connection.Complete();
        try
        {
            Task.WaitAll(senders.Select(s => s.Sender).ToArray(), s_drain);
        }
        catch (AggregateException)
        {
            // A sender ended on its connection's error: the connection is closed below either way.
        }
        lock (_clients)
        {
            foreach (var client in _clients) client.Dispose();
            _clients.Clear();
        }
        _stop.Cancel();
        _listener.Dispose();
        try
        {
            _accepting.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // It ended on its own error; the socket is closed either way.
        }
        try
        {
            File.Delete(SocketPath);
        }
        catch (IOException)
        {
        }
        _stop.Dispose();
    }
}
