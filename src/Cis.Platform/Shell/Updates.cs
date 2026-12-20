namespace Cis.Platform;

/// <summary>
/// Puts a newer version of the running app in its place and opens it again: the platform's part of automatic updates,
/// after the app has downloaded an archive and checked it against its publisher's signed feed (Cis.Updates). Here the
/// archive is unpacked beside the app and its code signature is checked against the running app's own, before anything
/// of the app is touched. The app is its bundle on macOS, and on Windows and Linux the folder <c>dotnet publish</c> makes
/// for it, which describes it (its identifier, version and executable) in a file the platform reads. On Linux an app that
/// something else installs and updates (a distribution's package, an AppImage, a Flatpak, a Snap) has an installer that
/// only refuses, saying where its updates come from.
/// </summary>
/// <remarks>
/// <para>The steps, in order:</para>
/// <list type="number">
/// <item><see cref="StageAsync"/> while the app runs: unpacks the archive into a folder beside the app (on its volume)
/// and checks the code signature of the bundle in it. Nothing of the installed app changes; a refusal leaves it as it
/// was.</item>
/// <item>When the user agrees to restart: <see cref="IStagedUpdate.Install"/> puts the new bundle in the app's place in
/// one step (the old one is kept beside it until then), <see cref="RelaunchAfterExit"/> arranges for the new version to
/// open once this process has ended, and the app exits its usual way. Install as late as possible: from then on, what
/// the running app reads of its bundle is the new version's.</item>
/// <item>In the next run, <see cref="CleanUp"/> removes what was left beside the app (the old bundle, a staging folder
/// of a run that ended before installing).</item>
/// </list>
/// <para>
/// The work reads and writes the whole bundle, so it is done off the UI thread; the members may be called from any
/// thread.
/// </para>
/// </remarks>
public interface IUpdateInstaller
{
    /// <summary>The app bundle that updates replace: the running app's (on Windows and Linux, its folder).</summary>
    string AppPath { get; }

    /// <summary>
    /// Why an update can't replace the app where it is, in words for the user; null when it can. Read again when it
    /// matters: the user may move the app. The reasons: macOS runs it from a temporary copy (App Translocation, for an
    /// app opened where it was downloaded), it is on a read-only volume (a disk image), or the user may not change it
    /// or its folder. On Windows: the user may not change the app's folder or the folder it is in (an app in Program
    /// Files), or it is on a disk that can't be changed. On Linux: those of Windows (an app in a folder of root's, a file
    /// system mounted read-only, a folder with the sticky bit that the user owns neither of), and an app the system's
    /// package manager installed (under <c>/usr</c>, not <c>/usr/local</c>), an AppImage, a Flatpak or a Snap, each of
    /// which something else updates.
    /// </summary>
    string? Refusal { get; }

    /// <summary>
    /// Unpacks <paramref name="archivePath"/> (the app's bundle, zipped with its folder: <c>ditto -c -k --keepParent</c>;
    /// on Windows the app's folder, zipped with its folder; on Linux the app's folder in a gzip-compressed tar archive,
    /// <c>tar -czf</c> with its folder) beside the app and checks the code signature of the bundle in it: it must be
    /// valid, whole and sealed, and match the running app's (see the platform's implementation for what matches). Linux has
    /// no code signatures: there the folder is checked to be a version of the app (its identifier, and its program for the
    /// app's processor), and the archive to be the one the signed feed names.
    /// </summary>
    /// <returns>The staged update, ready to install; disposing it before installing removes it.</returns>
    /// <exception cref="UpdateInstallException">It can't be staged, or isn't a version of this app; nothing of the app changed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellation"/> was cancelled; what was unpacked is removed.</exception>
    Task<IStagedUpdate> StageAsync(string archivePath, UpdateInstallOptions? options = null, CancellationToken cancellation = default);

    /// <summary>
    /// Arranges for the app at <see cref="AppPath"/> to be opened once this process has ended, however it ends; the app
    /// then exits. A helper process waits for that and opens the app the system's usual way; it runs nothing of the
    /// download or the staging folder.
    /// </summary>
    /// <returns>The arrangement, to cancel if the app doesn't exit after all (the user cancelled quitting).</returns>
    IUpdateRelaunch RelaunchAfterExit();

