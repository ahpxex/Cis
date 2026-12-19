using System.Globalization;
using System.Text;
using Cis.Platform;
using Cis.Reactive;
using Cis.Threading;
using Cis.Updates;

namespace Cis.UI;

/// <summary>Where checking for, downloading and installing an update stands (<see cref="UpdateCenter.Status"/>).</summary>
public enum UpdateStatus : byte
{
    /// <summary>Nothing asked yet.</summary>
    Idle,

    /// <summary>Reading the publisher's feed.</summary>
    Checking,

    /// <summary>The running version is the newest the feed offers this machine (<see cref="UpdateCenter.SystemNeeded"/> may say a newer one needs a newer system).</summary>
    UpToDate,

    /// <summary>A newer version is out (<see cref="UpdateCenter.Update"/>), not downloaded.</summary>
    Available,

    /// <summary>Downloading the newer version's archive and staging it beside the app (<see cref="UpdateCenter.Progress"/>).</summary>
    Downloading,

    /// <summary>The newer version is staged beside the app, checked: it takes the app's place as the app quits.</summary>
    ReadyToInstall,

    /// <summary>The last check or download failed (<see cref="UpdateCenter.Error"/> says why).</summary>
    Failed,
}

/// <summary>
/// Automatic updates (<see cref="Application.Updates"/>): checks the publisher's signed feed (Cis.Updates'
/// <see cref="UpdateClient"/>), downloads the newer version's archive, has the platform stage it beside the app
/// (<see cref="IPlatform.Updates"/>), and puts it in the app's place as the app quits, opening it again if the user chose
/// to restart (<see cref="RestartToInstall"/>). Its state is tracked (<see cref="Status"/>, <see cref="Update"/>,
/// <see cref="Progress"/>, <see cref="Error"/>), so a view showing it follows; every task it returns completes on the UI
/// thread, where it is used.
/// </summary>
/// <remarks>
/// <para>
/// The archive staged is the one the feed names: its SHA-256, from the signed feed, goes with it
/// (<see cref="UpdateInstallOptions.ArchiveSha256"/>), and the platform checks it in the same opening of the file it
/// unpacks; the version the staged bundle says it is must be the feed's (in its numbers: a bundle's version is the
/// numbers of the app's version, so a prerelease and its release read alike). A Cis app bundle is signed ad hoc as it is
/// published, which the platform updates only with the app's leave (<see cref="AllowAdHocSigned"/>).
/// </para>
/// <para>
/// The archive downloads into a folder of this run's own (<see cref="DownloadRoot"/>), which only the user may open,
/// locked while the run lasts and removed as it ends; what earlier runs left (and what earlier updates left beside the
/// app, <see cref="IUpdateInstaller.CleanUp"/>) is removed off the UI thread as the app launches. The staged update is
/// installed after the app's own <see cref="Application.OnExiting"/>; the relaunch is arranged only once it is in place,
/// so a quit that doesn't install opens nothing, and an update installed is kept (not let go of) until the process ends,
/// so another run's clean-up leaves the old bundle the process still runs from.
/// </para>
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001:Types that own disposable fields should be disposable",
    Justification = "It ends with the app's run, not when disposed: its work stops and its folder goes as the app exits (OnExiting).")]
public sealed class UpdateCenter
{
    /// <summary>How a run's download folder's name starts, followed by the app's name and a random part.</summary>
    public const string FolderPrefix = "cis-update-";

    private const string LockName = ".lock";

    /// <summary>How long the app's exit waits for a download it cancelled to stop (<see cref="OnExiting"/>).</summary>
    private static readonly TimeSpan s_downloadStopWait = TimeSpan.FromSeconds(2);

    private readonly UpdateClient _client;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Signal<UpdateStatus> _status = new(UpdateStatus.Idle);
    private readonly Signal<AvailableUpdate?> _update = new(null);
    private readonly Signal<UpdateProgress?> _progress = new(null);
    private readonly Signal<string?> _error = new(null);
    private readonly Signal<Version?> _systemNeeded = new(null);
    private readonly Lock _folderLock = new();
    private Application? _app;
    private IPlatform? _platform;
    private Task _cleanedUp = Task.CompletedTask;
    private Task<UpdateStatus>? _checking;
    private Task<UpdateStatus>? _downloading;
    // The download itself, off the UI thread: waited for as the app exits, before its folder is removed.
    private Task? _fetch;
    private CancellationTokenSource? _work;
    // Bumped as work starts or is dropped: a result from work since dropped (cancelled, superseded) changes nothing.
    private int _generation;
    private IStagedUpdate? _staged;
    private bool _restart;
    private bool _exited;
    private string? _folder;
    private FileStream? _folderHeld;

