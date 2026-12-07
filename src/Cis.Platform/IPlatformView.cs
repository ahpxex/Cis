using Cis.Graphics;

namespace Cis.Platform;

/// <summary>The geometry of a view, in logical units.</summary>
/// <param name="Scale">Device pixels per logical unit.</param>
/// <param name="SafeArea">
/// Insets from each edge where content may be hidden or unusable: display cutouts, rounded corners, system bars, a
/// title bar drawn over the content. Lay out interactive content inside them.
/// </param>
/// <param name="Keyboard">Insets covered by an on-screen keyboard (usually only the bottom); zero when none is shown.</param>
public readonly record struct ViewMetrics(Size Size, float Scale, Thickness SafeArea, Thickness Keyboard);

/// <summary>Timing of the frame being produced, for animations.</summary>
/// <param name="TargetTime">When the frame is expected to reach the display, on the same clock as input timestamps.</param>
/// <param name="RefreshInterval">The display's current refresh interval.</param>
public readonly record struct FrameTiming(TimeSpan TargetTime, TimeSpan RefreshInterval);

/// <summary>A surface the platform shows and renders into: a window on desktop, the app's screen on mobile.</summary>
/// <remarks>Members must be called on the UI thread.</remarks>
public interface IPlatformView : IDisposable
{
    ViewMetrics Metrics { get; }

    /// <summary>
    /// Asks for <see cref="IViewHandler.OnFrame"/> at the next display refresh. Requests coalesce; frames are only
    /// produced when requested, so an idle UI costs nothing.
    /// </summary>
    void RequestFrame();
}

/// <summary>Receives a view's events. Implemented by the UI layer; every call arrives on the UI thread.</summary>
public interface IViewHandler
{
    /// <summary>The view's size, scale or insets changed. A frame is requested automatically.</summary>
    void OnMetricsChanged(in ViewMetrics metrics);

    void OnPointer(in PointerEvent e);

    /// <summary>
    /// Produces a frame: fill <paramref name="target"/> (e.g. with <see cref="DrawingContext.FinishScene"/>) and
    /// return the region, in logical units, that changed since the previous frame this handler produced, or null if
    /// everything may have changed.
    /// </summary>
    /// <remarks>
    /// The platform renders the scene on its render thread after this returns. It owns the scenes and never passes
    /// one that is still being rendered, so the handler may fill <paramref name="target"/> freely and must not keep it.
    /// If the platform drops a produced scene without handing it to the renderer (e.g. a newer one replaced it), it
    /// merges that scene's damage into the next one it renders.
    /// </remarks>
    Rect? OnFrame(Scene target, in FrameTiming timing);

    /// <summary>The user asked to close the view (desktop). Return false to keep it open.</summary>
    bool OnCloseRequested();

    /// <summary>The view is gone; no further calls follow.</summary>
    void OnClosed();
}
