using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// Updates the running app bundle (<see cref="IUpdateInstaller"/>): unpacks the archive into a staging folder beside it
/// (<c>.&lt;name&gt;.cis-update-&lt;random&gt;</c>, only the user may open it, on the app's volume), checks the staged
/// bundle's code signature against the running app's (<see cref="MacCodeIdentity"/>), swaps the two folders in one step
/// (<c>renamex_np</c> with <c>RENAME_SWAP</c>), and opens the app again after the process ends (<see cref="MacRelaunch"/>,
/// through <c>/usr/bin/open</c>, so LaunchServices opens it as any app is opened: in the user's own session and
/// environment, brought forward, with the system's checks).
/// </summary>
/// <remarks>
/// A staging folder in use is locked (<c>flock</c> on a file in it) for as long as its staged update is held, which the
/// system lets go of when the process ends; <see cref="CleanUp"/> leaves a locked one alone.
/// </remarks>
internal sealed class MacUpdateInstaller : IUpdateInstaller
{
    private const string StagingMarker = ".cis-update-";
    private const string LockName = ".lock";
    private const string Opener = "/usr/bin/open";

    private readonly MacCodeIdentity _identity;
    private readonly string _relaunchProgram;
    private readonly Func<string, IReadOnlyList<string>> _relaunchArguments;

