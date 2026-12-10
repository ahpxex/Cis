namespace Cis.UI;

/// <summary>
/// Told what an app's windows do, for development tools (the automation channel's events): set on the
/// <see cref="Application"/> only while a tool listens, so an app nobody watches does no more work for it.
/// Called on the UI thread; it must not throw, and must not keep the UI thread waiting.
/// </summary>
internal interface IAppWatcher
{
    /// <summary>A window produced a frame.</summary>
    void OnFrame(Window window, in FrameReport report);

    /// <summary>The keyboard moved to another element of <paramref name="window"/>, or to none.</summary>
    void OnFocusChanged(Window window);

    /// <summary>A window opened or closed.</summary>
    void OnWindowsChanged();

    /// <summary>Hot reload rebuilt the app's windows.</summary>
    void OnReloaded(ReloadReport report);
}

/// <summary>
/// How a frame went, for a watcher: its number in its window, the time it is for, when each part of producing it
/// began (<see cref="System.Diagnostics.Stopwatch"/> timestamps: what ran before layout (animations and per-frame
/// handlers), layout with what needed it, composition), when it ended, the area it redrew, and the window's
/// listing version (<see cref="Window.ListingVersion"/>: it changes when elements join or leave the window, or what
/// names or shows them changes).
/// </summary>
internal readonly record struct FrameReport(long Frame, TimeSpan TargetTime, long Start, long LayoutStart, long ComposeStart, long End, Rect? Damage, int ListingVersion);
