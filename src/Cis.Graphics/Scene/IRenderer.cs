namespace Cis.Graphics;

/// <summary>The outcome of <see cref="IRenderer.Render"/>.</summary>
public enum RenderResult
{
    /// <summary>The scene was drawn and handed to the display (or the offscreen target).</summary>
    Presented,

    /// <summary>
    /// The scene did not reach the display this time, e.g. no drawable was available or the target is hidden. The
    /// renderer stays usable and accounts for the frame itself; the caller should render again at a later refresh
    /// (a scene with nothing damaged is enough) so the display catches up.
    /// </summary>
    Skipped,

    /// <summary>
    /// The GPU device was lost (driver reset or update, GPU removed). The renderer is unusable: dispose it and create
    /// a new one, falling back to the CPU renderer if no GPU renderer can be created.
    /// </summary>
    DeviceLost,
}

/// <summary>Draws scenes onto one render target (a window surface or an offscreen image).</summary>
/// <remarks>
/// <para>
/// Threading: Cis renders on a dedicated render thread, so the UI thread can lay out and record the next frame
/// while the current one is drawn. A renderer instance is confined to the thread that calls it and never touches
/// UI state (signals, elements); everything it reads from a <see cref="Scene"/> is immutable. A renderer does not
/// keep the scene after <see cref="Render"/> returns.
/// </para>
/// <para>
/// Resources: renderers cache what they upload (glyph and path masks, bitmaps) keyed by the identity of immutable
/// objects, and keep those caches within a memory budget, evicting least recently used entries. They never key a
/// cache by a <see cref="DisplayList"/> or a <see cref="GlyphRun"/>, and keep nothing a scene references after
/// rendering it: producers reuse those objects with other contents once the scenes holding them are rendered (see
/// <see cref="Recycler"/>). A <see cref="VideoFrame"/> is such an object too: a renderer keeps one texture per
/// <see cref="VideoSurface"/> (by its id), uploads the frame into it when the frame's sequence is newer than the one it
/// holds, and updates it in place, so a playing video costs no new texture per picture.
/// </para>
/// <para>
/// Bounds: the bounds recorded in display lists, opacity groups and damage are geometric. Anti-aliasing puts ink up
/// to one device pixel outside them, so before sizing an offscreen layer or limiting drawing to damage, a renderer
/// snaps the region outward to whole device pixels and pads it by one pixel.
/// </para>
/// <para>
/// Failures: conditions of the GPU or the display are reported through <see cref="RenderResult"/>, never as
/// exceptions. An exception from <see cref="Render"/> means a bug; the renderer must then be disposed.
/// </para>
/// </remarks>
public interface IRenderer : IDisposable
{
    /// <summary>
    /// Renders <paramref name="scene"/>. <paramref name="size"/> is the target size in logical units and
    /// <paramref name="scale"/> the number of device pixels per logical unit.
    /// </summary>
    /// <param name="damage">
    /// The region, in logical units, that may differ from the previous scene given to this renderer; null when
    /// unknown or when everything changed. It is a hint: a renderer may always redraw more. A renderer that redraws
    /// only the damage must itself account for frames it did not present (add their damage to the next frame) and
    /// redraw everything after a change of size, scale or device.
    /// </param>
    RenderResult Render(Scene scene, Size size, float scale, Rect? damage);

    /// <summary>
    /// What the renderer's caches hold as of the latest <see cref="Render"/>, and the most each may hold: for long runs
    /// that check memory stays bounded, which take these bytes from the memory they measure (see
    /// <see cref="RendererCaches"/>). Read on the renderer's thread, as every member; reading it allocates nothing.
    /// </summary>
    RendererCaches Caches { get; }
}
