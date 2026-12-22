using Cis.Interop.Linux;
using Microsoft.Win32.SafeHandles;

namespace Cis.Platform.Linux;

/// <summary>
/// A sandboxed app's cameras: those on the PipeWire connection the desktop portal gives an app the user allowed the
/// camera (<see cref="CameraPortal.OpenPipeWireRemoteAsync"/>), which nothing else in the sandbox shows. The connection
/// is opened as a camera is first asked for, and again where PipeWire ended it (it was restarted).
/// </summary>
internal sealed class PortalCameras : IDisposable
{
    // How long a camera's listing waits for the portal and PipeWire, which answer in milliseconds, before it goes on
    // without them: it may be the UI thread's.
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(3);

    private readonly Func<Task<SafeFileHandle>> _openRemote;
    private readonly Lock _gate = new();
    // Under the gate.
    private Task<PortalCameraRemote>? _opening;
    private PortalCameraRemote? _current;
    private bool _disposed;

    /// <param name="openRemote">
    /// Opens the portal's PipeWire connection; called off the UI thread, and must complete without it, as the UI thread
    /// may be waiting.
    /// </param>
    public PortalCameras(Func<Task<SafeFileHandle>> openRemote) => _openRemote = openRemote;

    /// <summary>
    /// The connection that shows the cameras, a reference of the caller's (<see cref="PortalCameraRemote.Release"/>), or
    /// null where there is none, <paramref name="why"/> saying so. Any thread; waits for it at most a few seconds.
    /// </summary>
    public PortalCameraRemote? Acquire(out string? why)
    {
        Task<PortalCameraRemote> opening;
        lock (_gate)
        {
            why = "The app is closing.";
            if (_disposed) return null;
            why = null;
            if (_current is { IsClosed: true } closed)
            {
                closed.Release();
                _current = null;
            }
            if (_current is { } current) return current.AddReference();
            opening = _opening ??= Task.Run(async () => PortalCameraRemote.Open(await _openRemote().ConfigureAwait(false)));
        }
        try
        {
            if (!opening.Wait(s_patience))
            {
                // It goes on opening: the next call finds it done, or waits for it again.
                why = "The desktop portal or PipeWire doesn't answer.";
                return null;
            }
        }
        catch (AggregateException e) when (e.InnerException is DBusException or InvalidDBusMessageException or IOException or InvalidOperationException)
        {
            lock (_gate)
            {
                if (_opening == opening) _opening = null;
            }
            why = e.InnerException.Message;
            return null;
        }
        lock (_gate)
        {
            if (_opening == opening)
            {
                _opening = null;
                _current = opening.Result;
            }
            if (_current is { } current) return current.AddReference();
        }
        why = "The app is closing.";
        return null;
    }

    /// <summary>Lets go of the connection, which ends once no camera session reads it.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _current?.Release();
            _current = null;
            _ = _opening?.ContinueWith(static opened => opened.Result.Release(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            _opening = null;
        }
    }
}

/// <summary>
/// A PipeWire connection of the portal's and the cameras on it, as GStreamer's PipeWire device provider follows them.
/// Held by references: each camera session keeps one while its pipeline reads the connection.
/// </summary>
/// <remarks>
/// GStreamer's PipeWire plugin connects a descriptor once and shares that between the provider and the sources reading
/// its cameras, by the descriptor's number, for as long as any of them uses it. So the provider stays started for as
/// long as the descriptor is open (a second connection on the same socket would be refused), and the descriptor stays
/// open until the last source is gone (its number, reused, would find the old connection).
/// </remarks>
internal sealed unsafe class PortalCameraRemote
{
    private readonly SafeFileHandle _socket;
    private readonly nint _provider;
    private int _references = 1;

    private PortalCameraRemote(SafeFileHandle socket, nint provider)
    {
        _socket = socket;
        _provider = provider;
    }

    /// <summary>Whether PipeWire ended the connection: its cameras are gone, whatever comes after it.</summary>
    public bool IsClosed
    {
        get
        {
            var poll = new Libc.PollFd { Fd = (int)_socket.DangerousGetHandle() };
            return Libc.poll(&poll, 1, 0) > 0 && (poll.Revents & (Libc.POLLHUP | Libc.POLLERR)) != 0;
        }
    }

    /// <summary>
    /// Reads the cameras on <paramref name="socket"/>, which is the remote's from now; blocks until PipeWire said which
    /// there are.
    /// </summary>
    /// <exception cref="InvalidOperationException">GStreamer has no PipeWire plugin, or one that can't be given a connection.</exception>
    public static PortalCameraRemote Open(SafeFileHandle socket)
    {
        nint provider = 0;
        try
        {
            provider = CreateProvider();
            if (provider == 0) throw new InvalidOperationException("GStreamer's PipeWire plugin isn't installed.");
            if (!GLib.HasProperty(provider, "fd"u8)) throw new InvalidOperationException("GStreamer's PipeWire plugin is older than 0.3.64, which can't read the portal's cameras.");
            GLib.SetInt(provider, "fd"u8, (int)socket.DangerousGetHandle());
            if (GStreamer.gst_device_provider_start(provider) == 0) throw new InvalidOperationException("GStreamer's PipeWire plugin can't read the portal's connection.");
            return new PortalCameraRemote(socket, provider);
        }
        catch
        {
            if (provider != 0) GStreamer.gst_object_unref(provider);
            socket.Dispose();
            throw;
        }
    }

    // A provider of the remote's own: the one its factory gives is the process's, which the device monitor reads PipeWire
    // itself through.
    private static nint CreateProvider()
    {
        nint found;
        fixed (byte* name = "pipewiredeviceprovider"u8)
        {
            found = GStreamer.gst_device_provider_factory_find(name);
        }
        if (found == 0) return 0;
        var factory = GStreamer.gst_plugin_feature_load(found);
        GStreamer.gst_object_unref(found);
        if (factory == 0) return 0;
        var provider = GLib.g_object_new_with_properties(GStreamer.gst_device_provider_factory_get_device_provider_type(factory), 0, null, null);
        GStreamer.gst_object_unref(factory);
        return provider == 0 ? 0 : GStreamer.gst_object_ref_sink(provider);
    }

    /// <summary>The video sources on the connection now: a list of references, the caller's, null for none.</summary>
    public GLib.List* GetDevices() => GStreamer.gst_device_provider_get_devices(_provider);

    /// <summary>Another reference to the connection; the caller holds one already, or the lock of the one who does.</summary>
    public PortalCameraRemote AddReference()
    {
        Interlocked.Increment(ref _references);
        return this;
    }

    /// <summary>Lets go of a reference: with the last, the connection ends. Any thread.</summary>
    public void Release()
    {
        if (Interlocked.Decrement(ref _references) != 0) return;
        GStreamer.gst_device_provider_stop(_provider);
        GStreamer.gst_object_unref(_provider);
        _socket.Dispose();
    }
}
