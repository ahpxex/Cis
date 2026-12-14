using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A camera's pictures for the app (the platform's <see cref="ICameraSession"/>): <see cref="Video"/> is what a
/// <see cref="VideoView"/> shows (<c>VideoView(source: feed.Video)</c>), <see cref="IsRunning"/> and <see cref="Error"/>
/// are signals a view binds to. Used on the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// The camera needs the user's permission (<see cref="PermissionKind.Camera"/>), which a feed never asks for: started
/// without it, it doesn't run, and <see cref="Error"/> says so; the app asks first, as the user starts what needs the
/// camera (<see cref="PermissionCenter.RequestAsync"/>). A camera that can't open (none connected, another app holds it)
/// and one the system stops (unplugged) read the same way.
/// </para>
/// <para>
/// Made in a block with <c>UseCamera</c>, it belongs to the block (the camera stops with it) and comes to life when its
/// window opens. The camera turns on only when the app starts it, so the app decides when the user sees it come on.
/// </para>
/// </remarks>
public sealed class CameraFeed : IDisposable
{
    private const string NoCameras = "This platform has no cameras.";

    private readonly Signal<bool> _running = new(false);
    private readonly Signal<string?> _error = new(null);
    private readonly Signal<CameraDevice?> _camera = new(null);
    private readonly Action _stopped;
    private IPlatform? _platform;
    private ICameraSession? _session;
    private bool _startWhenAttached;
    private CameraDevice? _startWith;
    private bool _disposed;

    // One that comes to life when its window opens (UseCamera).
    internal CameraFeed() => _stopped = StoppedBySystem;

    /// <summary>Where the camera's pictures are, the newest winning; cleared as it stops.</summary>
    public VideoSurface Video { get; } = new();

    /// <summary>Whether the camera runs. Tracked.</summary>
    public IReadOnlySignal<bool> IsRunning => _running;

    /// <summary>
    /// Why the camera didn't start or stopped on its own (not allowed, none connected, unplugged), as the system says;
    /// null while it runs or after the app stopped it. Tracked.
    /// </summary>
    public IReadOnlySignal<string?> Error => _error;

    /// <summary>The camera shown, while it runs; else null. Tracked.</summary>
    public IReadOnlySignal<CameraDevice?> Camera => _camera;

    /// <summary>The cameras the system has now, built in first; none before the window opens, or where the platform has none.</summary>
    public IReadOnlyList<CameraDevice> Cameras => _platform?.Media?.Cameras ?? [];

    /// <summary>
    /// Starts showing <paramref name="camera"/> (the system's first when null), stopping the one shown; before the
    /// window opens, once it does. When it can't, it doesn't run and <see cref="Error"/> says why.
    /// </summary>
    public void Start(CameraDevice? camera = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_platform is null)
        {
            _startWhenAttached = true;
            _startWith = camera;
            return;
        }
        Release();
        if (_platform.Media is not { } media)
        {
            Show(null, NoCameras);
            return;
        }
        try
        {
            var session = media.StartCamera(Video, camera);
            _session = session;
            session.Stopped += _stopped;
            Show(session.Camera, null);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or InvalidOperationException)
        {
            Show(null, e.Message);
        }
    }

    /// <summary>Stops the camera; the pictures go with it.</summary>
    public void Stop()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _startWhenAttached = false;
        Release();
        Show(null, null);
    }

    /// <summary>Stops the camera, for good.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _startWhenAttached = false;
        Release();
    }

    /// <summary>Gives it the platform, and starts the camera if the app asked before.</summary>
    internal void Attach(IPlatform platform)
    {
        if (_disposed || _platform is not null) return;
        _platform = platform;
        if (!_startWhenAttached) return;
        _startWhenAttached = false;
        Start(_startWith);
    }

    // The session goes; once it no longer writes, so do its pictures.
    private void Release()
    {
        if (_session is not { } session) return;
        _session = null;
        session.Stopped -= _stopped;
        session.Dispose();
        Video.Clear();
    }

    private void StoppedBySystem()
    {
        if (_session is not { } session) return;
        var error = session.Error ?? "The camera stopped.";
        Release();
        Show(null, error);
    }

    private void Show(CameraDevice? camera, string? error)
    {
        _camera.Value = camera;
        _error.Value = error;
        _running.Value = camera is not null;
    }
}