    /// <param name="appPath">The bundle updates replace.</param>
    /// <param name="identity">What the running app is signed as, that an update must match.</param>
    /// <param name="relaunchProgram">What opens the app after the process ends (an absolute path), and its arguments for the app's path.</param>
    internal MacUpdateInstaller(string appPath, MacCodeIdentity identity, string relaunchProgram, Func<string, IReadOnlyList<string>> relaunchArguments)
    {
        AppPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appPath));
        _identity = identity;
        _relaunchProgram = relaunchProgram;
        _relaunchArguments = relaunchArguments;
    }

    /// <summary>The running app's updater; null when the process isn't an app bundle's code (run with <c>dotnet</c>, say).</summary>
    public static MacUpdateInstaller? Create()
    {
        if (RunningBundle() is not { } bundle) return null;
        // The code running must be that bundle's: not, say, a host that loaded the app from elsewhere.
        if (MacCodeIdentity.OfRunningApp() is not { } running || !SamePath(running.Path, bundle)) return null;
        return new MacUpdateInstaller(bundle, running.Identity, Opener, app => ["-n", app]);
    }

    /// <summary>The app bundle the process runs from; null outside one.</summary>
    internal static string? RunningBundle() => MainBundlePath() is { } bundle && bundle.EndsWith(".app", StringComparison.Ordinal) ? bundle : null;

    private static string? MainBundlePath()
    {
        var bundle = CoreFoundation.CFBundleGetMainBundle();
        if (bundle == 0) return null;
        var url = CoreFoundation.CFBundleCopyBundleURL(bundle);
        if (url == 0) return null;
        try
        {
            return CoreFoundation.FilePath(url) is { } path ? Path.TrimEndingDirectorySeparator(path) : null;
        }
        finally
        {
            CoreFoundation.CFRelease(url);
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.Ordinal);

    public string AppPath { get; }

    private string Folder => Path.GetDirectoryName(AppPath)!;

    private string StagingPrefix => $".{Path.GetFileName(AppPath)}{StagingMarker}";

    public string? Refusal => RefusalFor(AppPath);

    /// <summary>Why the bundle at <paramref name="app"/> can't be replaced, or null.</summary>
    internal static unsafe string? RefusalFor(string app)
    {
        // App Translocation: an app opened from where it was downloaded (quarantined, not moved by the user) runs from a
        // read-only copy at a random path; the system offers no public way to ask, but the path says it.
        if (app.Contains("/AppTranslocation/", StringComparison.Ordinal))
        {
            return "macOS is running the app from a temporary copy, as it was opened where it was downloaded. Move it to the Applications folder and open it again to update it.";
        }
        var info = new DirectoryInfo(app);
        if (!info.Exists) return "The app isn't where it was opened from any more.";
        if (info.LinkTarget is not null) return "The app is opened through a link; open it where it is to update it.";
        UpdatePosix.Statvfs volume;
        if (UpdatePosix.statvfs(app, &volume) != 0) return $"The app's volume can't be read ({UpdatePosix.Describe(Marshal.GetLastPInvokeError())}).";
        if ((volume.Flag & UpdatePosix.ReadOnlyVolume) != 0)
        {
            return "The app is on a volume that can't be changed (a disk image?). Copy it to the Applications folder and open it from there to update it.";
        }
        var folder = Path.GetDirectoryName(app)!;
        if (UpdatePosix.access(folder, UpdatePosix.WriteAccess) != 0 || UpdatePosix.access(app, UpdatePosix.WriteAccess) != 0)
        {
            return $"You can't change the app or the folder it is in ({folder}), so it can't be updated there.";
        }
        return null;
    }

    public Task<IStagedUpdate> StageAsync(string archivePath, UpdateInstallOptions? options = null, CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(archivePath);
        options ??= new UpdateInstallOptions();
        if (!options.ArchiveSha256.IsEmpty && options.ArchiveSha256.Length != SHA256.HashSizeInBytes)
        {
            throw new ArgumentException("A SHA-256 is 32 bytes.", nameof(options));
        }
        return Task.Run<IStagedUpdate>(() => Stage(archivePath, options, cancellation), cancellation);
    }

    private MacStagedUpdate Stage(string archivePath, UpdateInstallOptions options, CancellationToken cancellation)
    {
        if (Refusal is { } refusal) throw new UpdateInstallException(UpdateInstallProblem.CannotReplace, refusal);
        // Before unpacking anything: an app that can't be updated says so at once.
        var allowAdHoc = options.AllowAdHocSigned;
        _ = _identity.RequirementForUpdate(allowAdHoc);
        if (_identity.IsAdHoc && options.ArchiveSha256.IsEmpty)
        {
            throw new UpdateInstallException(UpdateInstallProblem.SignatureMismatch,
                "The running app is signed ad hoc, so its update is installed only as the archive its signed feed names (UpdateInstallOptions.ArchiveSha256).");
        }
        using var archive = OpenArchive(archivePath);
        if (!options.ArchiveSha256.IsEmpty) CheckHash(archive, options.ArchiveSha256.Span, cancellation);
        var staging = MakeStagingFolder();
        var held = Lock(staging);
        try
        {
            if (!SameVolume(staging, AppPath))
            {
                throw new UpdateInstallException(UpdateInstallProblem.CannotReplace, "The app's folder is on another volume than the app, so it can't be replaced in one step.");
            }
            var bundle = MacBundleArchive.Extract(archive, Path.Combine(staging, "new"), cancellation);
            cancellation.ThrowIfCancellationRequested();
            _identity.CheckUpdate(bundle, allowAdHoc);
            return new MacStagedUpdate(this, staging, bundle, held);
        }
        catch
        {
            held.Dispose();
            DeleteQuietly(staging);
            throw;
        }
    }

    private static FileStream OpenArchive(string path)
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateInstallException(UpdateInstallProblem.Failed, $"The update's archive can't be read: {ex.Message}", ex);
        }
    }

    /// <summary>Checks the archive's SHA-256 and goes back to its start, where it is unpacked from.</summary>
    private static void CheckHash(FileStream archive, ReadOnlySpan<byte> expected, CancellationToken cancellation)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 16];
        try
        {
            int read;
            while ((read = archive.Read(buffer)) > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
            }
            archive.Position = 0;
        }
        catch (IOException ex)
        {
            throw new UpdateInstallException(UpdateInstallProblem.Failed, $"The update's archive can't be read: {ex.Message}", ex);
        }
        Span<byte> actual = stackalloc byte[SHA256.HashSizeInBytes];
        _ = hash.GetHashAndReset(actual);
        if (!actual.SequenceEqual(expected))
        {
            throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive, "The update's archive isn't the one its feed names: its SHA-256 differs.");
        }
    }

    /// <summary>A new, empty folder beside the app that only the user may open, named so <see cref="CleanUp"/> knows it.</summary>
    private string MakeStagingFolder()
    {
        for (var attempt = 0; ; attempt++)
        {
            var path = Path.Combine(Folder, StagingPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)));
            // mkdir fails if anything is there, a link included: the folder is the one made here.
            if (UpdatePosix.mkdir(path, 0b111_000_000) == 0) return path;
            var error = Marshal.GetLastPInvokeError();
            // EEXIST: another name.
            if (error != 17 || attempt == 8)
            {
                throw new UpdateInstallException(UpdateInstallProblem.Failed, $"A folder for the update can't be made beside the app: {UpdatePosix.Describe(error)}");
            }
        }
    }

    /// <summary>Holds the staging folder's lock, made new in it.</summary>
    private static FileStream Lock(string staging)
    {
        var file = new FileStream(Path.Combine(staging, LockName), new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.ReadWrite,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
        if (UpdatePosix.flock(checked((int)file.SafeFileHandle.DangerousGetHandle()), UpdatePosix.LockExclusiveNow) != 0)
        {
            file.Dispose();
            throw new UpdateInstallException(UpdateInstallProblem.Failed, "The update's folder can't be locked.");
        }
        return file;
    }

    /// <summary>Whether the staging folder at <paramref name="path"/> is locked by a run (this one or another) holding a staged update.</summary>
    private static bool IsLocked(string path)
    {
        try
        {
            using var file = new FileStream(Path.Combine(path, LockName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return UpdatePosix.flock(checked((int)file.SafeFileHandle.DangerousGetHandle()), UpdatePosix.LockExclusiveNow) != 0;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Can't tell: left alone.
            return true;
        }
    }

    private static unsafe bool SameVolume(string a, string b)
    {
        UpdatePosix.Statvfs first, second;
        return UpdatePosix.statvfs(a, &first) == 0 && UpdatePosix.statvfs(b, &second) == 0 && first.FileSystemId == second.FileSystemId;
    }

    /// <summary>Swaps the staged bundle with the app's (see <see cref="IStagedUpdate.Install"/>).</summary>
    internal void Swap(string staged)
    {
        if (Refusal is { } refusal) throw new UpdateInstallException(UpdateInstallProblem.CannotReplace, refusal);
        if (UpdatePosix.renamex_np(staged, AppPath, UpdatePosix.RenameSwap) == 0)
        {
            Touch();
            return;
        }
        var error = Marshal.GetLastPInvokeError();
        // A volume without the swap (neither APFS nor HFS+): the old bundle moved aside, the new one into its place, and
        // the old one back if that fails, so the app's path is never left empty for long, nor for good.
        if (error is not (UpdatePosix.NotSupported or 22))
        {
            throw new UpdateInstallException(UpdateInstallProblem.Failed, $"The app couldn't be replaced: {UpdatePosix.Describe(error)}");
        }
        var aside = staged + ".old";
        if (UpdatePosix.rename(AppPath, aside) != 0)
        {
            throw new UpdateInstallException(UpdateInstallProblem.Failed, $"The app couldn't be moved aside: {UpdatePosix.Describe(Marshal.GetLastPInvokeError())}");
        }
        if (UpdatePosix.rename(staged, AppPath) != 0)
        {
            var why = UpdatePosix.Describe(Marshal.GetLastPInvokeError());
            _ = UpdatePosix.rename(aside, AppPath);
            throw new UpdateInstallException(UpdateInstallProblem.Failed, $"The app couldn't be replaced: {why}");
        }
        // The old bundle where the swap would have left it.
        _ = UpdatePosix.rename(aside, staged);
        Touch();
    }

    /// <summary>The bundle's modification time is now: LaunchServices and the Finder look again at what it holds.</summary>
    private unsafe void Touch() => _ = UpdatePosix.utimes(AppPath, null);

    public IRelaunch RelaunchAfterExit()
    {
        try
        {
            return MacRelaunch.Start(_relaunchProgram, _relaunchArguments(AppPath));
        }
        catch (InvalidOperationException ex)
        {
            throw new UpdateInstallException(UpdateInstallProblem.Failed, ex.Message, ex);
        }
    }

    public void CleanUp()
    {
        string[] leftovers;
        try
        {
            leftovers = Directory.GetDirectories(Folder, StagingPrefix + "*");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        foreach (var path in leftovers)
        {
            var name = Path.GetFileName(path);
            // Only a folder made here: the exact name, a folder itself and not a link, and not one a run is using.
            if (name.Length != StagingPrefix.Length + 12 || !IsHex(name.AsSpan(StagingPrefix.Length))) continue;
            if (new DirectoryInfo(path).LinkTarget is not null || IsLocked(path)) continue;
            DeleteQuietly(path);
        }
    }

    private static bool IsHex(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (!char.IsAsciiHexDigitLower(c) && !char.IsAsciiDigit(c)) return false;
        }
        return true;
    }

    /// <summary>Removes a staging folder; links in it are removed, never followed. What can't be removed is left for the next clean-up.</summary>
    internal static void DeleteQuietly(string path)
    {
        try
        {
            MakeRemovable(path);
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Gives the user write access to each folder in <paramref name="path"/> (a bundle may have read-only ones), not through links.</summary>
    private static void MakeRemovable(string path)
    {
        var info = new DirectoryInfo(path);
        if (info.LinkTarget is not null) return;
        File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (var folder in info.EnumerateDirectories())
        {
            if (folder.LinkTarget is null) MakeRemovable(folder.FullName);
        }
    }
}

/// <summary>A bundle unpacked and checked beside the app (<see cref="IStagedUpdate"/>).</summary>
internal sealed class MacStagedUpdate : IStagedUpdate
{
    private readonly MacUpdateInstaller _installer;
    private readonly string _staging;
    private readonly object _gate = new();
    private FileStream? _lock;

    internal MacStagedUpdate(MacUpdateInstaller installer, string staging, string bundlePath, FileStream held)
    {
        _installer = installer;
        _staging = staging;
        BundlePath = bundlePath;
        _lock = held;
        Version = ReadVersion(bundlePath);
    }

    public string BundlePath { get; }

    public string? Version { get; }

    public bool IsInstalled { get; private set; }

    public void Install()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_lock is null, this);
            if (IsInstalled) return;
            _installer.Swap(BundlePath);
            IsInstalled = true;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_lock is null) return;
            _lock.Dispose();
            _lock = null;
            // Not installed: nothing of it is needed. Installed: the old bundle is there, and the running app may still
            // read from it until it ends, so it is left for the next run's clean-up.
            if (!IsInstalled) MacUpdateInstaller.DeleteQuietly(_staging);
        }
    }

    /// <summary>The bundle's <c>CFBundleShortVersionString</c>, as CoreFoundation reads its Info.plist; null if it has none.</summary>
    private static string? ReadVersion(string bundle)
    {
        var url = CoreFoundation.CreateFileUrl(bundle);
        if (url == 0) return null;
        try
        {
            var cfBundle = CoreFoundation.CFBundleCreate(0, url);
            if (cfBundle == 0) return null;
            try
            {
                var key = CoreFoundation.CreateString("CFBundleShortVersionString");
                try
                {
                    return CoreFoundation.ToManagedString(CoreFoundation.CFBundleGetValueForInfoDictionaryKey(cfBundle, key));
                }
                finally
                {
                    CoreFoundation.CFRelease(key);
                }
            }
            finally
            {
                CoreFoundation.CFRelease(cfBundle);
            }
        }
        finally
        {
            CoreFoundation.CFRelease(url);
        }
    }
}