    /// <param name="options">The app's feed, its version and the publisher's keys it trusts.</param>
    /// <param name="http">What downloads; null for one of the center's own. One given stays the caller's.</param>
    public UpdateCenter(UpdateOptions options, HttpClient? http = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _ownsHttp = http is null;
        _http = http ?? new HttpClient();
        _client = new UpdateClient(options, _http);
    }

    /// <summary>The app's feed, its version and the publisher's keys it trusts.</summary>
    public UpdateOptions Options => _client.Options;

    /// <summary>
    /// Whether the app, signed ad hoc (as <c>dotnet publish</c> signs a Cis app bundle), may be updated: its code
    /// signature then names no publisher, and the feed's signature is the only proof of where an update came from
    /// (<see cref="UpdateInstallOptions.AllowAdHocSigned"/>). Off unless set.
    /// </summary>
    public bool AllowAdHocSigned { get; init; }

    /// <summary>
    /// The folder in which each run makes its own download folder: the user's temporary folder unless set. Removed
    /// with what is in it as the run ends.
    /// </summary>
    public string DownloadRoot { get; init; } = System.IO.Path.GetTempPath();

    /// <summary>Where it stands. Tracked.</summary>
    public UpdateStatus Status => _status.Value;

    /// <summary>The newer version found (while <see cref="UpdateStatus.Available"/>, downloading and ready to install); null otherwise. Tracked.</summary>
    public AvailableUpdate? Update => _update.Value;

    /// <summary>How much of the archive has come, while downloading; null otherwise. Tracked.</summary>
    public UpdateProgress? Progress => _progress.Value;

    /// <summary>Why the last check or download failed (<see cref="UpdateStatus.Failed"/>), for the user; null otherwise. Tracked.</summary>
    public string? Error => _error.Value;

    /// <summary>
    /// With <see cref="UpdateStatus.UpToDate"/>, the system a newer version needs that this one isn't; null otherwise.
    /// Tracked.
    /// </summary>
    public Version? SystemNeeded => _systemNeeded.Value;

    /// <summary>
    /// Why the app can't install an update here, for the user, read as asked: not run as the installed app (outside its bundle on macOS), opened from a
    /// disk image or a folder the user can't change; null where it can. It can still check for one.
    /// </summary>
    public string? Refusal => _platform is null
        ? "The app hasn't launched yet."
        : _platform.Updates is not { } installer
            ? "This copy of the app can't update itself: it isn't run as the installed app."
            : installer.Refusal;

    /// <summary>Whether the app can install an update here (<see cref="Refusal"/> is null).</summary>
    public bool CanInstall => Refusal is null;

    /// <summary>
    /// Reads the publisher's feed: <see cref="UpdateStatus.Available"/> with the newest newer version this machine runs
    /// (<see cref="Update"/>), <see cref="UpdateStatus.UpToDate"/>, or <see cref="UpdateStatus.Failed"/>. While a check
    /// is under way, its task; while an update is downloading or ready to install, that stands, and nothing is read.
    /// </summary>
    /// <returns>Where it stands then, on the UI thread.</returns>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet, or has ended.</exception>
    public Task<UpdateStatus> CheckAsync()
    {
        var dispatcher = Launched();
        if (_checking is { } checking) return checking;
        if (_status.Peek() is UpdateStatus.Downloading or UpdateStatus.ReadyToInstall) return Task.FromResult(_status.Peek());
        var generation = ++_generation;
        var work = StartWork();
        _status.Value = UpdateStatus.Checking;
        _error.Value = null;
        var check = Task.Run(() => _client.CheckAsync(work), work);
        return _checking = dispatcher.Complete(Settled(check), result =>
        {
            if (generation != _generation) return _status.Peek();
            _checking = null;
            var (found, error) = result;
            if (error is not null)
            {
                if (error is OperationCanceledException)
                {
                    _status.Value = _update.Peek() is null ? UpdateStatus.Idle : UpdateStatus.Available;
                    return _status.Peek();
                }
                return Fail(error);
            }
            _systemNeeded.Value = found!.Update is null ? found.SystemNeeded : null;
            _update.Value = found.Update;
            _status.Value = found.Update is null ? UpdateStatus.UpToDate : UpdateStatus.Available;
            return _status.Peek();
        });
    }

