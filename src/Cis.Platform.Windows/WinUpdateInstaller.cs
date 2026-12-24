using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

/// <summary>
/// Updates the running app's folder (<see cref="IUpdateInstaller"/>, <see cref="WinAppFolder"/>): unpacks the archive
/// into a staging folder beside it (<c>.&lt;name&gt;.cis-update-&lt;random&gt;</c>, hidden, on the app's volume and
/// with the security the app's folder has from the folder they are in), checks the staged folder is a version of this
/// app (its identifier and executable) and, when the running app is signed, that every program in it is signed by the
/// same publisher; moves the app's folder into the staging folder and the staged one into its place; and opens the app
/// again after the process ends (<see cref="WinAfterExit"/>, through <c>start</c>, as the shell opens a program).
/// </summary>
/// <remarks>
/// <para>
/// Windows has no swap of two folders in one step, so installing is two renames, the second undone (the app's folder
/// moved back) if it fails: the app's path is without a folder only between the two. A folder can be renamed while
/// the program in it runs, but not while a process's current folder is in it: the app's own is moved out of it first
/// (to the folder it is in); another program's (a command prompt open in it) holds it, and the install fails, the app as
/// it was.
/// </para>
/// <para>
/// A code signature covers a program, not the app's other files, so an update is installed only as the archive its
/// signed feed names (<see cref="UpdateInstallOptions.ArchiveSha256"/>), and an app that isn't signed (as
/// <c>dotnet publish</c> leaves it) only when it allows that (<see cref="UpdateInstallOptions.AllowAdHocSigned"/>), the
/// feed's signature then being the only proof of where the update came from. A program is any file that starts as one
/// does ("MZ"), whatever its name.
/// </para>
/// <para>
/// A staging folder in use is locked (a file in it held open, shared with no one) for as long as its staged update is
/// held, which the system lets go of when the process ends; <see cref="CleanUp"/> leaves a locked one alone.
/// </para>
/// </remarks>
internal sealed class WinUpdateInstaller : IUpdateInstaller
{
    private const string StagingMarker = ".cis-update-";
    private const string LockName = ".lock";

    // ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION.
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    /// <summary>How long a rename of the app's folder is tried again while something (a virus scanner) has it open.</summary>
    private static readonly TimeSpan s_renameRetry = TimeSpan.FromSeconds(3);

    private readonly WinAppFolder _app;
    private readonly Lazy<CodeSignature> _signature;
    private readonly Func<string, string, IUpdateRelaunch> _relaunch;

    /// <param name="app">The app's folder, which updates replace.</param>
    /// <param name="signature">The running app's signature, read when first needed (off the UI thread).</param>
    /// <param name="relaunch">What opens a program in a folder after the process ends.</param>
    internal WinUpdateInstaller(WinAppFolder app, Func<CodeSignature> signature, Func<string, string, IUpdateRelaunch>? relaunch = null)
    {
        _app = app;
        _signature = new Lazy<CodeSignature>(signature, LazyThreadSafetyMode.ExecutionAndPublication);
        _relaunch = relaunch ?? WinAfterExit.Relaunch;
    }

    /// <summary>The running app's updater; null when the process isn't run from its app's folder (run by the <c>dotnet</c> host, say).</summary>
    public static WinUpdateInstaller? Create() =>
        WinAppFolder.OfRunningApp() is { } app ? new WinUpdateInstaller(app, () => WinCodeSigning.SignatureOf(app.ExecutablePath)) : null;

    public string AppPath => _app.Path;

    private string? Folder => Path.GetDirectoryName(AppPath);

    private string StagingPrefix => $".{Path.GetFileName(AppPath)}{StagingMarker}";

    public string? Refusal => RefusalFor(AppPath);

