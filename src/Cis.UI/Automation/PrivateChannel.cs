using System.Buffers;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Channels;

namespace Cis.UI.Automation;

/// <summary>
/// Connections on this machine that only the user who serves them can make: automation (<see cref="AutomationServer"/>)
/// and a single instance's hand-over (in <c>Cis.Desktop</c>). A channel is named by a path in a folder of the user's
/// alone (<see cref="PrivateFolder"/>).
/// </summary>
/// <remarks>
/// <para>
/// On Unix the path is a Unix domain socket's, and the socket file is the user's to read and write alone (mode 600),
/// in a folder only they can enter (mode 700).
/// </para>
/// <para>
/// On Windows it is a named pipe that only the current user may open (<see cref="PipeOptions.CurrentUserOnly"/>: the
/// pipe's access list holds the user alone), and a client checks that the pipe is the user's before it sends anything.
/// The user's are those of their runs as an administrator too, whose pipes the Administrators group owns: a client run
/// as an administrator reaches an app that isn't (only the other way round does the system refuse).
/// Pipe access control is documented; whether connecting to a Windows AF_UNIX socket checks the socket file's access
/// list isn't, so the sockets aren't used there. Pipes share one namespace with every user on the machine, so the name
/// is random, never derived from the path: one another user could work out, they could make first, and the app could
/// no longer serve. The name is written in a file at the path (<see cref="ReadPipeName"/>), the user's alone in a folder
/// of the user's alone, where clients read it; so a folder lists its channels on Windows as on Unix and a client finds
/// one by its path either way. The pipe, not the file, decides whether something serves: a file a run that was killed
/// left behind is removed by the next to serve there. The file is put in place only if none is there, so of two runs
/// serving at a path at once one does.
/// </para>
/// </remarks>
internal static class PrivateChannel
{
    // A Unix domain socket's path is limited by sockaddr_un (104 bytes on macOS, 108 on Linux), less the terminating zero.
    private const int MaxSocketPathBytes = 103;

    /// <summary>
    /// The longest path, in UTF-8 bytes, a channel can have here: a socket's on Unix; on Windows, where the path only
    /// marks the pipe, any.
    /// </summary>
    public static int MaxPathBytes => OperatingSystem.IsWindows() ? int.MaxValue : MaxSocketPathBytes;

    /// <summary>Whether <paramref name="path"/> fits a channel's (<see cref="MaxPathBytes"/>).</summary>
    public static bool Fits(string path) => Encoding.UTF8.GetByteCount(path) <= MaxPathBytes;

    private const string PipePrefix = "cis-";
    // The random part of a pipe's name: 128 bits, as hexadecimal digits.
    private const int PipeRandomChars = 32;
    private static readonly SearchValues<char> s_lowerHex = SearchValues.Create("0123456789abcdef");

