using Cis.Graphics;

namespace Cis.Platform;

/// <summary>
/// The pictures the system shows files by (<see cref="IPlatform.FileImages"/>): the icon of a file's type, folder or app,
/// a thumbnail of what is in a file, and the system's own preview of files (Quick Look). Called on the UI thread; the
/// pictures are made off it, and the tasks complete in work posted to the UI dispatcher.
/// </summary>
/// <remarks>
/// Every picture fits in a square of the side asked for, in pixels (a size in points times the window's scale): an icon
/// fills it (or is as large as the system has one), a thumbnail keeps the proportions of what it shows. Nothing is kept:
/// an app showing a list keeps those it shows.
/// <para>
/// Files may be anyone's, and showing one asks nothing of another computer that the file names (a shortcut whose icon is
/// on a share): it is shown by its type's icon then. A path the app gives is looked at wherever it is.
/// </para>
/// </remarks>
public interface IFileImages
{
    /// <summary>The icon the file manager shows for the file, folder or app at <paramref name="path"/>.</summary>
    /// <param name="path">A full path.</param>
    /// <param name="pixels">The side of the square the icon fits in, from 1 to <see cref="LargestSide"/>.</param>
    /// <returns>
    /// The icon; null when there is nothing at the path, or the system has no icon for it (on Linux, the desktop's icon
    /// theme draws none of its type, or none Cis can read).
    /// </returns>
    Task<Bitmap?> GetIconAsync(string path, int pixels);

    /// <summary>
    /// A picture of what is in the file at <paramref name="path"/>: a document's first page, a photo, a frame of a video,
    /// as the system's own viewers for its type make it.
    /// </summary>
    /// <param name="path">A full path.</param>
    /// <param name="pixels">The side of the square the picture fits in, from 1 to <see cref="LargestSide"/>.</param>
    /// <returns>The picture, no larger than the file's own; null when the system can make none, where an app shows the icon.</returns>
    Task<Bitmap?> GetThumbnailAsync(string path, int pixels);

    /// <summary>Whether the system shows previews of files (<see cref="ShowPreview"/>): on macOS, with Quick Look.</summary>
    bool CanShowPreview { get; }

    /// <summary>
    /// Shows the files at <paramref name="paths"/> in the system's preview panel, the first of them at first, as the
    /// space bar does in the Finder; the panel already up shows these instead. The user closes it.
    /// </summary>
    /// <param name="paths">Full paths, at least one.</param>
    /// <returns>False where the system has no previews (<see cref="CanShowPreview"/>), or nothing is at any of the paths.</returns>
    bool ShowPreview(IReadOnlyList<string> paths);

    /// <summary>Closes the preview panel, if it is up.</summary>
    void ClosePreview();

    /// <summary>The largest picture made: 1024 pixels a side, the largest icons are drawn at.</summary>
    const int LargestSide = 1024;

    /// <summary>Checks the arguments of <see cref="GetIconAsync"/> and <see cref="GetThumbnailAsync"/>.</summary>
    static void Check(string path, int pixels)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" isn't a full path.", nameof(path));
        ArgumentOutOfRangeException.ThrowIfLessThan(pixels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pixels, LargestSide);
    }

    /// <summary>Checks the argument of <see cref="ShowPreview"/>, giving those of the files that are there.</summary>
    static IReadOnlyList<string> CheckPreview(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0) throw new ArgumentException("A preview is of at least one file.", nameof(paths));
        foreach (var path in paths) Check(path, 1);
        return [.. paths.Where(System.IO.Path.Exists)];
    }
}
