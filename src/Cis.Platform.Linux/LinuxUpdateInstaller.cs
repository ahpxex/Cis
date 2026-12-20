using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Updates the running app's folder (<see cref="IUpdateInstaller"/>, <see cref="LinuxAppFolder"/>): unpacks the
/// archive (<see cref="LinuxAppArchive"/>) into a staging folder beside it (<c>.&lt;name&gt;.cis-update-&lt;random&gt;</c>,
/// hidden, only the user may open it, on the app's file system), checks the staged folder is a version of this app (its
/// identifier, and its executable: a program for the same processor), writes it to the disk, swaps the two folders in one
/// step (<c>renameat2</c> with <c>RENAME_EXCHANGE</c>), and runs the app again after the process ends
/// (<see cref="LinuxRelaunch"/>).
/// </summary>
/// <remarks>
/// <para>
/// Linux has no code signatures: nothing in the app says who made it. So an update is installed only as the archive its
/// signed feed names (<see cref="UpdateInstallOptions.ArchiveSha256"/>, checked in the same opening of the file it is
/// unpacked from), and only when the app allows that the feed's signature is the only proof of where an update came
/// from (<see cref="UpdateInstallOptions.AllowAdHocSigned"/>), as for an unsigned app on Windows.
/// </para>
/// <para>
/// A file system without the exchange (one that answers <c>EINVAL</c>: some network and FUSE file systems) gets two
/// renames, the second undone if it fails, as on Windows: the app's path is without a folder only between them. A folder
/// is renamed while the program in it runs, and while a process's current folder is in it, so nothing of the running
/// app is in the way. The staged files are written to the disk (<c>syncfs</c>) before the swap, and the folders the
/// swap changed after it, so a crash or power cut right after the update leaves a whole version, not files the disk never
/// got.
/// </para>
/// <para>
/// The app's path stays the same, so what the desktop knows of the app stays right: its desktop entry and MIME package
/// (written for the user by each run, <see cref="LinuxLinks"/>, or installed with the app) run the executable by that
/// path, and the new version writes its own as it starts, with any document types or URL schemes it added.
/// </para>
/// <para>
/// Where something else installs and updates the app, it isn't updated here (<see cref="Create"/>): an AppImage, a
/// Flatpak or a Snap gets an installer that only says so (<see cref="LinuxExternalUpdates"/>); an app in <c>/usr</c>
/// (outside <c>/usr/local</c>) is the system package manager's, whose files no one else changes, and is refused
/// (<see cref="Refusal"/>) even where the user could write there.
/// </para>
/// <para>
/// A staging folder in use is locked (<c>flock</c> on a file in it) for as long as its staged update is held, which the
/// kernel lets go of when the process ends; <see cref="CleanUp"/> leaves a locked one alone.
/// </para>
/// </remarks>
internal sealed class LinuxUpdateInstaller : IUpdateInstaller
{
    private const string StagingMarker = ".cis-update-";
    private const string LockName = ".lock";

    /// <summary>The tree a distribution's packages install into, but for <see cref="LocalTree"/>.</summary>
    private const string DistributionTree = "/usr";

    /// <summary>The tree under <see cref="DistributionTree"/> that is the machine's own (installed by its administrator).</summary>
    private const string LocalTree = "/usr/local";

    private readonly LinuxAppFolder _app;
    private readonly Func<string, IUpdateRelaunch> _relaunch;
    private readonly Func<string, string, int> _exchange;

    /// <param name="app">The app's folder, which updates replace.</param>
    /// <param name="relaunch">What runs a program after the process ends.</param>
    /// <param name="exchange">What trades two folders' places in one step: 0, or the <c>errno</c> (<see cref="Libc.Exchange"/>; tests give one that fails).</param>
    internal LinuxUpdateInstaller(LinuxAppFolder app, Func<string, IUpdateRelaunch>? relaunch = null, Func<string, string, int>? exchange = null)
    {
        _app = app;
        _relaunch = relaunch ?? (program => LinuxRelaunch.Start(program, []));
        _exchange = exchange ?? Libc.Exchange;
    }