    /// <summary>
    /// Downloads the archive of the update found (<see cref="Update"/>), reporting <see cref="Progress"/>, and has the
    /// platform stage it beside the app and check it: <see cref="UpdateStatus.ReadyToInstall"/>, or
    /// <see cref="UpdateStatus.Failed"/>. A download stopped (<see cref="CancelDownload"/>) goes back to
    /// <see cref="UpdateStatus.Available"/>, and carries on from where it stopped if started again in this run. While
    /// one is under way, its task; with an update ready, that stands.
    /// </summary>
    /// <returns>Where it stands then, on the UI thread.</returns>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet, or has ended; or no update was found to download.</exception>
    public Task<UpdateStatus> DownloadAsync()
    {
        var dispatcher = Launched();
        if (_downloading is { } downloading) return downloading;
        if (_status.Peek() == UpdateStatus.ReadyToInstall) return Task.FromResult(UpdateStatus.ReadyToInstall);
        if (_status.Peek() != UpdateStatus.Available || _update.Peek() is not { } update)
        {
            throw new InvalidOperationException("No update was found to download: check for one first.");
        }
        if (Refusal is { } refusal || _platform!.Updates is not { } installer)
        {
            return Task.FromResult(Fail(new UpdateInstallException(UpdateInstallProblem.CannotReplace, Refusal ?? "The app can't update itself.")));
        }
        var generation = ++_generation;
        var work = StartWork();
        _status.Value = UpdateStatus.Downloading;
        _error.Value = null;
        _progress.Value = new UpdateProgress(0, update.Asset.Size);
        var progress = new ProgressPoster(this, dispatcher, generation);
        var options = new UpdateInstallOptions { AllowAdHocSigned = AllowAdHocSigned, ArchiveSha256 = update.Asset.Sha256 };
        var cleanedUp = _cleanedUp;
        var fetch = Task.Run(async () =>
        {
            // Never alongside the launch's clean-up, which removes staging folders not in use.
            await cleanedUp.ConfigureAwait(false);
            var downloaded = await _client.DownloadAsync(update, Folder(), progress, work).ConfigureAwait(false);
            try
            {
                return await installer.StageAsync(downloaded.Path, options, work).ConfigureAwait(false);
            }
            finally
            {
                // Staged (or refused), the archive is no longer needed.
                TryDelete(downloaded.Path);
            }
        }, work);
        _fetch = fetch;
        return _downloading = dispatcher.Complete(Settled(fetch), result =>
        {
            var (staged, error) = result;
            if (generation != _generation || _exited)
            {
                staged?.Dispose();
                return _status.Peek();
            }
            _downloading = null;
            _progress.Value = null;
            if (error is not null)
            {
                if (error is OperationCanceledException)
                {
                    _status.Value = UpdateStatus.Available;
                    return UpdateStatus.Available;
                }
                return Fail(error);
            }
            if (!VersionsAgree(staged!.Version, update.Version))
            {
                staged.Dispose();
                return Fail(new UpdateInstallException(UpdateInstallProblem.InvalidArchive,
                    $"The app downloaded says it is version {staged.Version ?? "(none)"}, not {update.Version} as its feed says."));
            }
            _staged = staged;
            _status.Value = UpdateStatus.ReadyToInstall;
            return UpdateStatus.ReadyToInstall;
        });
    }

    /// <summary>Stops the download under way: <see cref="UpdateStatus.Available"/> at once. Nothing while none is.</summary>
    public void CancelDownload()
    {
        Launched();
        if (_status.Peek() != UpdateStatus.Downloading) return;
        _generation++;
        _work?.Cancel();
        _downloading = null;
        _progress.Value = null;
        _status.Value = UpdateStatus.Available;
    }

    /// <summary>
    /// Lets go of the update staged, which then isn't installed as the app quits: <see cref="UpdateStatus.Available"/>
    /// (a download staged it again). Nothing while none is ready.
    /// </summary>
    public void Discard()
    {
        Launched();
        if (_staged is not { } staged) return;
        _staged = null;
        _restart = false;
        staged.Dispose();
        _status.Value = UpdateStatus.Available;
    }

