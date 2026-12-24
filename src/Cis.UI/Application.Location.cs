using Cis.Platform;

namespace Cis.UI;

// Where the device is (IPlatform.Location).
public partial class Application
{
    /// <summary>
    /// Whether the platform can tell where the device is, if the user allows it (<see cref="PermissionKind.Location"/>);
    /// false before launch, and on a Linux desktop without GeoClue.
    /// </summary>
    public bool SupportsLocation => LaunchedPlatform?.Location is not null;

    /// <summary>
    /// Follows where the device is, for an app that does so without a window (in a view, <c>UseLocation</c>): the feed runs
    /// until the app stops or disposes it, or says why it doesn't (<see cref="LocationFeed.Error"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched.</exception>
    public LocationFeed FollowLocation(LocationAccuracy accuracy = LocationAccuracy.Street)
    {
        var feed = new LocationFeed();
        feed.Attach(LaunchedPlatform ?? throw new InvalidOperationException("The app hasn't launched yet."));
        feed.Start(accuracy);
        return feed;
    }
}
