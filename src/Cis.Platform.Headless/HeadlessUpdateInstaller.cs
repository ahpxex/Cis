using System.Security.Cryptography;

namespace Cis.Platform.Headless;

/// <summary>
/// The app's updater (<see cref="IPlatform.Updates"/>), in memory: nothing is unpacked, swapped or started. It checks
/// what it is given as the macOS one does, in the same order, and records it: each archive staged
/// (<see cref="StageRequests"/>), the update installed (<see cref="Installed"/>), each relaunch arranged
/// (<see cref="Relaunches"/>) and each clean-up (<see cref="CleanUps"/>). The test plays the rest: the app's place
/// that can't be changed (<see cref="Refusal"/>), the version the next bundle says it is (<see cref="BundleVersion"/>),
/// and refusals (<see cref="RefuseNextStage"/>, <see cref="FailInstall"/>).
/// </summary>
/// <remarks>
/// As a Cis app bundle is published, the app is signed ad hoc unless the options say otherwise
/// (<see cref="HeadlessOptions.UpdatesSignedAdHoc"/>): an update is then staged only when the app allows that
/// (<see cref="UpdateInstallOptions.AllowAdHocSigned"/>) and names the archive by its SHA-256
/// (<see cref="UpdateInstallOptions.ArchiveSha256"/>), which is checked against the file. The task
/// <see cref="StageAsync"/> returns is complete when it returns.
/// </remarks>
public sealed class HeadlessUpdateInstaller : IUpdateInstaller
{
    private readonly Lock _lock = new();
    private readonly List<HeadlessStageRequest> _stageRequests = new();
    private readonly List<HeadlessStagedUpdate> _staged = new();
    private readonly List<HeadlessRelaunch> _relaunches = new();
    private UpdateInstallException? _nextStageRefusal;
    private UpdateInstallException? _installFailure;
    private HeadlessStagedUpdate? _installed;
    private string? _refusal;
    private string? _bundleVersion;
    private int _cleanUps;

    internal HeadlessUpdateInstaller(HeadlessOptions options)
    {
        AppPath = options.UpdateAppPath;
        IsSignedAdHoc = options.UpdatesSignedAdHoc;
    }

    /// <inheritdoc/>
    public string AppPath { get; }

    /// <summary>Whether the app is signed ad hoc (<see cref="HeadlessOptions.UpdatesSignedAdHoc"/>).</summary>
    public bool IsSignedAdHoc { get; }

    /// <summary>Why the app can't be replaced where it is, as the test says: null (the default) when it can.</summary>
    public string? Refusal
    {
        get
        {
            lock (_lock) return _refusal;
        }
        set
        {
            lock (_lock) _refusal = value;
        }
    }

    /// <summary>
    /// The version the bundle in the next archive staged says it is (<see cref="IStagedUpdate.Version"/>, its
    /// <c>CFBundleShortVersionString</c> on macOS); null (the default) for a bundle that says none.
    /// </summary>
    public string? BundleVersion
    {
        get
        {
            lock (_lock) return _bundleVersion;
        }
        set
        {
            lock (_lock) _bundleVersion = value;
        }
    }

    /// <summary>Each call of <see cref="StageAsync"/> whose arguments were valid, in order: those refused too.</summary>
    public IReadOnlyList<HeadlessStageRequest> StageRequests
    {
        get
        {
            lock (_lock) return [.. _stageRequests];
        }
    }

    /// <summary>Each update staged, in order.</summary>
    public IReadOnlyList<HeadlessStagedUpdate> Staged
    {
        get
        {
            lock (_lock) return [.. _staged];
        }
    }

    /// <summary>The update installed in the app's place; null while none is.</summary>
    public HeadlessStagedUpdate? Installed
    {
        get
        {
            lock (_lock) return _installed;
        }
    }

    /// <summary>Each relaunch arranged (<see cref="RelaunchAfterExit"/>), in order.</summary>
    public IReadOnlyList<HeadlessRelaunch> Relaunches
    {
        get
        {
            lock (_lock) return [.. _relaunches];
        }
    }

    /// <summary>How many times the app cleaned up what earlier updates left (<see cref="CleanUp"/>).</summary>
    public int CleanUps
    {
        get
        {
            lock (_lock) return _cleanUps;
        }
    }

    /// <summary>Has the next <see cref="StageAsync"/> that gets as far as unpacking refuse with <paramref name="problem"/>.</summary>
    public void RefuseNextStage(UpdateInstallProblem problem, string message)
    {
        ArgumentException.ThrowIfNullOrEmpty(message);
        lock (_lock) _nextStageRefusal = new UpdateInstallException(problem, message);
    }

    /// <summary>Has <see cref="IStagedUpdate.Install"/> fail with <paramref name="problem"/> from now on.</summary>
    public void FailInstall(UpdateInstallProblem problem, string message)
    {
        ArgumentException.ThrowIfNullOrEmpty(message);
        lock (_lock) _installFailure = new UpdateInstallException(problem, message);
    }