    /// <summary>Why the app's folder at <paramref name="app"/> can't be replaced, or null.</summary>
    internal static string? RefusalFor(string app)
    {
        var info = new DirectoryInfo(app);
        if (!info.Exists) return "The app isn't where it was opened from any more.";
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return "The app is opened through a link; open it where it is to update it.";
        if (Path.GetDirectoryName(app) is not { } folder) return "The app's folder is a drive's root, which can't be replaced.";
        // Opened as replacing it will: the app's folder to move it (delete access), the folder it is in to put the
        // staging folder and then the new version there.
        return Problem(app, Kernel32.DELETE) is { } problem ? Describe(problem, folder)
            : Problem(folder, Kernel32.FILE_ADD_SUBDIRECTORY | Kernel32.FILE_ADD_FILE) is { } other ? Describe(other, folder)
            : null;
    }

    /// <summary>The Win32 error opening <paramref name="path"/> for <paramref name="access"/> gives, or null when it opens (or is only in use now).</summary>
    private static unsafe int? Problem(string path, uint access)
    {
        var handle = Kernel32.CreateFileW(path, access, Kernel32.FILE_SHARE_READ | Kernel32.FILE_SHARE_WRITE | Kernel32.FILE_SHARE_DELETE, null,
            Kernel32.OPEN_EXISTING, Kernel32.FILE_FLAG_BACKUP_SEMANTICS | Kernel32.FILE_FLAG_OPEN_REPARSE_POINT, 0);
        if (handle != Kernel32.INVALID_HANDLE_VALUE)
        {
            _ = Kernel32.CloseHandle(handle);
            return null;
        }
        var error = Marshal.GetLastPInvokeError();
        // ERROR_SHARING_VIOLATION: open now without letting it be moved (the process's own current folder, often the
        // app's as Explorer starts it); installing moves this process's out, and says if another's holds it.
        return error == 32 ? null : error;
    }

    private static string Describe(int error, string folder) => error switch
    {
        5 => $"You can't change the app or the folder it is in ({folder}), so it can't be updated there. Copy the app's folder somewhere of your own (your user folder) and open it from there to update it.",
        19 => "The app is on a disk that can't be changed. Copy the app's folder to your computer and open it from there to update it.",
        _ => $"The app's folder can't be changed ({new System.ComponentModel.Win32Exception(error).Message}).",
    };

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

    private WinStagedUpdate Stage(string archivePath, UpdateInstallOptions options, CancellationToken cancellation)
    {
        if (Refusal is { } refusal) throw new UpdateInstallException(UpdateInstallProblem.CannotReplace, refusal);
        // Before unpacking anything: an app that can't be updated says so at once.
        if (options.ArchiveSha256.IsEmpty)
        {
            throw new UpdateInstallException(UpdateInstallProblem.SignatureMismatch,
                "On Windows an update is installed only as the archive its signed feed names (UpdateInstallOptions.ArchiveSha256): a code signature covers the app's programs, not its other files.");
        }
        var running = _signature.Value;
        if (running.State == SignatureState.Invalid)
        {
            throw new UpdateInstallException(UpdateInstallProblem.SignatureMismatch, $"The running app's own signature doesn't hold ({running.Problem}), so no update can be checked against it.");
        }
        if (running.State == SignatureState.Unsigned && !options.AllowAdHocSigned)
        {
            throw new UpdateInstallException(UpdateInstallProblem.SignatureMismatch,
                "The running app isn't signed, so an update's only proof of where it came from is its feed's signature; it is updated only if it allows that (UpdateInstallOptions.AllowAdHocSigned).");
        }
        using var archive = OpenArchive(archivePath);
        CheckHash(archive, options.ArchiveSha256.Span, cancellation);
        var staging = MakeStagingFolder();
        FileStream? held = null;
        try
        {
            held = Lock(staging);
            var bundle = WinAppArchive.Extract(archive, Path.Combine(staging, "new"), cancellation);
            cancellation.ThrowIfCancellationRequested();
            var staged = CheckApp(bundle);
            CheckSignatures(bundle, running, cancellation);
            return new WinStagedUpdate(this, staging, bundle, staged.Version, held);
        }
        catch
        {
            held?.Dispose();
            DeleteQuietly(staging);
            throw;
        }
    }