    /// <summary>
    /// Quits the app (<see cref="Application.Quit"/>) to install the update ready, and opens it again once the process
    /// has ended. As quitting goes: a window may refuse to close, which leaves the app running and the update ready.
    /// </summary>
    /// <returns>Whether the app is quitting.</returns>
    /// <exception cref="InvalidOperationException">The app hasn't launched yet, or no update is ready (<see cref="UpdateStatus.ReadyToInstall"/>).</exception>
    public bool RestartToInstall()
    {
        Launched();
        if (_staged is null) throw new InvalidOperationException("No update is ready to install: download it first.");
        _restart = true;
        if (_app!.Quit()) return true;
        _restart = false;
        return false;
    }

    /// <summary>Takes the platform as the app launches: what earlier runs and updates left goes, off the UI thread.</summary>
    internal void Attach(Application app, IPlatform platform)
    {
        _app = app;
        _platform = platform;
        var installer = platform.Updates;
        var root = DownloadRoot;
        var prefix = FolderNamePrefix();
        // Completed on the UI thread, as the center's work is; a failure (a bug) fails there too.
        _cleanedUp = platform.Dispatcher.Observe(platform.Dispatcher.Complete(Task.Run(() =>
        {
            installer?.CleanUp();
            RemoveLeftovers(root, prefix);
        })));
    }

    /// <summary>
    /// The app is ending (after its own <see cref="Application.OnExiting"/>): work under way stops, the update ready is
    /// put in the app's place, and the app arranged to open again if the user chose to restart. Never throws: an
    /// update that can't be installed is said on the standard error, and the app ends as it would have.
    /// </summary>
    internal void OnExiting()
    {
        if (_exited) return;
        _exited = true;
        _generation++;
        _work?.Cancel();
        // The download stops before its folder goes: cancelled, it ends at its next read or write and closes its file,
        // which can't be removed while open on Windows. One stuck past the wait leaves the folder to a later run.
        if (_fetch is { IsCompleted: false } fetch)
        {
            try
            {
                _ = fetch.Wait(s_downloadStopWait);
            }
            catch (AggregateException)
            {
                // Cancelled, or failed: stopped either way.
            }
        }
        _fetch = null;
        _work?.Dispose();
        _work = null;
        if (_staged is { } staged)
        {
            try
            {
                staged.Install();
                // Installed, it is kept to the end: its staging folder holds the old bundle this process runs from.
                if (_restart) _ = _platform!.Updates!.RelaunchAfterExit();
            }
            catch (UpdateInstallException ex)
            {
                Console.Error.WriteLine($"Cis updates: the update to {_update.Peek()?.Version} couldn't be installed: {ex.Message}");
                if (!staged.IsInstalled) staged.Dispose();
            }
        }
        ReleaseFolder();
        if (_ownsHttp) _http.Dispose();
    }

    private Dispatcher Launched()
    {
        if (_platform is not { } platform) throw new InvalidOperationException("The app hasn't launched yet.");
        if (_exited) throw new InvalidOperationException("The app has ended.");
        platform.Dispatcher.VerifyAccess();
        return platform.Dispatcher;
    }

    private CancellationToken StartWork()
    {
        _work?.Cancel();
        _work?.Dispose();
        _work = new CancellationTokenSource();
        return _work.Token;
    }

    private UpdateStatus Fail(Exception error)
    {
        _error.Value = error.Message;
        _status.Value = UpdateStatus.Failed;
        // Anything but these is a bug, which fails as the app's bugs do, through the task.
        if (error is not (UpdateException or UpdateInstallException)) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        return UpdateStatus.Failed;
    }

    /// <summary>The work's result or its failure, so the UI thread decides what either means.</summary>
    private static async Task<(T? Result, Exception? Error)> Settled<T>(Task<T> work)
    {
        try
        {
            return (await work.ConfigureAwait(false), null);
        }
        catch (Exception ex)
        {
            return (default, ex);
        }
    }