    /// <summary>
    /// The running app's updater: one that only says why it isn't updated here for an AppImage, a Flatpak or a Snap
    /// (<see cref="LinuxExternalUpdates.Of"/>); else the app's folder's; null when the process isn't run from its app's
    /// folder (run by the <c>dotnet</c> host, say).
    /// </summary>
    public static IUpdateInstaller? Create()
    {
        if (LinuxSystemRun.ThisExecutable() is not { } executable) return null;
        if (LinuxExternalUpdates.Of(executable, Environment.GetEnvironmentVariable, LinuxSandbox.IsFlatpak) is { } external) return external;
        return LinuxAppFolder.OfRunningApp() is { } app ? new LinuxUpdateInstaller(app) : null;
    }

    public string AppPath => _app.Path;

    private string Folder => Path.GetDirectoryName(AppPath)!;

    private string StagingPrefix => $".{Path.GetFileName(AppPath)}{StagingMarker}";

    public string? Refusal => RefusalFor(AppPath);

    /// <summary>Why the app's folder at <paramref name="app"/> can't be replaced, or null.</summary>
    internal static string? RefusalFor(string app)
    {
        if (Libc.StatOf(app, followLinks: false, out _) is not { } status) return "The app isn't where it was opened from any more.";
        if ((status.Mode & Libc.FileTypeBits) == Libc.SymbolicLink) return "The app is opened through a link; open it where it is to update it.";
        if ((status.Mode & Libc.FileTypeBits) != Libc.Directory) return "The app isn't where it was opened from any more.";
        if (Path.GetDirectoryName(app) is not { } folder) return "The app's folder is the root folder, which can't be replaced.";
        if (IsUnder(app, DistributionTree) && !IsUnder(app, LocalTree))
        {
            return $"The app was installed by the system's package manager (it is in {folder}), which keeps it up to date: update it with the system's software updates.";
        }
        if (Libc.FileSystemOf(app, out var errno) is not { } fileSystem) return $"The app's file system can't be read ({Describe(errno)}).";
        if ((fileSystem.Flag & Libc.ST_RDONLY) != 0) return ReadOnly;
        foreach (var path in (ReadOnlySpan<string>)[folder, app])
        {
            // Replacing it writes into the folder it is in (the staging folder, then the new version), and moves the
            // app's folder (which updates its '..').
            var denied = Libc.CanWrite(path);
            if (denied == EROFS) return ReadOnly;
            if (denied != 0) return CantChange(folder);
        }
        // In a folder with the sticky bit (as /tmp has), only a folder's owner moves it.
        if (Libc.StatOf(folder, followLinks: true, out _) is { } parent && (parent.Mode & Libc.Sticky) != 0)
        {
            var user = Libc.getuid();
            if (user != 0 && status.Uid != user && parent.Uid != user) return CantChange(folder);
        }
        return null;
    }

    // EROFS: on a file system mounted read-only.
    private const int EROFS = 30;

    private const string ReadOnly =
        "The app is on a disk that can't be changed. Copy the app's folder somewhere of your own (your home folder) and open it from there to update it.";

    private static string CantChange(string folder) =>
        $"You can't change the app or the folder it is in ({folder}), so it can't be updated there. Copy the app's folder somewhere of your own (your home folder) and open it from there to update it.";

    private static bool IsUnder(string path, string tree) =>
        path.StartsWith(tree, StringComparison.Ordinal) && (path.Length == tree.Length || path[tree.Length] == '/');

    private static string Describe(int errno) => Marshal.GetPInvokeErrorMessage(errno);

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