    /// <summary>
    /// Installs the app's folder in <paramref name="archive"/> at once, for the app's installer (<see cref="WinSetup"/>):
    /// unpacked and checked beside the app like an update, then moved into the app's place, whose folder goes first with
    /// <paramref name="replaces"/> (else there is none, or an empty one). The archive is the installer's own, checked by
    /// it.
    /// </summary>
    /// <exception cref="UpdateInstallException">It couldn't be: the app is as it was.</exception>
    internal void Install(Stream archive, bool replaces)
    {
        try
        {
            Directory.CreateDirectory(Folder!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateInstallException(UpdateInstallProblem.CannotReplace, $"The folder for the app can't be made: {ex.Message}", ex);
        }
        var staging = MakeStagingFolder();
        try
        {
            using var held = Lock(staging);
            var bundle = WinAppArchive.Extract(archive, Path.Combine(staging, "new"), CancellationToken.None);
            _ = CheckApp(bundle);
            if (replaces)
            {
                Swap(staging, bundle);
                return;
            }
            LeaveAppFolder();
            if (Directory.Exists(AppPath)) Directory.Delete(AppPath);
            if (Move(bundle, AppPath) is { } problem)
                throw new UpdateInstallException(UpdateInstallProblem.Failed, $"The app's folder couldn't be put in place: {Explain(problem)}", problem);
        }
        finally
        {
            DeleteQuietly(staging);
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

    /// <summary>The staged folder's description, checked to be a version of this app: its identifier, and its executable there.</summary>
    private WinAppFolder CheckApp(string bundle)
    {
        WinAppFolder staged;
        try
        {
            staged = WinAppFolder.Read(bundle);
        }
        catch (FileNotFoundException)
        {
            throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive, $"The update's archive isn't an app's folder: it has no {WinAppFolder.MarkerName}.");
        }
        catch (InvalidDataException ex)
        {
            throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive, $"The update's archive isn't an app's folder: {ex.Message}", ex);
        }
        if (staged.Identifier != _app.Identifier)
        {
            throw new UpdateInstallException(UpdateInstallProblem.SignatureMismatch, $"The update is another app's: {staged.Identifier}, not {_app.Identifier}.");
        }
        if (!string.Equals(staged.Executable, _app.Executable, StringComparison.OrdinalIgnoreCase) || !IsProgram(staged.ExecutablePath))
        {
            throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive, $"The update has no program {_app.Executable}, which the app's shortcuts and registrations open.");
        }
        return staged;
    }

    /// <summary>
    /// Checks every program in the staged folder: signed by the running app's publisher when it is signed; when it isn't,
    /// none with a signature that doesn't hold.
    /// </summary>
    private static void CheckSignatures(string bundle, CodeSignature running, CancellationToken cancellation)
    {
        foreach (var file in FilesIn(bundle))
        {
            cancellation.ThrowIfCancellationRequested();
            if (!IsProgram(file)) continue;
            var name = Path.GetRelativePath(bundle, file);
            var signature = WinCodeSigning.SignatureOf(file);
            if (signature.State == SignatureState.Invalid)
            {
                throw new UpdateInstallException(UpdateInstallProblem.SignatureMismatch, $"The update's {name} has a signature that doesn't hold: {signature.Problem}.");
            }
            if (running.State != SignatureState.Signed) continue;
            if (signature.State != SignatureState.Signed)
            {
                throw new UpdateInstallException(UpdateInstallProblem.SignatureMismatch, $"The update's {name} isn't signed, and the app is (by {running.Publisher}).");
            }
            if (signature.Publisher != running.Publisher)
            {
                throw new UpdateInstallException(UpdateInstallProblem.SignatureMismatch, $"The update's {name} is signed by {signature.Publisher}, not by the app's publisher, {running.Publisher}.");
            }
        }
    }