    /// <summary>A new pipe name for a channel on Windows: random, so no other user can know it before it is served.</summary>
    internal static string NewPipeName() => PipePrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(PipeRandomChars / 2));

    /// <summary>
    /// The named pipe the channel at <paramref name="path"/> is served on, on Windows, from the file there; null when
    /// there is no file, or it doesn't hold a pipe's name (it is being written, or isn't a channel's).
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The file isn't the user's to read: another user's channel.</exception>
    internal static string? ReadPipeName(string path)
    {
        Span<byte> bytes = stackalloc byte[PipePrefix.Length + PipeRandomChars + 1];
        int length;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (IOException)
        {
            // Being put in place or removed meanwhile.
            return null;
        }
        if (length != PipePrefix.Length + PipeRandomChars) return null;
        var name = Encoding.ASCII.GetString(bytes[..length]);
        return name.StartsWith(PipePrefix, StringComparison.Ordinal) && !name.AsSpan(PipePrefix.Length).ContainsAnyExcept(s_lowerHex) ? name : null;
    }

    /// <summary>
    /// Serves the channel at <paramref name="path"/>, whose folder must be the user's alone. A channel left behind by a
    /// run that ended without removing it is taken over.
    /// </summary>
    /// <exception cref="ArgumentException">The path is relative or too long (<see cref="MaxPathBytes"/>).</exception>
    /// <exception cref="InvalidOperationException">The folder is missing or isn't the user's alone, or something serves at the path.</exception>
    public static PrivateListener Listen(string path, int backlog)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException($"A private channel's path must be absolute: '{path}'.", nameof(path));
        if (!Fits(path)) throw new ArgumentException($"The path is longer than a socket's path may be ({MaxPathBytes} bytes): '{path}'.", nameof(path));
        var folder = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(folder)) throw new InvalidOperationException($"The folder doesn't exist: '{folder}'.");
        if (PrivateFolder.Problem(folder) is { } problem) throw new InvalidOperationException($"Not serving in {folder}: {problem}.");
        if (File.Exists(path))
        {
            if (IsServed(path)) throw new InvalidOperationException($"Something serves at '{path}' already.");
            // Left behind by a run that ended without removing it.
            File.Delete(path);
        }
        return OperatingSystem.IsWindows() ? new PipeListener(path, backlog) : new SocketListener(path, backlog);
    }

    /// <summary>Connects to the channel at <paramref name="path"/>, or null when nothing serves there now.</summary>
    /// <exception cref="UnauthorizedAccessException">
    /// On Windows: the pipe there isn't the user's, or is one of theirs run as an administrator, which this process isn't.
    /// </exception>
    public static async Task<Stream?> TryConnectAsync(string path, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (OperatingSystem.IsWindows())
        {
            if (ReadPipeName(path) is not { } name) return null;
            // PipeOptions.CurrentUserOnly would compare the pipe's owner with this process's default owner alone, the
            // Administrators group for one run as an administrator, and so refuse the user's own apps (IsUsers does it
            // instead). The server learns nothing it could act as this process with.
            var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
            try
            {
                // A server always keeps an instance waiting, so a pipe that exists takes the connection at once.
                try
                {
                    await pipe.ConnectAsync(s_connectTime, cancellation).ConfigureAwait(false);
                }
                catch (UnauthorizedAccessException e)
                {
                    throw new UnauthorizedAccessException($"What serves at '{path}' doesn't let this process in: it runs as an administrator, which this process doesn't, or is another user's.", e);
                }
                if (!IsUsers(pipe)) throw new UnauthorizedAccessException($"What serves at '{path}' is another user's.");
                return pipe;
            }
            catch (Exception e) when (e is TimeoutException or IOException)
            {
                // Not served (any more): the run that wrote the file is gone, or is going.
                await pipe.DisposeAsync().ConfigureAwait(false);
                return null;
            }
            catch
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellation).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (SocketException)
        {
            socket.Dispose();
            return null;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Whether <paramref name="pipe"/> was made by the user this process runs as: owned by them, or by this process's
    /// default owner (the Administrators group for one run as an administrator, as is a pipe made by such a process).
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static bool IsUsers(NamedPipeClientStream pipe)
    {
        using var identity = WindowsIdentity.GetCurrent();
        return pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner && (owner == identity.User || owner == identity.Owner);
    }

    /// <summary>Connects as <see cref="TryConnectAsync"/> does, from a thread that may block (no synchronization context waits on it).</summary>
    public static Stream? TryConnect(string path) => TryConnectAsync(path).GetAwaiter().GetResult();

    /// <summary>Whether something serves the channel at <paramref name="path"/> now.</summary>
    public static bool IsServed(string path)
    {
        try
        {
            using var stream = TryConnect(path);
            return stream is not null;
        }
        catch (UnauthorizedAccessException)
        {
            // Someone else's pipe: it serves, but not for this user.
            return true;
        }
    }

    /// <summary>How long a client waits for a Windows pipe to take its connection.</summary>
    private static readonly TimeSpan s_connectTime = TimeSpan.FromMilliseconds(250);

    [UnsupportedOSPlatform("windows")]
    private sealed class SocketListener : PrivateListener
    {
        private readonly Socket _socket;

        public SocketListener(string path, int backlog)
            : base(path)
        {
            _socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                _socket.Bind(new UnixDomainSocketEndPoint(path));
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                _socket.Listen(backlog);
            }
            catch
            {
                _socket.Dispose();
                throw;
            }
        }

        public override async Task<Stream> AcceptAsync(CancellationToken cancellation)
        {
            try
            {
                var client = await _socket.AcceptAsync(cancellation).ConfigureAwait(false);
                return new NetworkStream(client, ownsSocket: true);
            }
            catch (SocketException e)
            {
                // Cancelled and closed at once, the socket may answer with the system's own error (ECANCELED).
                cancellation.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(IsDisposed, this);
                throw new IOException(e.Message, e);
            }
        }

        protected override void Close() => _socket.Dispose();
    }

    [SupportedOSPlatform("windows")]
    private sealed class PipeListener : PrivateListener
    {
        /// <summary>
        /// How much each way a pipe holds that the other end hasn't read yet. A pipe made without (0, the default)
        /// holds nothing: every write waits until the other end has read it all, and fails if that end drops the
        /// connection instead, where a socket would have taken it. With this a write waits only for what is past it.
        /// </summary>
        private const int BufferSize = 64 * 1024;

        private readonly string _name;
        private readonly Lock _gate = new();
        private readonly CancellationTokenSource _closing = new();
        // Connections made and not yet accepted.
        private readonly Channel<NamedPipeServerStream> _connected = Channel.CreateUnbounded<NamedPipeServerStream>();
        // The instances waiting for a client. There are as many as the backlog, less the connections made and not yet
        // accepted: as a socket's backlog, a client connects at once whether or not the server is accepting just then
        // (its thread may be busy, or the pool short of threads), and no more connections wait than the backlog says.
        private readonly HashSet<NamedPipeServerStream> _listening = new();
        private bool _closed;

        public PipeListener(string path, int backlog)
            : base(path)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(backlog);
            _name = NewPipeName();
            // The first instance must be this one's: a pipe of a random name that exists already would be another's.
            var first = Create(first: true);
            try
            {
                PrivateFolder.CreateMarker(path, _name);
            }
            catch (IOException e) when (File.Exists(path))
            {
                first.Dispose();
                throw new InvalidOperationException($"Something serves at '{path}' already: another run put its file there first.", e);
            }
            catch
            {
                first.Dispose();
                throw;
            }
            Listen(first);
            for (var i = 1; i < backlog; i++) Listen(Create(first: false));
        }

        private NamedPipeServerStream Create(bool first) => new(
            _name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None),
            BufferSize, BufferSize);

        /// <summary>Has <paramref name="instance"/> wait for a client, and queues the connection when one comes.</summary>
        private void Listen(NamedPipeServerStream instance)
        {
            lock (_gate)
            {
                if (_closed)
                {
                    instance.Dispose();
                    return;
                }
                _listening.Add(instance);
            }
            _ = Wait(instance);
        }

        private async Task Wait(NamedPipeServerStream instance)
        {
            try
            {
                await instance.WaitForConnectionAsync(_closing.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
            {
                // Closing.
                Forget(instance);
                return;
            }
            catch (IOException)
            {
                // The client was gone before the connection was made: a new instance waits for another in its place.
                if (Forget(instance))
                {
                    instance.Dispose();
                    Listen(Create(first: false));
                }
                return;
            }
            if (!Forget(instance) || !_connected.Writer.TryWrite(instance)) instance.Dispose();
        }

        /// <summary>Takes <paramref name="instance"/> out of those waiting; false once closed (and it is disposed).</summary>
        private bool Forget(NamedPipeServerStream instance)
        {
            lock (_gate)
            {
                _listening.Remove(instance);
                if (!_closed) return true;
            }
            instance.Dispose();
            return false;
        }

        public override async Task<Stream> AcceptAsync(CancellationToken cancellation)
        {
            NamedPipeServerStream connection;
            try
            {
                connection = await _connected.Reader.ReadAsync(cancellation).ConfigureAwait(false);
            }
            catch (ChannelClosedException e)
            {
                throw new ObjectDisposedException(nameof(PipeListener), e);
            }
            // Its place in the backlog is free again.
            Listen(Create(first: false));
            return connection;
        }

        protected override void Close()
        {
            NamedPipeServerStream[] listening;
            lock (_gate)
            {
                if (_closed) return;
                _closed = true;
                listening = [.. _listening];
                _listening.Clear();
            }
            _closing.Cancel();
            _connected.Writer.TryComplete();
            foreach (var instance in listening) instance.Dispose();
            while (_connected.Reader.TryRead(out var queued)) queued.Dispose();
            _closing.Dispose();
        }
    }
}

