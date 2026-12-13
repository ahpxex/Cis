namespace Cis.Platform.Headless.Tests;

/// <summary>Announcements to assistive technology (<see cref="IPlatformView.Announce"/>), as the headless backend records them.</summary>
public partial class HeadlessTests
{
    [Fact]
    public void Announcements_are_heard_only_once_the_tree_was_read_and_in_order()
    {
        var platform = new HeadlessPlatform();
        var view = (HeadlessView)platform.CreateView(new ViewOptions(), new RecordingHandler());
        view.Announce("Before anyone reads", AnnouncementPriority.Assertive);
        Assert.Empty(view.Announcements);

        _ = view.Accessibility;
        view.Announce("Saved", AnnouncementPriority.Polite);
        view.Announce("", AnnouncementPriority.Polite);
        view.Announce("Connection lost", AnnouncementPriority.Assertive);
        Assert.Equal([("Saved", AnnouncementPriority.Polite), ("Connection lost", AnnouncementPriority.Assertive)], view.Announcements);

        view.Dispose();
        Assert.Throws<ObjectDisposedException>(() => view.Announce("After", AnnouncementPriority.Polite));
    }
}
