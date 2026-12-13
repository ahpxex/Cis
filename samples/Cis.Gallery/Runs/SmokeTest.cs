using Cis.Platform;
using Cis.UI;

namespace Cis.Gallery;

/// <summary>
/// The <c>--smoke</c> run: produce <see cref="Frames"/> frames, showing every page in turn (in the sidebar's order) for
/// <see cref="FramesPerPage"/> frames and then the list of ten thousand items for <see cref="ListFrames"/>, scrolling it
/// a few rows every frame, and resizing the window twice along the way (which renders synchronously with the resize);
/// then require that
/// frames reached the display, every page was shown, and the list scrolled while making only the rows in view. Exit
/// code 5: the list didn't scroll, or made more rows than fit in the window; 8: a page never showed (see
/// <see cref="GalleryRun"/> for the others).
/// </summary>
/// <param name="requireMetal">Whether rendering with anything but Metal fails the run (exit code 2).</param>
public sealed class SmokeTest(bool requireMetal) : GalleryRun("smoke", Frames, requireMetal)
{
    /// <summary>The frames each page but the list's is shown for, from the first frame on; the list's page follows.</summary>
    public const int FramesPerPage = 3;

    /// <summary>The frames the list's page is shown for, at the end.</summary>
    public const int ListFrames = 40;

    /// <summary>The pages in the order they show: the sidebar's, the list's last.</summary>
    private static readonly GalleryPage[] s_pages =
        [.. Catalog.Pages.Select(info => info.Page).Where(page => page != GalleryPage.List), GalleryPage.List];

    /// <summary>The frames of the run: every page's, then the list's.</summary>
    public static readonly int Frames = ((s_pages.Length - 1) * FramesPerPage) + ListFrames;

    /// <summary>How far the list scrolls each frame, in logical units.</summary>
    private const float ScrollStep = 37;

    /// <summary>More rows than a list in the largest window of the run shows (with spares), however long the list.</summary>
    private const int MaxRows = 60;

    private readonly HashSet<GalleryPage> _shown = new();
    private VirtualList? _list;
    private float _scrolled;

    protected override void Drive(Window window, int frame)
    {
        // The page set at the last frame was laid out and drawn in it.
        if (frame > 1) _shown.Add(State.Page.Value);
        State.Page.Value = s_pages[Math.Min((frame - 1) / FramesPerPage, s_pages.Length - 1)];

        // Resizing renders a frame of the new size right away: done after this frame, not inside it.
        if (frame == 20) window.Dispatcher.Post(() => window.View?.TryResize(new Size(640, 480)));
        if (frame == 40) window.Dispatcher.Post(() => window.View?.TryResize(new Size(1000, 680)));

        // Through the list, a few rows a frame, from the top again at its end.
        if (ShownList(window) is not { } list) return;
        _list = list;
        var before = list.Offset.Y;
        if (list.ScrollBy(0, ScrollStep)) _scrolled += list.Offset.Y - before;
        else list.Offset = Point.Zero;
    }

    protected override int Check(Window window, ViewStatistics stats)
    {
        var rows = _list?.RowCount ?? 0;
        Print($"{_shown.Count} pages shown; the list scrolled {_scrolled:F0} units with {rows} rows made");
        if (_shown.Count != s_pages.Length)
        {
            PrintError($"pages never shown: {string.Join(", ", s_pages.Except(_shown))}.");
            return 8;
        }
        if (_list is { Offset.Y: > 0 } && rows is > 0 and <= MaxRows) return 0;
        PrintError($"the list is at {_list?.Offset.Y} with {rows} rows made.");
        return 5;
    }
}
