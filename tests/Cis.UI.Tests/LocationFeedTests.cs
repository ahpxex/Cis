using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Where the device is, in a view (<see cref="LocationFeed"/>, <c>UseLocation</c>) and without one, told by the Headless platform.</summary>
public class LocationFeedTests
{
    private static readonly Location s_here = new(48.8606, 2.3376, 25, 35, new DateTimeOffset(2026, 12, 25, 1, 2, 3, TimeSpan.Zero));

    private static HeadlessOptions Options(PermissionStatus status = PermissionStatus.Granted) => new()
    {
        PermissionStatuses = new Dictionary<PermissionKind, PermissionStatus> { [PermissionKind.Location] = status },
        UsageDescriptions = [PermissionKind.Location],
    };

    [Fact]
    public void A_feed_started_with_its_window_shows_where_the_device_is_as_it_moves_until_the_block_goes()
    {
        LocationFeed? feed = null;
        Label? label = null;
        var shown = new Signal<bool>(true);
        using var ui = new UIHarness(Window("Here", size: new Size(300, 120), content: () => Show(() => shown.Value, () =>
        {
            feed = UseLocation(start: true, accuracy: LocationAccuracy.City);
            label = Label(() => feed.Current.Value is { } place ? $"{place.Latitude:0.00}" : "Looking");
        })), Options());
        ui.Frames();
        var location = ui.Platform.Location!;
        Assert.Equal([LocationAccuracy.City], location.Asking);
        Assert.True(feed!.IsRunning.Value);
        Assert.Equal("Looking", label!.Text);

        location.MoveTo(s_here);
        ui.Frames();
        Assert.Equal("48.86", label.Text);
        // A street further isn't another town.
        location.MoveTo(s_here with { Latitude = 48.861 });
        ui.Frames();
        Assert.Equal(s_here, feed.Current.Value);
        location.MoveTo(s_here with { Latitude = 48.9 });
        ui.Frames();
        Assert.Equal("48.90", label.Text);

        shown.Value = false;
        ui.Frames();
        Assert.Empty(location.Asking);
        Assert.Throws<ObjectDisposedException>(() => feed.Start());
    }

    [Fact]
    public void It_never_asks_and_says_why_it_doesnt_run()
    {
        LocationFeed? feed = null;
        using var ui = new UIHarness(Window("Here", size: new Size(300, 120), content: () => feed = UseLocation()), Options(PermissionStatus.NotDetermined));
        ui.Frames();
        Assert.False(feed!.IsRunning.Value);
        Assert.Null(feed.Error.Value);

        feed.Start();
        Assert.False(feed.IsRunning.Value);
        Assert.Equal("The user hasn't let the app know where the device is.", feed.Error.Value);
        Assert.Empty(ui.Platform.Permissions!.Asking);

        ui.Platform.Permissions.SetStatus(PermissionKind.Location, PermissionStatus.Granted);
        feed.Start(LocationAccuracy.Best);
        Assert.True(feed.IsRunning.Value);
        Assert.Null(feed.Error.Value);
        ui.Platform.Location!.MoveTo(s_here);
        // Stopped before it was told: nothing more is, though the app starts again.
        feed.Stop();
        feed.Start();
        Assert.Null(feed.Current.Value);
        ui.Frames();
        Assert.Equal(s_here, feed.Current.Value);

        // The user takes it back: what was known stays, and is as old as it says.
        ui.Platform.Permissions.SetStatus(PermissionKind.Location, PermissionStatus.Denied);
        ui.Frames();
        Assert.False(feed.IsRunning.Value);
        Assert.Contains("any more", feed.Error.Value, StringComparison.Ordinal);
        Assert.Equal(s_here, feed.Current.Value);
        feed.Stop();
        Assert.Null(feed.Error.Value);
    }

    [Fact]
    public void Where_the_platform_cant_tell_a_feed_says_so()
    {
        LocationFeed? feed = null;
        using var ui = new UIHarness(Window("Here", size: new Size(300, 120), content: () => feed = UseLocation(start: true)), Options() with { HasLocation = false });
        ui.Frames();
        Assert.False(feed!.IsRunning.Value);
        Assert.Equal("This platform can't tell where the device is.", feed.Error.Value);
    }
}