    /// <summary>Every file under <paramref name="folder"/>, not through links (the unpacked folder has none, but it is the rule).</summary>
    private static IEnumerable<string> FilesIn(string folder)
    {
        var pending = new Stack<string>();
        pending.Push(folder);
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false };
        while (pending.TryPop(out var current))
        {
            foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos("*", options))
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if ((entry.Attributes & FileAttributes.Directory) != 0) pending.Push(entry.FullName);
                else yield return entry.FullName;
            }
        }
    }

    /// <summary>Whether <paramref name="file"/> starts as a program or library does: "MZ".</summary>
    private static bool IsProgram(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
            Span<byte> start = stackalloc byte[2];
            return stream.ReadAtLeast(start, 2, throwOnEndOfStream: false) == 2 && start[0] == (byte)'M' && start[1] == (byte)'Z';
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    /// <summary>A new, hidden folder beside the app, named so <see cref="CleanUp"/> knows it.</summary>
    private string MakeStagingFolder()
    {
        var folder = Folder!;
        for (var attempt = 0; ; attempt++)
        {
            var path = Path.Combine(folder, StagingPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)));
            try
            {
                if (!Path.Exists(path))
                {
                    var info = Directory.CreateDirectory(path);
                    info.Attributes |= FileAttributes.Hidden;
                    return path;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new UpdateInstallException(UpdateInstallProblem.Failed, $"A folder for the update can't be made beside the app: {ex.Message}", ex);
            }
            if (attempt == 8) throw new UpdateInstallException(UpdateInstallProblem.Failed, "A folder for the update can't be made beside the app: every name tried is taken.");
        }
    }

    /// <summary>Holds the staging folder's lock, made new in it and shared with no one.</summary>
    private static FileStream Lock(string staging)
    {
        try
        {
            return new FileStream(Path.Combine(staging, LockName), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateInstallException(UpdateInstallProblem.Failed, $"The update's folder can't be locked: {ex.Message}", ex);
        }
    }

    /// <summary>Whether the staging folder at <paramref name="path"/> is locked by a run (this one or another) holding a staged update.</summary>
    private static bool IsLocked(string path)
    {
        try
        {
            using var file = new FileStream(Path.Combine(path, LockName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (IOException ex) when (ex.HResult is SharingViolation or LockViolation)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Can't tell: left alone.
            return true;
        }
    }

    /// <summary>Moves the app's folder into <paramref name="staging"/> and the staged one into its place (see <see cref="IStagedUpdate.Install"/>).</summary>
    internal void Swap(string staging, string staged)
    {
        if (Refusal is { } refusal) throw new UpdateInstallException(UpdateInstallProblem.CannotReplace, refusal);
        LeaveAppFolder();
        var aside = Path.Combine(staging, "old");
        if (Move(AppPath, aside) is { } moveAside)
        {
            throw new UpdateInstallException(UpdateInstallProblem.Failed, $"The app's folder couldn't be moved aside: {Explain(moveAside)}", moveAside);
        }
        if (Move(staged, AppPath) is { } moveIn)
        {
            var back = Move(aside, AppPath);
            throw new UpdateInstallException(UpdateInstallProblem.Failed, back is null
                ? $"The app couldn't be replaced: {Explain(moveIn)}"
                : $"The app couldn't be replaced ({Explain(moveIn)}), nor moved back ({Explain(back)}): it is now at {aside}.", moveIn);
        }
        // Explorer reads the folder and the program's icon again.
        Notify(Shell32.SHCNE_UPDATEDIR, AppPath);
        Notify(Shell32.SHCNE_UPDATEITEM, _app.ExecutablePath);
    }

    /// <summary>Moves this process's current folder out of the app's folder, to the folder that is in: a current folder in it can't be moved.</summary>
    internal void LeaveAppFolder()
    {
        var current = Path.TrimEndingDirectorySeparator(Environment.CurrentDirectory);
        if (string.Equals(current, AppPath, StringComparison.OrdinalIgnoreCase)
            || current.StartsWith(AppPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            Environment.CurrentDirectory = Folder!;
        }
    }

    /// <summary>Renames a folder, trying again for a while when it is in use (a virus scanner reading it); the failure, or null.</summary>
    private static Exception? Move(string from, string to)
    {
        var deadline = DateTime.UtcNow + s_renameRetry;
        while (true)
        {
            try
            {
                Directory.Move(from, to);
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var inUse = ex is UnauthorizedAccessException || ex.HResult is SharingViolation or LockViolation;
                if (!inUse || DateTime.UtcNow >= deadline) return ex;
                Thread.Sleep(50);
            }
        }
    }

    private static string Explain(Exception ex) =>
        ex.HResult is SharingViolation or LockViolation || ex is UnauthorizedAccessException
            ? $"another program has it open (a command prompt in it, say). Close it and quit the app again. ({ex.Message})"
            : ex.Message;

    private static unsafe void Notify(int change, string path)
    {
        fixed (char* item = path) Shell32.SHChangeNotify(change, Shell32.SHCNF_PATHW, (nint)item, 0);
    }

    public IUpdateRelaunch RelaunchAfterExit()
    {
        try
        {
            return _relaunch(_app.ExecutablePath, AppPath);
        }
        catch (InvalidOperationException ex)
        {
            throw new UpdateInstallException(UpdateInstallProblem.Failed, ex.Message, ex);
        }
    }

    public void CleanUp()
    {
        if (Folder is not { } folder) return;
        string[] leftovers;
        try
        {
            leftovers = Directory.GetDirectories(folder, StagingPrefix + "*", new EnumerationOptions { AttributesToSkip = 0, MatchCasing = MatchCasing.CaseInsensitive });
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
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || IsLocked(path)) continue;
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

    /// <summary>
    /// Removes a staging folder: links and junctions in it are removed, never followed; read-only files too. What can't
    /// be removed (a program still running from the old version's folder) is left for the next clean-up.
    /// </summary>
    internal static void DeleteQuietly(string path)
    {
        try
        {
            RemoveTree(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Removes <paramref name="path"/> and all in it, deepest first. A folder that is a link or junction is removed as the
    /// link it is (<c>RemoveDirectoryW</c> on it): .NET's recursive delete takes a junction for a volume's mount point,
    /// and though it removes the link, it then fails, so it isn't used.
    /// </summary>
    private static void RemoveTree(string path)
    {
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false };
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
        {
            if ((entry.Attributes & FileAttributes.ReadOnly) != 0) entry.Attributes &= ~FileAttributes.ReadOnly;
            if ((entry.Attributes & FileAttributes.Directory) == 0) entry.Delete();
            else if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) Directory.Delete(entry.FullName, recursive: false);
            else RemoveTree(entry.FullName);
        }
        Directory.Delete(path, recursive: false);
    }
}

/// <summary>An app's folder unpacked and checked beside the app (<see cref="IStagedUpdate"/>).</summary>
internal sealed class WinStagedUpdate : IStagedUpdate
{
    private readonly WinUpdateInstaller _installer;
    private readonly string _staging;
    private readonly object _gate = new();
    private FileStream? _lock;

    internal WinStagedUpdate(WinUpdateInstaller installer, string staging, string bundlePath, string version, FileStream held)
    {
        _installer = installer;
        _staging = staging;
        BundlePath = bundlePath;
        Version = version;
        _lock = held;
    }

    public string BundlePath { get; }

    /// <summary>The version the staged folder's description gives (<see cref="WinAppFolder.Version"/>).</summary>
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
            // Not installed: nothing of it is needed. Installed: the old folder is there, and the running app runs from
            // it until it ends, so it is left for the next run's clean-up.
            if (!IsInstalled) WinUpdateInstaller.DeleteQuietly(_staging);
        }
    }
}
