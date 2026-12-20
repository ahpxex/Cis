namespace Cis.Platform.Linux;

/// <summary>The window's accessibility: the handler's tree, read over AT-SPI2 (roadmap 2.3 item 9).</summary>
/// <remarks>
/// Until the tree is served on the accessibility bus nothing reads it, and the contract is that changes and
/// announcements are told only to a reader that read the tree: they go nowhere.
/// </remarks>
internal sealed partial class LinuxView
{
    public void NotifyAccessibilityChanged(IAccessibilityNode? node, AccessibilityChanges changes)
    {
    }

    public void Announce(string message, AnnouncementPriority priority)
    {
    }
}
