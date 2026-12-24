namespace Cis.Platform;

/// <summary>How exactly a location is wanted (<see cref="ILocationService.Start"/>): the coarser, the less power it takes.</summary>
public enum LocationAccuracy : byte
{
    /// <summary>The town: a few kilometers, from the network the computer is on.</summary>
    City,

    /// <summary>The street: about a hundred meters, from the wireless networks around.</summary>
    Street,

    /// <summary>As exactly as the device can tell, with its satellite receiver where it has one.</summary>
    Best,
}

/// <summary>Where the device is, as the system last found out (<see cref="ILocationService"/>).</summary>
/// <param name="Latitude">Degrees north of the equator, from -90 to 90 (WGS 84).</param>
/// <param name="Longitude">Degrees east of Greenwich, from -180 to 180.</param>
/// <param name="Accuracy">The radius in meters of the circle the device is in, as far as the system can tell.</param>
/// <param name="Altitude">Meters above the sea; null where the system doesn't say.</param>
/// <param name="Time">When it was found out: the first may be from before the app asked.</param>
public readonly record struct Location(double Latitude, double Longitude, double Accuracy, double? Altitude, DateTimeOffset Time)
{
    /// <summary>Whether it is a place on earth: what a system says before it knows, or by mistake, may not be. Those told are.</summary>
    public bool IsOnEarth => Math.Abs(Latitude) <= 90 && Math.Abs(Longitude) <= 180 && Accuracy >= 0;

    /// <summary>The distance to <paramref name="other"/> in meters along the ground, the earth taken as a sphere (half a percent off at most).</summary>
    public double DistanceTo(Location other)
    {
        const double EarthRadius = 6_371_009;
        var (from, to) = (double.DegreesToRadians(Latitude), double.DegreesToRadians(other.Latitude));
        var (north, east) = (Math.Sin((to - from) / 2), Math.Sin(double.DegreesToRadians(other.Longitude - Longitude) / 2));
        return 2 * EarthRadius * Math.Asin(Math.Min(1, Math.Sqrt((north * north) + (Math.Cos(from) * Math.Cos(to) * east * east))));
    }
}

/// <summary>
/// Where the device is (<see cref="IPlatform.Location"/>), if the user lets the app know: the app asks for
/// <see cref="PermissionKind.Location"/> first.
/// </summary>
public interface ILocationService
{
    /// <summary>How far in meters the device moves before a new location is told, for <paramref name="accuracy"/>.</summary>
    static double DistanceFor(LocationAccuracy accuracy) => accuracy switch
    {
        LocationAccuracy.City => 1000,
        LocationAccuracy.Street => 50,
        _ => 0,
    };

    /// <summary>
    /// Starts telling the app where the device is: once the system knows, which can take seconds, then as it moves (by a
    /// kilometer for <see cref="LocationAccuracy.City"/>, fifty meters for <see cref="LocationAccuracy.Street"/>).
    /// Until the system knows, nothing is told. Called on the UI thread.
    /// </summary>
    /// <param name="accuracy">How exactly.</param>
    /// <param name="moved">Called on the UI thread with each location.</param>
    /// <param name="failed">
    /// Called on the UI thread, at most once and with the reason, when no location will come: the system's location
    /// service is off or has no way to tell, or the user took the permission back. Nothing is told after it.
    /// </param>
    /// <returns>Ends it when disposed: nothing is told after, and the system stops looking once no one asks.</returns>
    /// <exception cref="PermissionRequiredException">The user hasn't allowed it: the call never asks.</exception>
    IDisposable Start(LocationAccuracy accuracy, Action<Location> moved, Action<string> failed);
}
