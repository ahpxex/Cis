using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

// The app's files with the system: showing them in the file manager, opening them with the system's app, the trash,
// the documents the user opened lately, and the printers.
public partial class Application
{
    private readonly Signal<IReadOnlyList<string>> _recentDocuments = new([], ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The documents the user opened with the app lately, the latest first, as the system lists them (on macOS, in the
    /// Dock menu and the Finder's Recent; choosing one there opens it with the app, <see cref="OnOpenFiles"/>); empty
    /// before launch or where the app can't keep a list (<see cref="KeepsRecentDocuments"/>). Tracked, and read again as
    /// the app comes forward, as the user may have cleared it meanwhile.
    /// </summary>
    public IReadOnlyList<string> RecentDocuments => _recentDocuments.Value;

    /// <summary>
    /// Whether the system keeps the app's recent documents: on macOS, inside an app bundle that declares the documents
    /// it opens (<c>CisDocumentType</c>); false before launch.
    /// </summary>
    public bool KeepsRecentDocuments => _platform?.RecentDocuments is not null;

    /// <summary>
    /// Puts the document at <paramref name="path"/> first among <see cref="RecentDocuments"/>: the user opened or saved
    /// it. Nothing happens where the app keeps no list, or for a path where nothing is.
    /// </summary>
    /// <exception cref="ArgumentException">The path is not a full path.</exception>
    public void AddRecentDocument(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" is not a full path.", nameof(path));
        if (_platform?.RecentDocuments is not { } recent) return;
        recent.Add(path);
        ReadRecentDocuments();
    }

    /// <summary>Empties <see cref="RecentDocuments"/>, as the user does with Clear Menu.</summary>
    public void ClearRecentDocuments()
    {
        if (_platform?.RecentDocuments is not { } recent) return;
        recent.Clear();
        ReadRecentDocuments();
    }

    private void ReadRecentDocuments()
    {
        var paths = _platform?.RecentDocuments?.Paths ?? [];
        if (!paths.SequenceEqual(_recentDocuments.Peek())) _recentDocuments.Value = [.. paths];
    }

    /// <summary>
    /// Shows the file or folder at <paramref name="path"/> selected in the system's file manager (the Finder on macOS),
    /// which comes forward (<see cref="IPlatform.RevealFile"/>).
    /// </summary>
    /// <returns>False when there is nothing at the path, before launch, or where there is no file manager.</returns>
    /// <exception cref="ArgumentException">The path is not a full path.</exception>
    public bool RevealFile(string path) => _platform?.RevealFile(path) ?? false;

    /// <summary>
    /// Opens the file at <paramref name="path"/> with the app the system has for its type, as a double-click on it in
    /// the file manager does (<see cref="IPlatform.OpenFile"/>).
    /// </summary>
    /// <returns>False when there is nothing at the path or nothing to open it with, or before launch.</returns>
    /// <exception cref="ArgumentException">The path is not a full path.</exception>
    public bool OpenFile(string path) => _platform?.OpenFile(path) ?? false;

    /// <summary>
    /// Moves the file or folder at <paramref name="path"/> to the trash, from where the user can put it back
    /// (<see cref="IPlatform.MoveToTrashAsync"/>); the task completes on the UI thread.
    /// </summary>
    /// <returns>Where the item is in the trash now, where the platform says.</returns>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    /// <exception cref="FileNotFoundException">(Through the task.) There is nothing at the path.</exception>
    /// <exception cref="IOException">(Through the task.) The system couldn't move it.</exception>
    public Task<string?> MoveToTrashAsync(string path) =>
        Launched.MoveToTrashAsync(path);

    /// <summary>
    /// The icon the file manager shows for the file, folder or app at <paramref name="path"/>, to fit a square of
    /// <paramref name="pixels"/> (a size in points times <see cref="Window.Scale"/>), off the UI thread where it can take
    /// a while (<see cref="IFileImages.GetIconAsync"/>). An <c>Image</c> shows it.
    /// </summary>
    /// <returns>The icon; null when there is nothing at the path, or no icon for it.</returns>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    /// <exception cref="ArgumentException">The path is not a full path.</exception>
    public Task<Bitmap?> GetFileIconAsync(string path, int pixels) => Launched.FileImages.GetIconAsync(path, pixels);

    /// <summary>
    /// A picture of what is in the file at <paramref name="path"/> (a document's first page, a photo, a video's frame), to
    /// fit a square of <paramref name="pixels"/>, as the system's viewers make it (<see cref="IFileImages.GetThumbnailAsync"/>).
    /// </summary>
    /// <returns>The picture; null when the system can make none, where <see cref="GetFileIconAsync"/>'s icon stands for the file.</returns>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    /// <exception cref="ArgumentException">The path is not a full path.</exception>
    public Task<Bitmap?> GetFileThumbnailAsync(string path, int pixels) => Launched.FileImages.GetThumbnailAsync(path, pixels);

    /// <summary>Whether the system shows previews of files (<see cref="PreviewFiles"/>): on macOS; false before launch.</summary>
    public bool CanPreviewFiles => _platform?.FileImages.CanShowPreview ?? false;

    /// <summary>
    /// Shows <paramref name="paths"/> in the system's preview panel (Quick Look), as the space bar does in the Finder; the
    /// user closes it (<see cref="IFileImages.ShowPreview"/>).
    /// </summary>
    /// <returns>False where the system has none, when nothing is at any of the paths, or before launch.</returns>
    /// <exception cref="ArgumentException">No paths, or one that is not a full path.</exception>
    public bool PreviewFiles(params IReadOnlyList<string> paths) => _platform?.FileImages.ShowPreview(paths) ?? false;

    /// <summary>Closes the preview panel, if it is up.</summary>
    public void ClosePreview() => _platform?.FileImages.ClosePreview();

    /// <summary>Whether the system says which app opens what (not in a sandbox on Linux); false before launch.</summary>
    public bool CanFindDefaultApps => _platform?.DefaultApps.CanFind ?? false;

    /// <summary>The app a double-click on the file at <paramref name="path"/> opens it with; null for none (<see cref="IDefaultApps.FindForFileAsync"/>).</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    /// <exception cref="ArgumentException">The path is not a full path.</exception>
    public Task<InstalledApp?> FindDefaultAppAsync(string path) => Launched.DefaultApps.FindForFileAsync(path);

    /// <summary>The app that opens the links of a scheme or the files of an extension; null for none (<see cref="IDefaultApps.FindAsync"/>).</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public Task<InstalledApp?> FindDefaultAppAsync(DefaultAppTarget target) => Launched.DefaultApps.FindAsync(target);

    /// <summary>The icon of <paramref name="app"/>, to fit a square of <paramref name="pixels"/>; null where it can't be had.</summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public Task<Bitmap?> GetAppIconAsync(InstalledApp app, int pixels) => Launched.DefaultApps.GetIconAsync(app, pixels);

    /// <summary>
    /// Asks the system to open the links of a scheme, or the files of an extension, the app declares with this app, as the
    /// user asked it to (<see cref="IDefaultApps.MakeDefaultAsync"/>): on macOS it may ask them, on Windows it opens
    /// Settings, where only they can choose.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The app hasn't launched yet; or, through the task, the system can't open <paramref name="target"/> with it: it
    /// doesn't declare it, or isn't run as an app of its own.
    /// </exception>
    public Task<DefaultAppChange> MakeDefaultAppAsync(DefaultAppTarget target) => Launched.DefaultApps.MakeDefaultAsync(target);

    /// <summary>
    /// The computer's printers now, for the user to choose one the app then prints on by itself
    /// (<see cref="Window.PrintAsync(PrintDocument, PrintJobOptions)"/>), keeping its <see cref="Printer.Id"/>; none where
    /// there are none, or the system leaves printing to its dialog.
    /// </summary>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet.</exception>
    public Task<IReadOnlyList<Printer>> GetPrintersAsync() => Launched.Printers?.ListAsync() ?? Task.FromResult<IReadOnlyList<Printer>>([]);

    private IPlatform Launched => _platform ?? throw new InvalidOperationException("The app hasn't launched yet.");
}
