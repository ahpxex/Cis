using Cis.Interop.Linux;
using Microsoft.Win32.SafeHandles;

namespace Cis.Platform.Linux;

/// <summary>
/// A sandboxed app's cameras: those on the PipeWire connection the desktop portal gives an app the user allowed the
/// camera (<see cref="CameraPortal.OpenPipeWireRemoteAsync"/>), which nothing else in the sandbox shows.
/// </summary>
/// <remarks>
/// One connection follows which cameras there are, opened as they are first asked for, and again where PipeWire ended
/// it (it was restarted). Each camera that is shown is read on another of its own: a connection has one client, and
/// GStreamer's source brings its own.
/// </remarks>
internal sealed class PortalCameras : IDisposable
{
    // How long a camera's listing waits for the portal and PipeWire, which answer in milliseconds, before it goes on
    // without them: it may be the UI thread's.
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(3);

    // How long a new connection that shows no camera is given to show one: the session manager lets the app see them
    // only after the portal handed the connection over. Where there is no camera, this is what finding out takes, once.
    private static readonly TimeSpan s_permissionPatience = TimeSpan.FromMilliseconds(250);

    private readonly Func<Task<SafeFileHandle>> _openRemote;
    private readonly Lock _gate = new();
    // Under the gate.
    private Task<PipeWireNodes>? _opening;
    private PipeWireNodes? _current;
    private bool _disposed;
    // Its own lock: PipeWire's thread takes it, which may be waited for under the gate.
    private readonly List<Following> _following = [];

    /// <param name="openRemote">
    /// Opens a PipeWire connection of the portal's; called off the UI thread, and must complete without it, as the UI
    /// thread may be waiting.
    /// </param>
    public PortalCameras(Func<Task<SafeFileHandle>> openRemote) => _openRemote = openRemote;

    /// <summary>
    /// The cameras the portal shows, as PipeWire's nodes; empty, <paramref name="why"/> saying so, where they can't be
    /// read. Any thread; waits for the connection at most a few seconds.
    /// </summary>
    public IReadOnlyList<PipeWireNode> List(out string? why)
    {
        Task<PipeWireNodes> opening;
        lock (_gate)
        {
            why = "The app is closing.";
            if (_disposed) return [];
            why = null;
            if (_current is { IsClosed: true } closed)
            {
                closed.Dispose();
                _current = null;
            }
            if (_current is { } current) return current.Nodes;
            opening = _opening ??= Task.Run(OpenAsync);
        }
        // Not answered in time, it goes on opening: the next call finds it done, or waits for it again.
        if (!TryWait(opening, out why))
        {
            lock (_gate)
            {
                if (_opening == opening && opening.IsFaulted) _opening = null;
            }
            return [];
        }
        lock (_gate)
        {
            if (_opening == opening)
            {
                _opening = null;
                _current = opening.Result;
            }
            if (_current is { } current) return current.Nodes;
        }
        why = "The app is closing.";
        return [];
    }

    /// <summary>
    /// A source element (a reference of the caller's) that reads <paramref name="camera"/>, one of <see cref="List"/>'s,
    /// on the connection opened for it, which must stay open until the element is gone; 0, <paramref name="why"/>
    /// saying so, where it can't be read. Any thread but the UI's; waits as <see cref="List"/> does.
    /// </summary>
    public nint CreateSource(PipeWireNode camera, out SafeFileHandle? connection, out string? why)
    {
        connection = null;
        // The serial names this very node, where an id is given to another once it is gone; PipeWire has it from 0.3.45.
        if ((camera["object.serial"] ?? camera["node.name"]) is not { } target)
        {
            why = "PipeWire doesn't name it.";
            return 0;
        }
        var opening = Task.Run(_openRemote);
        if (!TryWait(opening, out why))
        {
            // Nobody reads what comes of it later.
            _ = opening.ContinueWith(static opened => opened.Result.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            return 0;
        }
        var source = Gst.Make("pipewiresrc");
        if (source == 0)
        {
            opening.Result.Dispose();
            why = "GStreamer's PipeWire plugin isn't installed.";
            return 0;
        }
        connection = opening.Result;
        GLib.SetInt(source, "fd"u8, (int)connection.DangerousGetHandle());
        GLib.SetString(source, "target-object"u8, target);
        return source;
    }

    /// <summary>
    /// Calls <paramref name="gone"/>, on any thread, once <paramref name="camera"/>, one of <see cref="List"/>'s, is gone
    /// (unplugged, or no longer the app's to see) or PipeWire is, until what this returns is disposed. It may be called
    /// more than once, and before this returns; it must not wait.
    /// </summary>
    public IDisposable Follow(PipeWireNode camera, Action gone)
    {
        var following = new Following(this, camera, gone);
        lock (_following) _following.Add(following);
        bool isThere;
        lock (_gate) isThere = _current is { } current && current.Nodes.Any(following.IsOf);
        // It went before it was followed.
        if (!isThere) gone();
        return following;
    }

    // On PipeWire's thread: the camera went, or with null all of them.
    private void Gone(PipeWireNode? camera)
    {
        Following[] followings;
        lock (_following) followings = [.. _following.Where(following => camera is null || following.IsOf(camera))];
        foreach (var following in followings) following.Gone();
    }

    private async Task<PipeWireNodes> OpenAsync()
    {
        var nodes = PipeWireNodes.Open(await _openRemote().ConfigureAwait(false), IsCamera, LinuxPlatform.ReportFailure, Gone);
        if (!nodes.WaitUntilListed(s_patience))
        {
            nodes.Dispose();
            throw new InvalidOperationException("PipeWire doesn't answer on the portal's connection.");
        }
        _ = nodes.WaitForAny(s_permissionPatience);
        return nodes;
    }

    // The connection may show more than the cameras, which the permission isn't for: the sound's nodes, and screens
    // that are being shared, which are video sources too.
    private static bool IsCamera(PipeWireNode node) => node["media.class"] == "Video/Source" && node["media.role"] == "Camera";

    // Whether the task completed in time; what the portal or PipeWire failed with is said, and anything else thrown.
    private static bool TryWait(Task task, out string? why)
    {
        why = null;
        try
        {
            if (task.Wait(s_patience)) return true;
            why = "The desktop portal or PipeWire doesn't answer.";
        }
        catch (AggregateException e) when (e.InnerException is DBusException or InvalidDBusMessageException or IOException or InvalidOperationException)
        {
            why = e.InnerException.Message;
        }
        return false;
    }

    /// <summary>Lets go of the connection that follows the cameras; those shown go on until their sessions end.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _current?.Dispose();
            _current = null;
            _ = _opening?.ContinueWith(static opened => opened.Result.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            _opening = null;
        }
    }

    private sealed class Following(PortalCameras owner, PipeWireNode camera, Action gone) : IDisposable
    {
        public Action Gone { get; } = gone;

        // An id is given to another node once its own is gone.
        public bool IsOf(PipeWireNode node) => node.Id == camera.Id && node["object.serial"] == camera["object.serial"];

        public void Dispose()
        {
            lock (owner._following) owner._following.Remove(this);
        }
    }
}
