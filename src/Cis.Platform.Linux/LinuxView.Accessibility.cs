namespace Cis.Platform.Linux;

/// <summary>The window's accessibility: the handler's tree, served over AT-SPI2 by the platform's <see cref="AtspiBridge"/>.</summary>
/// <remarks>
/// The bridge reads the tree only once assistive technology does, and tells the changes and announcements the handler
/// pushes only from then on, while a listener wants them; with nobody reading, they go nowhere.
/// </remarks>
internal sealed partial class LinuxView : IAtspiWindow
{
    public void NotifyAccessibilityChanged(IAccessibilityNode? node, AccessibilityChanges changes)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        _platform.Accessibility?.Notify(this, node, changes);
    }

    public void Announce(string message, AnnouncementPriority priority)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        ArgumentNullException.ThrowIfNull(message);
        if (message.Length == 0) return;
        _platform.Accessibility?.Announce(this, message, priority);
    }

    bool IAtspiWindow.IsOpen => !_closed;

    string IAtspiWindow.Title => _title;

    Size IAtspiWindow.Size => _metrics.Size;

    bool IAtspiWindow.IsShown => _reportedVisible;

    bool IAtspiWindow.IsActive => _focused;

    bool IAtspiWindow.IsResizable => (_abilities & WindowAbilities.Resize) != 0;

    IAccessibilityTree? IAtspiWindow.Tree => _handler.Accessibility;
}