    private LinuxStagedUpdate Stage(string archivePath, UpdateInstallOptions options, CancellationToken cancellation)
    {
        if (Refusal is { } refusal) throw new UpdateInstallException(UpdateInstallProblem.CannotReplace, refusal);
        // Before unpacking anything: an app that can't be updated says so at once.
        if (options.ArchiveSha256.IsEmpty)
        {
            throw new UpdateInstallException(UpdateInstallProblem.SignatureMismatch,
                "On Linux an update is installed only as the archive its signed feed names (UpdateInstallOptions.ArchiveSha256): Linux has no code signatures, so the feed's signature is the only proof of where an update came from.");
        }
        if (!options.AllowAdHocSigned)
        {
            throw new UpdateInstallException(UpdateInstallProblem.SignatureMismatch,
                "Linux has no code signatures, so an update's only proof of where it came from is its feed's signature; the app is updated only if it allows that (UpdateInstallOptions.AllowAdHocSigned).");
        }
        var machine = MachineOf(_app.ExecutablePath)
            ?? throw new UpdateInstallException(UpdateInstallProblem.Failed, $"The app's own program, {_app.ExecutablePath}, can't be read as one.");
        using var archive = OpenArchive(archivePath);
        CheckHash(archive, options.ArchiveSha256.Span, cancellation);
        var staging = MakeStagingFolder();
        FileStream? held = null;
        try
        {
            held = Lock(staging);
            if (!SameFileSystem(staging, AppPath))
            {
                throw new UpdateInstallException(UpdateInstallProblem.CannotReplace, "The app's folder is on another file system than the folder it is in (mounted there), so it can't be replaced in one step.");
            }
            var bundle = LinuxAppArchive.Extract(archive, Path.Combine(staging, "new"), cancellation);
            cancellation.ThrowIfCancellationRequested();
            var staged = CheckApp(bundle, machine);
            // On the disk before it is put in place (see the remarks).
            if (Libc.Flush(staging, wholeFileSystem: true) is not 0 and var error)
            {
                throw new UpdateInstallException(UpdateInstallProblem.Failed, $"The update couldn't be written to the disk: {Describe(error)}");
            }
            return new LinuxStagedUpdate(this, staging, bundle, staged.Version, held);
        }
        catch
        {
            held?.Dispose();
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

    /// <summary>
    /// The staged folder's description, checked to be a version of this app: its identifier, and its executable there, a
    /// file of its own (not a link) the user may run, a program for the same processor as the app's.
    /// </summary>
    private LinuxAppFolder CheckApp(string bundle, ushort machine)
    {
        LinuxAppFolder staged;
        try
        {
            staged = LinuxAppFolder.Read(bundle);
        }
        catch (FileNotFoundException)
        {
            throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive, $"The update's archive isn't an app's folder: it has no {LinuxAppFolder.MarkerName}.");
        }
        catch (InvalidDataException ex)
        {
            throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive, $"The update's archive isn't an app's folder: {ex.Message}", ex);
        }
        if (staged.Identifier != _app.Identifier)
        {
            throw new UpdateInstallException(UpdateInstallProblem.SignatureMismatch, $"The update is another app's: {staged.Identifier}, not {_app.Identifier}.");
        }
        var missing = $"The update has no program {_app.Executable}, which the app's desktop entry and launchers run.";
        if (staged.Executable != _app.Executable) throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive, missing);
        var status = Libc.StatOf(staged.ExecutablePath, followLinks: false, out _);
        if (status is not { } file || (file.Mode & Libc.FileTypeBits) != Libc.RegularFile || ((UnixFileMode)(file.Mode & 0xFFF) & UnixFileMode.UserExecute) == 0)
        {
            throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive, missing);
        }
        var stagedMachine = MachineOf(staged.ExecutablePath) ?? throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive, missing);
        if (stagedMachine != machine)
        {
            throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive,
                $"The update's program is built for another processor ({MachineName(stagedMachine)}) than the app's ({MachineName(machine)}).");
        }
        return staged;
    }

    /// <summary>The processor an ELF file is built for (its header's <c>e_machine</c>); null when it isn't an ELF file.</summary>
    internal static ushort? MachineOf(string file)
    {
        Span<byte> header = stackalloc byte[20];
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
            if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length) return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        if (!header[..4].SequenceEqual("\u007fELF"u8)) return null;
        // EI_DATA: 1 little-endian, 2 big-endian.
        return header[5] switch
        {
            1 => BinaryPrimitives.ReadUInt16LittleEndian(header[18..]),
            2 => BinaryPrimitives.ReadUInt16BigEndian(header[18..]),
            _ => null,
        };
    }

    private static string MachineName(ushort machine) => machine switch
    {
        3 => "x86",
        40 => "ARM",
        62 => "x86-64",
        183 => "ARM64",
        243 => "RISC-V",
        258 => "LoongArch",
        _ => $"ELF machine {machine}",
    };

    /// <summary>A new, empty folder beside the app that only the user may open, named so <see cref="CleanUp"/> knows it.</summary>
    private string MakeStagingFolder()
    {
        for (var attempt = 0; ; attempt++)
        {
            var path = Path.Combine(Folder, StagingPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)));
            // mkdir fails if anything is there, a link included: the folder is the one made here.
            var error = Libc.MakeFolder(path, 0b111_000_000);
            if (error == 0) return path;
            if (error != Libc.EEXIST || attempt == 8)
            {
                throw new UpdateInstallException(UpdateInstallProblem.Failed, $"A folder for the update can't be made beside the app: {Describe(error)}");
            }
        }
    }

    /// <summary>Holds the staging folder's lock, made new in it.</summary>
    private static FileStream Lock(string staging)
    {
        FileStream file;
        try
        {
            file = new FileStream(Path.Combine(staging, LockName), new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.ReadWrite,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateInstallException(UpdateInstallProblem.Failed, $"The update's folder can't be locked: {ex.Message}", ex);
        }
        if (Libc.flock(checked((int)file.SafeFileHandle.DangerousGetHandle()), Libc.LOCK_EX | Libc.LOCK_NB) != 0)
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
            return Libc.flock(checked((int)file.SafeFileHandle.DangerousGetHandle()), Libc.LOCK_EX | Libc.LOCK_NB) != 0;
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

    /// <summary>Whether the two are on the same mounted file system (the same device), where a rename moves between them.</summary>
    private static bool SameFileSystem(string a, string b) =>
        Libc.StatOf(a, followLinks: false, out _) is { } first && Libc.StatOf(b, followLinks: false, out _) is { } second
        && first.DeviceMajor == second.DeviceMajor && first.DeviceMinor == second.DeviceMinor;

    /// <summary>
    /// Swaps the staged folder with the app's (see <see cref="IStagedUpdate.Install"/>), leaving the old one in the
    /// staging folder as <c>old</c>.
    /// </summary>
    internal void Swap(string staging, string staged)
    {
        if (Refusal is { } refusal) throw new UpdateInstallException(UpdateInstallProblem.CannotReplace, refusal);
        var aside = Path.Combine(staging, "old");
        var error = _exchange(staged, AppPath);
        if (error == 0)
        {
            // The old folder is where the new one was; named for what it is (if that fails, it is still in the staging folder).
            _ = Libc.Rename(staged, aside);
        }
        else if (error is Libc.EINVAL or Libc.ENOSYS or Libc.EOPNOTSUPP)
        {
            // A file system without the exchange: two renames, the second undone if it fails.
            if (Libc.Rename(AppPath, aside) is not 0 and var moveAside)
            {
                throw new UpdateInstallException(UpdateInstallProblem.Failed, $"The app's folder couldn't be moved aside: {Describe(moveAside)}");
            }
            if (Libc.Rename(staged, AppPath) is not 0 and var moveIn)
            {
                var back = Libc.Rename(aside, AppPath);
                throw new UpdateInstallException(UpdateInstallProblem.Failed, back == 0
                    ? $"The app couldn't be replaced: {Describe(moveIn)}"
                    : $"The app couldn't be replaced ({Describe(moveIn)}), nor moved back ({Describe(back)}): it is now at {aside}.");
            }
        }
        else
        {
            throw new UpdateInstallException(UpdateInstallProblem.Failed, $"The app couldn't be replaced: {Describe(error)}");
        }
        // The folders' new entries on the disk (see the remarks); the update is in place either way.
        _ = Libc.Flush(Folder, wholeFileSystem: false);
        _ = Libc.Flush(staging, wholeFileSystem: false);
    }

    public IUpdateRelaunch RelaunchAfterExit()
    {
        try
        {
            return _relaunch(_app.ExecutablePath);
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
            leftovers = Directory.GetDirectories(Folder, StagingPrefix + "*", new EnumerationOptions { AttributesToSkip = 0 });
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
            if (Libc.StatOf(path, followLinks: false, out _) is not { } status || (status.Mode & Libc.FileTypeBits) != Libc.Directory) continue;
            if (IsLocked(path)) continue;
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

    /// <summary>Gives the user write access to each folder in <paramref name="path"/> (an app may have read-only ones), not through links.</summary>
    private static void MakeRemovable(string path)
    {
        var info = new DirectoryInfo(path);
        if (info.LinkTarget is not null) return;
        File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (var folder in info.EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = 0 }))
        {
            if (folder.LinkTarget is null) MakeRemovable(folder.FullName);
        }
    }
}

/// <summary>An app's folder unpacked and checked beside the app (<see cref="IStagedUpdate"/>).</summary>
internal sealed class LinuxStagedUpdate : IStagedUpdate
{
    private readonly LinuxUpdateInstaller _installer;
    private readonly string _staging;
    private readonly object _gate = new();
    private FileStream? _lock;

    internal LinuxStagedUpdate(LinuxUpdateInstaller installer, string staging, string bundlePath, string version, FileStream held)
    {
        _installer = installer;
        _staging = staging;
        BundlePath = bundlePath;
        Version = version;
        _lock = held;
    }

    public string BundlePath { get; }

    /// <summary>The version the staged folder's description gives (<see cref="LinuxAppFolder.Version"/>).</summary>
    public string? Version { get; }

    public bool IsInstalled { get; private set; }

    public void Install()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_lock is null, this);
            if (IsInstalled) return;
            _installer.Swap(_staging, BundlePath);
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
            // Not installed: nothing of it is needed. Installed: the old folder is there, and the running app may still
            // read from it until it ends, so it is left for the next run's clean-up.
            if (!IsInstalled) LinuxUpdateInstaller.DeleteQuietly(_staging);
        }
    }
}

