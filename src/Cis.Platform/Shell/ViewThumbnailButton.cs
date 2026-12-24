using Cis.Graphics;

namespace Cis.Platform;

/// <summary>
/// A button under the preview the system shows of a window from its icon (<see cref="IPlatformView.TrySetThumbnailButtons"/>):
/// on Windows, the thumbnail toolbar of its taskbar button, as a music player's Play and Next.
/// </summary>
/// <param name="Icon">
/// Its icon, a template: its alpha says what shows, drawn in the color of the system's own there. Square, large enough
/// for the screen (32 pixels).
/// </param>
/// <param name="ToolTip">What it does, shown as its tooltip and read by assistive technology.</param>
/// <param name="Pressed">What pressing it calls, on the UI thread; the window stays where it is.</param>
public sealed record ViewThumbnailButton(Bitmap Icon, string ToolTip, Action Pressed)
{
    /// <summary>How many a window shows at most.</summary>
    public const int Most = 7;

    /// <summary>Whether it can be pressed; shown dimmed when not.</summary>
    public bool IsEnabled { get; init; } = true;

    /// <summary>Whether pressing it puts the preview away.</summary>
    public bool ClosesPreview { get; init; }
}
