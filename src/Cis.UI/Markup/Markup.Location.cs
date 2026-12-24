using Cis.Platform;

namespace Cis.UI;

// Following where the device is in a block.
public static partial class Markup
{
    /// <summary>
    /// Where the device is, for the block (<see cref="LocationFeed"/>): <c>var here = UseLocation(); Label(() =&gt;
    /// here.Current.Value is { } place ? $"{place.Latitude}, {place.Longitude}" : "Not known"); Button("Find Me",
    /// onClick: () =&gt; here.Start())</c>.
    /// </summary>
    /// <remarks>
    /// It belongs to the block: when what the block built goes, it stops. It comes to life when the window opens; with
    /// <paramref name="start"/> it starts then, which needs the user's permission (<see cref="PermissionKind.Location"/>)
    /// asked for before: the feed asks nothing.
    /// </remarks>
    /// <param name="start">Whether it starts as soon as the window is open.</param>
    /// <param name="accuracy">How exactly <paramref name="start"/> follows it.</param>
    /// <exception cref="InvalidOperationException">Called outside a content block, or in one not built for a window.</exception>
    [RequiresContentBlock]
    public static LocationFeed UseLocation(bool start = false, LocationAccuracy accuracy = LocationAccuracy.Street)
    {
        var window = UseWindow();
        var feed = new LocationFeed();
        if (start) feed.Start(accuracy);
        OnCleanup(feed.Dispose);
        window.WhenOpened(_ => feed.Attach(window.Platform ?? throw new InvalidOperationException("An open window has a platform.")));
        return feed;
    }
}
