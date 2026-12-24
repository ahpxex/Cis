using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// Where the device is, for the app (the platform's <see cref="ILocationService"/>): <see cref="Current"/>,
/// <see cref="IsRunning"/> and <see cref="Error"/> are signals a view binds to. Used on the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// It needs the user's permission (<see cref="PermissionKind.Location"/>), which a feed never asks for: started without
/// it, it doesn't run, and <see cref="Error"/> says so; the app asks first, as the user starts what needs the location
/// (<see cref="PermissionCenter.RequestAsync"/>). A platform that can't tell the location
/// (<see cref="Application.SupportsLocation"/>), and one that stops (the user took the permission back), read the same way.
/// </para>
/// <para>
/// Made in a block with <c>UseLocation</c>, it belongs to the block and comes to life when its window opens; an app that
/// follows the location without a window has one of its own (<see cref="Application.FollowLocation"/>). The system looks
/// for the location only while a feed runs, which on some shows the user that it does.
/// </para>
/// </remarks>
public sealed class LocationFeed : IDisposable
{
    private const string NoLocation = "This platform can't tell where the device is.";

    private readonly Signal<bool> _running = new(false);
    private readonly Signal<string?> _error = new(null);
    private readonly Signal<Location?> _current = new(null);
    private IPlatform? _platform;
    private IDisposable? _updates;
    // Which start the updates told are of: one the app ended can still have told a last one.
    private int _starts;
    private LocationAccuracy? _startWhenAttached;
    private bool _disposed;

    // One that comes to life when its window opens (UseLocation).
    internal LocationFeed()
    {
    }

    /// <summary>
    /// Where the device is, as last told; null until the system knows. What was told last stays as the feed stops: its
    /// <see cref="Location.Time"/> says how old it is. Tracked.
    /// </summary>
    public IReadOnlySignal<Location?> Current => _current;

    /// <summary>Whether the feed follows the location, known already or not. Tracked.</summary>
    public IReadOnlySignal<bool> IsRunning => _running;

    /// <summary>Why it didn't start or stopped on its own (not allowed, the system's location service turned off); null while it runs or after the app stopped it. Tracked.</summary>
    public IReadOnlySignal<string?> Error => _error;

    /// <summary>
    /// Starts following the location, as exactly as <paramref name="accuracy"/> (the coarser, the less power it takes),
    /// in place of a start before it; before the window opens, once it does. When it can't, it doesn't run and
    /// <see cref="Error"/> says why.
    /// </summary>
    public void Start(LocationAccuracy accuracy = LocationAccuracy.Street)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_platform is null)
        {
            _startWhenAttached = accuracy;
            return;
        }
        Release();
        if (_platform.Location is not { } location)
        {
            Show(false, NoLocation);
            return;
        }
        var start = _starts;
        try
        {
            _updates = location.Start(accuracy, place =>
            {
                if (start == _starts) _current.Value = place;
            }, reason =>
            {
                if (start != _starts) return;
                Release();
                Show(false, reason);
            });
            Show(true, null);
        }
        catch (PermissionRequiredException e)
        {
            Show(false, e.Message);
        }
    }

    /// <summary>Stops following it; <see cref="Current"/> stays what it was.</summary>
    public void Stop()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _startWhenAttached = null;
        Release();
        Show(false, null);
    }

    /// <summary>Stops following it, for good.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _startWhenAttached = null;
        Release();
    }

    /// <summary>Gives it the platform, and starts it if the app asked before.</summary>
    internal void Attach(IPlatform platform)
    {
        if (_disposed || _platform is not null) return;
        _platform = platform;
        if (_startWhenAttached is not { } accuracy) return;
        _startWhenAttached = null;
        Start(accuracy);
    }

    private void Release()
    {
        _starts++;
        _updates?.Dispose();
        _updates = null;
    }

    private void Show(bool running, string? error)
    {
        _error.Value = error;
        _running.Value = running;
    }
}