/// <summary>
/// The updater of an app that something else installs and keeps up to date (<see cref="LinuxUpdateInstaller.Create"/>):
/// it updates nothing, and says why (<see cref="Refusal"/>) and where updates come from instead.
/// </summary>
/// <param name="AppPath">What the other installed: the AppImage file, the snap's folder, the Flatpak's app folder.</param>
/// <param name="Refusal">Why the app isn't updated here, in words for the user.</param>
internal sealed record LinuxExternalUpdates(string AppPath, string Refusal) : IUpdateInstaller
{
    /// <summary>
    /// The updater of the app run as <paramref name="executable"/> when something else updates it, read from
    /// <paramref name="environment"/>; null otherwise:
    /// <list type="bullet">
    /// <item>An AppImage: its runtime mounts it and runs the app from there, naming the file in <c>APPIMAGE</c> and the
    /// mount in <c>APPDIR</c> (the executable is in it; a program started by an AppImage's app inherits the variables, but
    /// not the place). An AppImage is one file its publisher hands out whole, updated by downloading the new one, or by
    /// AppImageUpdate from the update information it carries.</item>
    /// <item>A Flatpak (<paramref name="flatpak"/>): Flatpak installs and updates its apps, and they can't write where
    /// they are installed.</item>
    /// <item>A Snap: snapd mounts it at <c>SNAP</c> (the executable is in it) and refreshes it on its own.</item>
    /// </list>
    /// </summary>
    internal static LinuxExternalUpdates? Of(string executable, Func<string, string?> environment, bool flatpak)
    {
        if (environment("APPIMAGE") is { Length: > 0 } image && Path.IsPathFullyQualified(image)
            && environment("APPDIR") is { Length: > 0 } mount && IsUnder(executable, mount))
        {
            return new LinuxExternalUpdates(image,
                $"The app runs from an AppImage ({image}), which this app doesn't replace: download the new version's AppImage from where you got this one, or update it with AppImageUpdate.");
        }
        if (flatpak)
        {
            return new LinuxExternalUpdates(Path.GetDirectoryName(executable) ?? executable,
                "The app is installed with Flatpak, which keeps it up to date: update it from your software center, or with flatpak update.");
        }
        if (environment("SNAP") is { Length: > 0 } snap && IsUnder(executable, snap))
        {
            return new LinuxExternalUpdates(snap, "The app is installed as a snap, which snapd keeps up to date on its own: snap refresh updates it now.");
        }
        return null;
    }

    private static bool IsUnder(string path, string tree)
    {
        tree = Path.TrimEndingDirectorySeparator(tree);
        return path.StartsWith(tree + "/", StringComparison.Ordinal);
    }

    public Task<IStagedUpdate> StageAsync(string archivePath, UpdateInstallOptions? options = null, CancellationToken cancellation = default) =>
        Task.FromException<IStagedUpdate>(new UpdateInstallException(UpdateInstallProblem.CannotReplace, Refusal));

    /// <exception cref="UpdateInstallException">Always: nothing was installed here to open (<see cref="UpdateInstallProblem.CannotReplace"/>).</exception>
    public IUpdateRelaunch RelaunchAfterExit() => throw new UpdateInstallException(UpdateInstallProblem.CannotReplace, Refusal);

    /// <summary>Nothing: no update was ever staged here.</summary>
    public void CleanUp()
    {
    }
}
