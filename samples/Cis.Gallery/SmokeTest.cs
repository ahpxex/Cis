using Cis.Platform;
using Cis.Threading;
using Cis.UI;

namespace Cis.Gallery;

/// <summary>
/// The <c>--smoke</c> run: produce <see cref="Frames"/> frames, scrolling the list of ten thousand items a few rows
/// every frame and resizing the window twice along the way (which renders synchronously with the resize), and require
/// that frames reached the display and that the list scrolled while making only the rows in view. Exit code 5: the
/// list didn't scroll, or made more rows than fit in the window (see <see cref="GalleryRun"/> for the others).
/// </summary>
/// <param name="requireMetal">Whether rendering with anything but Metal fails the run (exit code 2).</param>
public sealed class SmokeTest(bool requireMetal) : GalleryRun("smoke", Frames, requireMetal)
{
    public const int Frames = 120;

    /// <summary>How far the list scrolls each frame, in logical units.</summary>
    private const float ScrollStep = 37;

    /// <summary>More rows than a list in the largest window of the run shows (with spares), however long the list.</summary>
    private const int MaxRows = 60;

    private float _scrolled;

    protected override void Drive(Window window, GalleryPage page, int frame)
    {
        // Resizing renders a frame of the new size right away: done after this frame, not inside it.
        if (frame == 20) Dispatcher.UIThread.Post(() => window.View?.TryResize(new Size(640, 480)));
        if (frame == 40) Dispatcher.UIThread.Post(() => window.View?.TryResize(new Size(1000, 680)));
        // Through the list, a few rows a frame, from the top again at its end.
        var before = page.List.Offset.Y;
        if (page.List.ScrollBy(0, ScrollStep)) _scrolled += page.List.Offset.Y - before;
        else page.List.Offset = Point.Zero;
    }

    protected override int Check(Window window, GalleryPage page, ViewStatistics stats)
    {
        Print($"the list scrolled {_scrolled:F0} units with {page.List.RowCount} rows made");
        if (page.List.Offset.Y > 0 && page.List.RowCount is > 0 and <= MaxRows) return 0;
        PrintError($"the list is at {page.List.Offset.Y} with {page.List.RowCount} rows made.");
        return 5;
    }
}