    /// <inheritdoc/>
    public Task<IStagedUpdate> StageAsync(string archivePath, UpdateInstallOptions? options = null, CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(archivePath);
        options ??= new UpdateInstallOptions();
        if (!options.ArchiveSha256.IsEmpty && options.ArchiveSha256.Length != SHA256.HashSizeInBytes)
        {
            throw new ArgumentException("A SHA-256 is 32 bytes.", nameof(options));
        }
        if (cancellation.IsCancellationRequested) return Task.FromCanceled<IStagedUpdate>(cancellation);
        try
        {
            return Task.FromResult<IStagedUpdate>(Stage(archivePath, options));
        }
        catch (UpdateInstallException ex)
        {
            return Task.FromException<IStagedUpdate>(ex);
        }
    }

    private HeadlessStagedUpdate Stage(string archivePath, UpdateInstallOptions options)
    {
        lock (_lock)
        {
            _stageRequests.Add(new HeadlessStageRequest(archivePath, options.AllowAdHocSigned, options.ArchiveSha256.ToArray()));
            if (_refusal is { } refusal) throw new UpdateInstallException(UpdateInstallProblem.CannotReplace, refusal);
            if (IsSignedAdHoc && !options.AllowAdHocSigned)
            {
                throw new UpdateInstallException(UpdateInstallProblem.SignatureMismatch,
                    "The running app is signed ad hoc, with no identity an update could be checked against; the app doesn't allow updating it so.");
            }
            if (IsSignedAdHoc && options.ArchiveSha256.IsEmpty)
            {
                throw new UpdateInstallException(UpdateInstallProblem.SignatureMismatch,
                    "The running app is signed ad hoc, so its update is installed only as the archive its signed feed names (UpdateInstallOptions.ArchiveSha256).");
            }
            byte[] hash;
            try
            {
                using var archive = File.OpenRead(archivePath);
                hash = SHA256.HashData(archive);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new UpdateInstallException(UpdateInstallProblem.Failed, $"The update's archive can't be read: {ex.Message}", ex);
            }
            if (!options.ArchiveSha256.IsEmpty && !hash.AsSpan().SequenceEqual(options.ArchiveSha256.Span))
            {
                throw new UpdateInstallException(UpdateInstallProblem.InvalidArchive, "The update's archive isn't the one its feed names: its SHA-256 differs.");
            }
            if (_nextStageRefusal is { } next)
            {
                _nextStageRefusal = null;
                throw next;
            }
            var name = System.IO.Path.GetFileName(AppPath);
            var bundle = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(AppPath) ?? "/", $".{name}.cis-update-headless{_staged.Count}", "new", name);
            var staged = new HeadlessStagedUpdate(this, bundle, _bundleVersion, hash);
            _staged.Add(staged);
            return staged;
        }
    }

    internal void Install(HeadlessStagedUpdate staged)
    {
        lock (_lock)
        {
            if (_refusal is { } refusal) throw new UpdateInstallException(UpdateInstallProblem.CannotReplace, refusal);
            if (_installFailure is { } failure) throw failure;
            _installed = staged;
        }
    }

    /// <inheritdoc/>
    public IUpdateRelaunch RelaunchAfterExit()
    {
        var relaunch = new HeadlessRelaunch(AppPath);
        lock (_lock) _relaunches.Add(relaunch);
        return relaunch;
    }

    /// <inheritdoc/>
    public void CleanUp()
    {
        lock (_lock) _cleanUps++;
    }
}

/// <summary>A call of <see cref="HeadlessUpdateInstaller.StageAsync"/>: the archive, and the options it came with.</summary>
public sealed record HeadlessStageRequest(string ArchivePath, bool AllowAdHocSigned, byte[] ArchiveSha256);

/// <summary>An update staged by <see cref="HeadlessUpdateInstaller"/>: in memory, installed by being recorded.</summary>
public sealed class HeadlessStagedUpdate : IStagedUpdate
{
    private readonly HeadlessUpdateInstaller _installer;
    private readonly Lock _lock = new();
    private bool _installed;
    private bool _disposed;

    internal HeadlessStagedUpdate(HeadlessUpdateInstaller installer, string bundlePath, string? version, byte[] archiveSha256)
    {
        _installer = installer;
        BundlePath = bundlePath;
        Version = version;
        ArchiveSha256 = archiveSha256;
    }

    /// <inheritdoc/>
    public string BundlePath { get; }

    /// <inheritdoc/>
    public string? Version { get; }

    /// <summary>The SHA-256 of the archive it was unpacked from.</summary>
    public byte[] ArchiveSha256 { get; }

    /// <inheritdoc/>
    public bool IsInstalled
    {
        get
        {
            lock (_lock) return _installed;
        }
    }

    /// <summary>Whether it was let go of (<see cref="Dispose"/>): removed, if it wasn't installed.</summary>
    public bool IsDisposed
    {
        get
        {
            lock (_lock) return _disposed;
        }
    }

    /// <inheritdoc/>
    public void Install()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_installed) return;
            _installer.Install(this);
            _installed = true;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_lock) _disposed = true;
    }
}

/// <summary>A relaunch arranged by <see cref="HeadlessUpdateInstaller.RelaunchAfterExit"/>: recorded, never started.</summary>
public sealed class HeadlessRelaunch : IUpdateRelaunch
{
    private volatile bool _cancelled;

    internal HeadlessRelaunch(string appPath) => AppPath = appPath;

    /// <summary>The app it would open once the process ended.</summary>
    public string AppPath { get; }

    /// <summary>Whether the app cancelled it.</summary>
    public bool IsCancelled => _cancelled;

    /// <inheritdoc/>
    public void Cancel() => _cancelled = true;
}
