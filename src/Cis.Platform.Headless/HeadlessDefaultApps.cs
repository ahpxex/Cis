using Cis.Graphics;

namespace Cis.Platform.Headless;

/// <summary>
/// Which apps files and links open with (<see cref="IPlatform.DefaultApps"/>), kept in memory: none until the test sets
/// them (<see cref="Set"/>) or the app makes itself one, which the test answers as the user (<see cref="Answer"/>).
/// </summary>
public sealed class HeadlessDefaultApps : IDefaultApps
{
    private readonly HeadlessPlatform _platform;
    private readonly Dictionary<DefaultAppTarget, InstalledApp> _apps = [];
    private readonly List<DefaultAppTarget> _asked = [];

    internal HeadlessDefaultApps(HeadlessPlatform platform) => _platform = platform;

    /// <inheritdoc/>
    /// <remarks><see cref="HeadlessOptions.FindsDefaultApps"/>.</remarks>
    public bool CanFind => _platform.Options.FindsDefaultApps;

    /// <summary>What comes of the app asking to be the default for what isn't its own yet: made unless set.</summary>
    public DefaultAppChange Answer { get; set; }

    /// <summary>What the app asked to be the default for, in order.</summary>
    public IReadOnlyList<DefaultAppTarget> Asked => _asked;

    /// <summary>This app, as the platform tells of it.</summary>
    public static InstalledApp ThisApp { get; } = new("Headless App", null, "headless.app", IsThisApp: true);

    /// <summary>Has <paramref name="app"/> open <paramref name="target"/>'s links or files from now on, as the user choosing it does; null for none.</summary>
    public void Set(DefaultAppTarget target, InstalledApp? app)
    {
        if (app is null) _ = _apps.Remove(target);
        else _apps[target] = app;
    }

    /// <inheritdoc/>
    public Task<InstalledApp?> FindForFileAsync(string path)
    {
        IFileImages.Check(path, 1);
        var extension = System.IO.Path.GetExtension(path);
        return Find(File.Exists(path) && extension.Length > 1 ? DefaultAppTarget.Extension(extension) : null);
    }

    /// <inheritdoc/>
    public Task<InstalledApp?> FindAsync(DefaultAppTarget target) => Find(target);

    private Task<InstalledApp?> Find(DefaultAppTarget? target)
    {
        _platform.Dispatcher.VerifyAccess();
        return _platform.Dispatcher.Complete(Task.FromResult(CanFind && target is { } wanted ? _apps.GetValueOrDefault(wanted) : null));
    }

    /// <inheritdoc/>
    public Task<Bitmap?> GetIconAsync(InstalledApp app, int pixels)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Path is null ? Task.FromResult<Bitmap?>(null) : _platform.FileImages.GetIconAsync(app.Path, pixels);
    }

    /// <inheritdoc/>
    /// <remarks>The app's own are <see cref="HeadlessOptions.DeclaredTargets"/>; the answer is <see cref="Answer"/>.</remarks>
    public Task<DefaultAppChange> MakeDefaultAsync(DefaultAppTarget target)
    {
        _platform.Dispatcher.VerifyAccess();
        if (!_platform.Options.DeclaredTargets.Contains(target)) return Task.FromException<DefaultAppChange>(new InvalidOperationException($"The app doesn't declare that it opens {target}."));
        _asked.Add(target);
        var change = _apps.GetValueOrDefault(target) is { IsThisApp: true } ? DefaultAppChange.Made : Answer;
        if (change == DefaultAppChange.Made) _apps[target] = ThisApp;
        return _platform.Dispatcher.Complete(Task.FromResult(change));
    }
}
