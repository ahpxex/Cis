namespace Cis.Platform.Headless;

/// <summary>
/// Where the device is (<see cref="IPlatform.Location"/>): where the test puts it (<see cref="MoveTo"/>), nowhere known
/// at first. What the app started hears of each move, as posted work, once it is as far as the accuracy it asked for
/// says.
/// </summary>
public sealed class HeadlessLocation : ILocationService
{
    private readonly HeadlessPlatform _platform;
    private readonly List<Updates> _updates = [];
    private Location? _current;

    internal HeadlessLocation(HeadlessPlatform platform) => _platform = platform;

    /// <summary>How exactly each of the app's <see cref="ILocationService.Start"/>s still going on wants it, in order.</summary>
    public IReadOnlyList<LocationAccuracy> Asking => [.. _updates.Select(updates => updates.Accuracy)];

    /// <summary>The device is at <paramref name="location"/> now.</summary>
    /// <exception cref="ArgumentException">There is no such place on earth.</exception>
    public void MoveTo(Location location)
    {
        if (!location.IsOnEarth) throw new ArgumentException($"{location} isn't a place on earth.", nameof(location));
        _current = location;
        foreach (var updates in _updates.ToArray()) updates.Tell(location);
    }

    /// <summary>The system can't say where the device is any more, for <paramref name="reason"/>: the user turned its location service off, say.</summary>
    public void Fail(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        _current = null;
        foreach (var updates in _updates.ToArray()) updates.Fail(reason);
    }

    /// <inheritdoc/>
    public IDisposable Start(LocationAccuracy accuracy, Action<Location> moved, Action<string> failed)
    {
        ArgumentNullException.ThrowIfNull(moved);
        ArgumentNullException.ThrowIfNull(failed);
        _platform.Dispatcher.VerifyAccess();
        if (!IsAllowed) throw new PermissionRequiredException(PermissionKind.Location, "The user hasn't let the app know where the device is.");
        var updates = new Updates(this, accuracy, moved, failed);
        _updates.Add(updates);
        if (_current is { } current) updates.Tell(current);
        return updates;
    }

    private bool IsAllowed => _platform.Permissions is not { } permissions || permissions.Status(PermissionKind.Location) == PermissionStatus.Granted;

    /// <summary>The user changed the permission: taken back, nothing more is told.</summary>
    internal void PermissionChanged()
    {
        if (IsAllowed) return;
        foreach (var updates in _updates.ToArray()) updates.Fail("The user doesn't let the app know where the device is any more.");
    }

    private sealed class Updates(HeadlessLocation service, LocationAccuracy accuracy, Action<Location> moved, Action<string> failed) : IDisposable
    {
        private Location? _told;
        private bool _ended;

        public LocationAccuracy Accuracy => accuracy;

        public void Tell(Location location)
        {
            if (_told is { } last && last.DistanceTo(location) < ILocationService.DistanceFor(accuracy)) return;
            _told = location;
            service._platform.Dispatcher.Post(() =>
            {
                if (!_ended) moved(location);
            });
        }

        public void Fail(string reason)
        {
            _ = service._updates.Remove(this);
            service._platform.Dispatcher.Post(() =>
            {
                if (_ended) return;
                _ended = true;
                failed(reason);
            });
        }

        public void Dispose()
        {
            _ended = true;
            _ = service._updates.Remove(this);
        }
    }
}
