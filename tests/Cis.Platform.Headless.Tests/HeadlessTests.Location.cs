namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    [Fact]
    public async Task Where_the_device_is_is_told_once_the_user_allows_it_as_far_apart_as_asked_until_ended()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { UsageDescriptions = [PermissionKind.Location] });
        platform.Launch(new RecordingApplication { ViewCount = 0 });
        var location = platform.Location!;
        var here = new Location(48.8606, 2.3376, 25, null, DateTimeOffset.UnixEpoch);
        location.MoveTo(here);
        Assert.Equal(PermissionKind.Location, Assert.Throws<PermissionRequiredException>(() => location.Start(LocationAccuracy.Best, _ => { }, _ => { })).Permission);

        var asked = platform.Permissions!.RequestAsync(PermissionKind.Location);
        platform.Permissions.Answer(PermissionKind.Location, allow: true);
        platform.RunPending();
        Assert.Equal(PermissionStatus.Granted, await asked);

        var (best, street, failed) = (new List<Location>(), new List<Location>(), new List<string>());
        using var first = location.Start(LocationAccuracy.Best, best.Add, failed.Add);
        var second = location.Start(LocationAccuracy.Street, street.Add, failed.Add);
        // In posted work, never in the call that starts it.
        Assert.Empty(best);
        platform.RunPending();
        // Some eleven meters north, then some hundred and eleven.
        location.MoveTo(here with { Latitude = here.Latitude + 0.0001 });
        location.MoveTo(here with { Latitude = here.Latitude + 0.001 });
        platform.RunPending();
        Assert.Equal(3, best.Count);
        Assert.Equal([here, here with { Latitude = here.Latitude + 0.001 }], street);
        Assert.Throws<ArgumentException>(() => location.MoveTo(here with { Latitude = 91 }));

        location.MoveTo(here);
        second.Dispose();
        platform.RunPending();
        Assert.Equal(4, best.Count);
        Assert.Equal(2, street.Count);
        Assert.Equal([LocationAccuracy.Best], location.Asking);

        location.Fail("The location service is off.");
        location.MoveTo(here);
        platform.RunPending();
        Assert.Equal(4, best.Count);
        Assert.Equal(["The location service is off."], failed);
        Assert.Empty(location.Asking);
        Assert.Null(((IPlatform)new HeadlessPlatform(new HeadlessOptions { HasLocation = false })).Location);
    }

    [Fact]
    public void The_distance_between_two_places_is_along_the_ground()
    {
        var paris = new Location(48.8566, 2.3522, 0, null, default);
        var london = new Location(51.5074, -0.1278, 0, null, default);
        Assert.Equal(343_500, paris.DistanceTo(london), 1_000.0);
        Assert.Equal(0, paris.DistanceTo(paris));
        // Across the date line, the short way.
        Assert.Equal(111_195, new Location(0, 179.5, 0, null, default).DistanceTo(new Location(0, -179.5, 0, null, default)), 10.0);
    }
}
