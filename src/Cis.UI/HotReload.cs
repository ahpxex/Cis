using System.Reflection.Metadata;

[assembly: MetadataUpdateHandler(typeof(Cis.UI.HotReload))]

namespace Cis.UI;

/// <summary>
/// Hot reload: when <c>dotnet watch</c> applies a change of code to a running app, the runtime calls
/// <see cref="UpdateApplication"/>, and each app launched in the process builds its windows' content again on its own
/// UI thread (<see cref="Application.Reload"/>).
/// </summary>
/// <remarks>
/// Only a runtime that takes metadata updates (<see cref="MetadataUpdater.IsSupported"/>: a Debug build run by
/// <c>dotnet watch</c>; see the Cis package's <c>Cis.targets</c>) lists apps here; anywhere else, NativeAOT included,
/// none is listed and nothing here runs.
/// </remarks>
internal static class HotReload
{
    private static readonly HotReloadApps s_apps = new();

    /// <summary>From <see cref="Application.OnLaunched"/>: lists the app, if code can change under it.</summary>
    public static void Register(Application app)
    {
        if (MetadataUpdater.IsSupported) s_apps.Add(app);
    }

    /// <summary>Called by the runtime, on a thread of its own, once it applied a change to <paramref name="updatedTypes"/> (null: unknown).</summary>
    public static void UpdateApplication(Type[]? updatedTypes) => s_apps.Reload(updatedTypes);
}

/// <summary>
/// The apps hot reload rebuilds: held weakly, so an app that ended isn't kept alive by being listed, and each told on
/// its own dispatcher, so it rebuilds on its UI thread and apps in one process (tests) don't touch each other's windows.
/// </summary>
internal sealed class HotReloadApps
{
    private readonly Lock _lock = new();
    private readonly List<WeakReference<Application>> _apps = new();

    public void Add(Application app)
    {
        lock (_lock)
        {
            Sweep();
            // An app run again (Run returns, and may be called again) is listed once.
            foreach (var reference in _apps)
            {
                if (reference.TryGetTarget(out var listed) && listed == app) return;
            }
            _apps.Add(new WeakReference<Application>(app));
        }
    }

    /// <summary>The apps still alive, after letting go of those that aren't.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                Sweep();
                return _apps.Count;
            }
        }
    }

    /// <summary>Posts a rebuild to each listed app whose UI thread still runs. On any thread.</summary>
    public void Reload(Type[]? updatedTypes)
    {
        List<Application> apps;
        lock (_lock)
        {
            Sweep();
            apps = new List<Application>(_apps.Count);
            foreach (var reference in _apps)
            {
                if (reference.TryGetTarget(out var app)) apps.Add(app);
            }
        }
        IReadOnlyList<Type> types = updatedTypes ?? [];
        foreach (var app in apps)
        {
            if (app.LaunchedDispatcher is not { HasShutDown: false } dispatcher) continue;
            dispatcher.Post(() => app.Reload(types));
        }
    }

    private void Sweep() => _apps.RemoveAll(static reference => !reference.TryGetTarget(out _));
}