/// <summary>A channel served (<see cref="PrivateChannel.Listen"/>): takes connections until disposed, then removes its file.</summary>
internal abstract class PrivateListener(string path) : IDisposable
{
    private int _disposed;

    /// <summary>The channel's path.</summary>
    public string Path { get; } = path;

    /// <summary>Whether <see cref="Dispose"/> began: set before what waits hears of it.</summary>
    protected bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>Waits for the next connection.</summary>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    /// <exception cref="ObjectDisposedException">Disposed while waiting, or before.</exception>
    /// <exception cref="IOException">The system takes no more connections here.</exception>
    public abstract Task<Stream> AcceptAsync(CancellationToken cancellation);

    /// <summary>Stops taking connections; those taken go on.</summary>
    protected abstract void Close();

    /// <summary>Stops serving and removes the channel's file.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Close();
        try
        {
            File.Delete(Path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The next to serve there removes it.
        }
    }
}

/// <summary>
/// A folder of the user's alone, where private channels go (<see cref="PrivateChannel"/>), in the user's own temporary
/// folder (never a shared one such as <c>/tmp</c>, where another user could make the folder first). It must be a real
/// folder, not a link, that only the user may open; one another user made can't be used, so whatever would go there
/// fails rather than go somewhere the user doesn't own.
/// </summary>
/// <remarks>
/// <para>
/// On Unix only the owner has permission bits (mode 700). Root can open it all the same, as it can any file.
/// </para>
/// <para>
/// On Windows the user owns it, and its access list lets in only the user and the accounts that can take any file on the
/// machine anyway, as root can on Unix: the system (LocalSystem) and the Administrators group. One made here
/// (<see cref="TryCreate"/>) inherits nothing from the folder it is in and holds the user alone; files made in it
/// inherit that. A process run as an administrator owns what it makes as the Administrators group (the token's default
/// owner), which is taken as the user too.
/// </para>
/// </remarks>
internal static class PrivateFolder
{
    /// <summary>Makes <paramref name="folder"/> the user's alone unless it is there, and checks that it is.</summary>
    /// <param name="problem">Why it can't be used, to say after what is off.</param>
    public static bool TryCreate(string folder, out string? problem)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                if (OperatingSystem.IsWindows()) CreateWindows(folder);
                else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            problem = Problem(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"no folder of the user's own at {folder} ({e.Message})";
        }
        return problem is null;
    }

    /// <summary>Why <paramref name="folder"/> isn't the user's alone, or null when it is.</summary>
    public static string? Problem(string folder)
    {
        var info = new DirectoryInfo(folder);
        if (info.LinkTarget is not null) return $"{folder} is a link, not a folder of the user's own";
        if (OperatingSystem.IsWindows()) return WindowsProblem(info);
        const UnixFileMode Others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        var mode = info.UnixFileMode;
        return (mode & Others) != 0 ? $"{folder} is open to other users (mode {Convert.ToString((int)mode, 8)})" : null;
    }

    [SupportedOSPlatform("windows")]
    private static void CreateWindows(string folder)
    {
        var parent = Path.GetDirectoryName(folder);
        if (parent is not null) Directory.CreateDirectory(parent);
        new DirectoryInfo(folder).Create(UsersAlone<DirectorySecurity>(InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit));
    }

    /// <summary>
    /// Puts the file that names a channel's pipe at <paramref name="path"/>, the user's alone, holding
    /// <paramref name="pipeName"/>: written beside it, then moved into place whole, and only if no file is there.
    /// </summary>
    /// <exception cref="IOException">A file is at the path already.</exception>
    [SupportedOSPlatform("windows")]
    internal static void CreateMarker(string path, string pipeName)
    {
        var written = path + ".new-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        try
        {
            using (var file = new FileInfo(written).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096,
                FileOptions.None, UsersAlone<FileSecurity>(InheritanceFlags.None)))
            {
                file.Write(Encoding.ASCII.GetBytes(pipeName));
            }
            File.Move(written, path, overwrite: false);
        }
        finally
        {
            File.Delete(written);
        }
    }

    /// <summary>A security descriptor owned by the current user that grants them alone everything and inherits nothing.</summary>
    [SupportedOSPlatform("windows")]
    private static T UsersAlone<T>(InheritanceFlags inheritance)
        where T : FileSystemSecurity, new()
    {
        var user = CurrentUser;
        var security = new T();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier CurrentUser
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User ?? throw new InvalidOperationException("The process has no user to own a private folder.");
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? WindowsProblem(DirectoryInfo folder)
    {
        var security = folder.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        using var identity = WindowsIdentity.GetCurrent();
        var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner is null || (owner != identity.User && owner != identity.Owner))
            return $"{folder.FullName} isn't the user's (its owner is {owner?.Value ?? "nobody"})";
        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow) continue;
            var who = (SecurityIdentifier)rule.IdentityReference;
            var machineWide = who.IsWellKnown(WellKnownSidType.LocalSystemSid) || who.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
            if (who == identity.User || who == identity.Owner || machineWide) continue;
            // Applies only to what is made inside, as its maker: the user, in a folder only the user can make things in.
            if (who.IsWellKnown(WellKnownSidType.CreatorOwnerSid) && rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)) continue;
            return $"{folder.FullName} is open to {who.Value} as well";
        }
        return null;
    }
}
