using Cis.Graphics;

namespace Cis.Platform;

/// <summary>
/// A renderer bound to a window, as a backend's <see cref="RenderLoop"/> drives it. Confined to the render thread,
/// except <see cref="ShowScheduled"/> and <see cref="WaitUntilScheduled"/>. The render thread sets up nothing of the
/// system's for it: a surface that needs something around its calls (an autorelease pool on Apple platforms) does it
/// in each.
/// </summary>
internal interface IRenderSurface : IDisposable
{
    /// <summary>The renderer's name, reported in <see cref="ViewStatistics.Renderer"/>.</summary>
    string Name { get; }

    /// <summary>Bytes allocated on the surface's GPU device, by every user of it; 0 without a GPU.</summary>
    long GpuMemory { get; }

    /// <summary>What the renderer's caches hold (<see cref="IRenderer.Caches"/>), reported in <see cref="ViewStatistics.Caches"/>.</summary>
    RendererCaches Caches { get; }

    /// <summary>
    /// Renders a frame. A synchronous frame is not shown by the render thread: the UI thread shows it with
    /// <see cref="ShowScheduled"/>, together with the change to the window that asked for it (on macOS, inside the
    /// Core Animation transaction that resizes it).
    /// </summary>
    RenderResult Render(Scene scene, Size size, float scale, Rect? damage, bool synchronous);

    /// <summary>Shows the last synchronous frame, if not shown yet. Called on the UI thread while the render thread is idle.</summary>
    void ShowScheduled();

    /// <summary>
    /// Waits until the last frame is scheduled for the display. Called on the UI thread while the render thread is
    /// idle, before it changes how frames are presented.
    /// </summary>
    void WaitUntilScheduled();

    /// <summary>A copy of the frame drawn last, drawn at <paramref name="scale"/>; null when there is none (nothing drawn yet, or the device was lost).</summary>
    CapturedFrame? Capture(float scale);
}