    /// <summary>
    /// Whether a bundle's version (on macOS its <c>CFBundleShortVersionString</c>: up to three numbers, the numbers of
    /// the app's version) is <paramref name="version"/>, missing numbers read as zero. None, or not numbers, isn't.
    /// </summary>
    internal static bool VersionsAgree(string? bundleVersion, UpdateVersion version)
    {
        if (string.IsNullOrEmpty(bundleVersion)) return false;
        var parts = bundleVersion.Split('.');
        if (parts.Length > 3) return false;
        Span<long> numbers = [0, 0, 0];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i])) return false;
        }
        return numbers[0] == version.Major && numbers[1] == version.Minor && numbers[2] == version.Patch;
    }

    private string FolderNamePrefix()
    {
        var name = new StringBuilder(FolderPrefix);
        foreach (var c in Options.App.AsSpan(0, Math.Min(Options.App.Length, 64)))
        {
            name.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_');
        }
        return name.Append('-').ToString();
    }

    /// <summary>
    /// This run's download folder, made the first time: a new folder in <see cref="DownloadRoot"/> only the user may
    /// open, holding a lock file the run keeps open (and so locked, <see cref="FileShare.None"/>) until it ends.
    /// </summary>
    private string Folder()
    {
        lock (_folderLock)
        {
            if (_folder is not null) return _folder;
            if (_exited) throw new OperationCanceledException();
            var prefix = FolderNamePrefix();
            for (var attempt = 0; ; attempt++)
            {
                var path = System.IO.Path.Combine(DownloadRoot, prefix + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)));
                try
                {
                    if (Directory.Exists(path) || File.Exists(path)) continue;
                    if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
                    else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    if (new DirectoryInfo(path).LinkTarget is not null) continue;
                    _folderHeld = new FileStream(System.IO.Path.Combine(path, LockName), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                    return _folder = path;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == 4) throw new UpdateException(UpdateProblem.Storage, $"A folder to download the update into can't be made in {DownloadRoot}: {ex.Message}", ex);
                }
            }
        }
    }

    /// <summary>
    /// Removes this run's download folder: what it holds first, then the lock and the folder. A folder something in it
    /// couldn't be removed from keeps its lock file (let go of), for a later run to remove it as a leftover
    /// (<see cref="RemoveLeftovers"/>), which passes over a folder without its lock as one a run is making.
    /// </summary>
    private void ReleaseFolder()
    {
        lock (_folderLock)
        {
            var emptied = _folder is not null && TryEmpty(_folder);
            _folderHeld?.Dispose();
            _folderHeld = null;
            if (emptied) TryDeleteFolder(_folder!);
            _folder = null;
        }
    }

    /// <summary>Removes all <paramref name="folder"/> holds but its lock file; false if something stayed.</summary>
    private static bool TryEmpty(string folder)
    {
        try
        {
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                if (entry.Name == LockName) continue;
                // A link is removed itself, never what it points at.
                if (entry is DirectoryInfo directory && directory.LinkTarget is null) directory.Delete(recursive: true);
                else entry.Delete();
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Removes the download folders earlier runs of the app left in <paramref name="root"/>: never a link, never one a run still holds.</summary>
    private static void RemoveLeftovers(string root, string prefix)
    {
        string[] folders;
        try
        {
            folders = Directory.GetDirectories(root, prefix + "*");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        foreach (var folder in folders)
        {
            var name = System.IO.Path.GetFileName(folder);
            if (name.Length != prefix.Length + 16 || !IsLowerHex(name.AsSpan(prefix.Length))) continue;
            if (new DirectoryInfo(folder).LinkTarget is not null) continue;
            try
            {
                // A folder without its lock is being made by a run starting now; one whose lock is held is in use.
                using (new FileStream(System.IO.Path.Combine(folder, LockName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            TryDeleteFolder(folder);
        }
    }

    private static bool IsLowerHex(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (!char.IsAsciiHexDigitLower(c)) return false;
        }
        return true;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteFolder(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Takes the download's progress off the network's thread to the UI thread: the newest only, with at most one post
    /// waiting, so a fast download doesn't flood the dispatcher.
    /// </summary>
    private sealed class ProgressPoster(UpdateCenter center, Dispatcher dispatcher, int generation) : IProgress<UpdateProgress>
    {
        private readonly Lock _lock = new();
        private UpdateProgress _latest;
        private int _posted;

        public void Report(UpdateProgress value)
        {
            lock (_lock) _latest = value;
            if (Interlocked.Exchange(ref _posted, 1) == 1) return;
            dispatcher.Post(() =>
            {
                Volatile.Write(ref _posted, 0);
                UpdateProgress latest;
                lock (_lock) latest = _latest;
                if (generation == center._generation && center._status.Peek() == UpdateStatus.Downloading) center._progress.Value = latest;
            });
        }
    }
}
