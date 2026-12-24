using Cis.Platform;

namespace Cis.UI;

/// <summary>A button under the preview the system shows of a window from its icon (<see cref="Window.ThumbnailButtons"/>).</summary>
/// <param name="Icon">Its icon (<c>Icons</c> has some), drawn in the color of the system's own there.</param>
/// <param name="ToolTip">What it does, as its tooltip and what assistive technology reads.</param>
/// <param name="Pressed">What pressing it does; the window stays where it is.</param>
public sealed record ThumbnailButton(VectorIcon Icon, string ToolTip, Action Pressed)
{
    // Twice the 16 logical units the system shows, as a screen of up to 200 % needs it.
    private const int IconPixels = 32;
    private const float IconScale = 2;

    /// <summary>Whether it can be pressed; dimmed when not.</summary>
    public bool IsEnabled { get; init; } = true;

    /// <summary>Whether pressing it puts the preview away.</summary>
    public bool ClosesPreview { get; init; }

    internal ViewThumbnailButton ToPlatform() =>
        new(IconBitmaps.Render(Icon, IconPixels, IconScale), ToolTip, Pressed) { IsEnabled = IsEnabled, ClosesPreview = ClosesPreview };
}