    /// <summary>
    /// Removes what earlier updates left beside the app: the old bundle of an update installed, and the staging folder
    /// of one never installed, unless another run of the app is using it. Called at the start of a run.
    /// </summary>
    void CleanUp();
}

/// <summary>A newer version unpacked beside the app and checked (<see cref="IUpdateInstaller.StageAsync"/>), not yet in its place.</summary>
public interface IStagedUpdate : IDisposable
{
    /// <summary>The staged bundle, in its staging folder.</summary>
    string BundlePath { get; }

    /// <summary>The version the staged bundle says it is (on macOS its <c>CFBundleShortVersionString</c>, on Windows and Linux the version its folder's description gives), or null.</summary>
    string? Version { get; }

    /// <summary>Whether it is in the app's place (<see cref="Install"/>).</summary>
    bool IsInstalled { get; }

    /// <summary>
    /// Puts the staged bundle in the app's place in one step, so the app's path always holds a whole version, the old
    /// or the new (on Windows, which has no such step for folders, and on a Linux file system that can't exchange two
    /// folders, two renames, the second undone if it fails: the path is empty only between them). The old bundle stays in the staging folder (<see cref="IUpdateInstaller.CleanUp"/> removes it in the
    /// next run). The running app should exit soon after: see <see cref="IUpdateInstaller"/>.
    /// </summary>
    /// <exception cref="UpdateInstallException">The app can't be replaced; it is as it was.</exception>
    void Install();
}

/// <summary>That the app opens again once this process has ended (<see cref="IUpdateInstaller.RelaunchAfterExit"/>).</summary>
public interface IUpdateRelaunch
{
    /// <summary>The app won't be opened when this process ends after all.</summary>
    void Cancel();
}

/// <summary>What the app allows of an update (<see cref="IUpdateInstaller.StageAsync"/>).</summary>
public sealed class UpdateInstallOptions
{
    /// <summary>
    /// Whether an app signed ad hoc (with no signing identity, as <c>dotnet publish</c> signs a Cis app bundle) may be
    /// updated. Its code signature names no publisher, so it proves only that the new bundle is whole and has the app's
    /// identifier, not who made it: the publisher's signature over the update feed is then the only proof of where the
    /// update came from. On Windows the same holds of an app whose executable has no Authenticode signature, as
    /// <c>dotnet publish</c> leaves it, and on Linux of every app: it has no code signatures, so an app is updated there
    /// only if it turns this on. Off unless the app turns it on.
    /// </summary>
    public bool AllowAdHocSigned { get; init; }

    /// <summary>
    /// The SHA-256 of the archive, as the publisher's signed feed gives it (32 bytes), or empty. When given, the archive
    /// is checked against it in the same opening of the file it is unpacked from, so the archive staged is the one the
    /// feed names even if the file was changed after it was downloaded. Needed to update an app signed ad hoc, for which
    /// this is the only tie to the publisher, on Windows always (a code signature there covers the app's programs, not
    /// its other files), and on Linux always (it has no code signatures).
    /// </summary>
    public ReadOnlyMemory<byte> ArchiveSha256 { get; init; }
}

/// <summary>Why an update can't be installed (<see cref="UpdateInstallException.Problem"/>).</summary>
public enum UpdateInstallProblem : byte
{
    /// <summary>The app can't be replaced where it is (<see cref="IUpdateInstaller.Refusal"/> says why).</summary>
    CannotReplace,

    /// <summary>The archive isn't an app bundle zipped with its folder, or holds what no bundle should.</summary>
    InvalidArchive,

    /// <summary>The new bundle's code signature isn't valid, or isn't the running app's (another publisher, another app).</summary>
    SignatureMismatch,

    /// <summary>The file system failed (a full disk, a permission).</summary>
    Failed,
}

/// <summary>An update couldn't be staged or installed: <see cref="Problem"/> says why, the message says it in words.</summary>
public sealed class UpdateInstallException : Exception
{
    public UpdateInstallException(UpdateInstallProblem problem, string message, Exception? innerException = null)
        : base(message, innerException) => Problem = problem;

    public UpdateInstallProblem Problem { get; }
}
