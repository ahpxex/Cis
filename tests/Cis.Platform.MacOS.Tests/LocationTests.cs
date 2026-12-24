using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// Where the Mac is (<see cref="MacLocation"/>), as far as it goes without asking the user or learning where this Mac is:
/// what is asked of Core Location, what a <c>CLLocation</c> of the test's own reads as, and which failures last.
/// </summary>
public sealed unsafe class LocationTests
{
    [Fact]
    public void A_location_object_reads_as_the_place_it_says()
    {
        using var pool = AutoreleasePool.Push();
        Frameworks.EnsureCoreLocationLoaded();
        var time = new DateTimeOffset(2026, 12, 25, 1, 2, 3, TimeSpan.Zero);
        Assert.Equal(new Location(48.8606, 2.3376, 25, 35.5, time), MacLocation.Read(CLLocation(48.8606, 2.3376, 35.5, 25, 10, time)));
        // A vertical accuracy that isn't positive: the altitude isn't known.
        Assert.Equal(new Location(-33.85, 151.2, 65, null, time), MacLocation.Read(CLLocation(-33.85, 151.2, 35.5, 65, -1, time)));
        // A negative horizontal accuracy: nor is the place.
        Assert.False(MacLocation.Read(CLLocation(0, 0, 0, -1, -1, time)).IsOnEarth);
    }

    [Fact]
    public void The_system_is_asked_as_exactly_as_the_app_asks_and_no_nearer_together()
    {
        Assert.Equal((3000, 1000), MacLocation.Asked(LocationAccuracy.City));
        Assert.Equal((100, 50), MacLocation.Asked(LocationAccuracy.Street));
        // kCLLocationAccuracyBest and kCLDistanceFilterNone.
        Assert.Equal((-1, -1), MacLocation.Asked(LocationAccuracy.Best));
    }

    [Fact]
    public void Only_a_failure_that_lasts_is_told()
    {
        // CLError: the location unknown for now, and the network.
        Assert.Null(MacLocation.LastingFailure(0, "unknown"));
        Assert.Null(MacLocation.LastingFailure(2, "network"));
        Assert.Contains("doesn't let the app know", MacLocation.LastingFailure(1, "denied"), StringComparison.Ordinal);
        Assert.Equal("as the system says", MacLocation.LastingFailure(3, "as the system says"));
    }

    private static nint CLLocation(double latitude, double longitude, double altitude, double accuracy, double verticalAccuracy, DateTimeOffset time)
    {
        var date = Msg.Send(ObjCRuntime.GetClass("NSDate"), Sel.Get("dateWithTimeIntervalSince1970:"), (double)time.ToUnixTimeSeconds());
        var location = ((delegate* unmanaged<nint, nint, CGPoint, double, double, double, nint, nint>)Msg.Handle)(
            Msg.Send(ObjCRuntime.GetClass("CLLocation"), Sel.Get("alloc")), Sel.Get("initWithCoordinate:altitude:horizontalAccuracy:verticalAccuracy:timestamp:"),
            new CGPoint(latitude, longitude), altitude, accuracy, verticalAccuracy, date);
        return Msg.Send(location, Sel.Get("autorelease"));
    }
}
