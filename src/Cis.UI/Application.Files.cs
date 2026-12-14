using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

// The app's files with the system: showing them in the file manager, opening them with the system's app, the trash,
// and the documents the user opened lately.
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
        (_platform ?? throw new InvalidOperationException("The app hasn't launched yet.")).MoveToTrashAsync(path);
}
