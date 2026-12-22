namespace Cis.Graphics;

/// <summary>
/// The memory one of a renderer's caches holds, and the most it may hold: in the managed heap, and on the GPU device
/// (the memory <c>ViewStatistics.GpuMemory</c> counts).
/// </summary>
/// <param name="Managed">Bytes of the managed heap the cache holds: pixels it keeps in arrays.</param>
/// <param name="ManagedLimit">The most managed bytes the cache holds, however long it runs.</param>
/// <param name="Gpu">Bytes on the GPU device the cache holds: textures, and buffers the device counts as its own.</param>
/// <param name="GpuLimit">The most GPU bytes the cache holds, however long it runs.</param>
public readonly record struct CacheMemory(long Managed, long ManagedLimit, long Gpu, long GpuLimit)
{
    /// <summary>Whether the cache holds no more than its limits.</summary>
    public bool IsWithinLimits => Managed <= ManagedLimit && Gpu <= GpuLimit;

    /// <summary>What two caches of a kind (two renderers') hold together, and may hold together.</summary>
    public static CacheMemory operator +(CacheMemory a, CacheMemory b) =>
        new(a.Managed + b.Managed, a.ManagedLimit + b.ManagedLimit, a.Gpu + b.Gpu, a.GpuLimit + b.GpuLimit);

    /// <summary>What two caches of a kind hold together, and may hold together (the named form of <c>+</c>).</summary>
    public static CacheMemory Add(CacheMemory a, CacheMemory b) => a + b;
}

/// <summary>
/// What a renderer's caches hold: what it keeps from frame to frame so as not to make it again, each within a limit
/// of its own, and grows only until full. A renderer that has none of a kind reports it empty, with limits of 0.
/// </summary>
/// <remarks>
/// <para>
/// A cache fills as frames ask it for something new, which can happen late in a long run (a page of the mask atlas is
/// a megabyte that comes at once, when the pages before it are full), so memory measured over a run grows by what the
/// caches took meanwhile, up to their limits, though nothing leaks. Taking these bytes from the measured memory leaves
/// what a leak grows, without the caches' steps; checking each cache within its limits covers them.
/// </para>
/// <para>
/// Only memory that a limit bounds is counted. A renderer also keeps memory that grows to the largest frame it has
/// drawn and is given back once no frame uses it (the frame's texture, layers, scratch and upload buffers): that is
/// not counted here, so a measure of memory without the caches still sees it, and sees it grow if it ever leaked.
/// </para>
/// </remarks>
/// <param name="Masks">Coverage masks of glyphs and paths, in the pages of a mask atlas (and GPU textures mirroring them).</param>
/// <param name="ColorGlyphs">Color glyphs (emoji), in the pages of a color atlas (and GPU textures mirroring them).</param>
/// <param name="LargeMasks">Masks of paths too large for an atlas page, each in an array or texture of its own.</param>
/// <param name="Shadows">Blurred shadow masks (the CPU renderer's; a GPU renderer blurs in its shader).</param>
/// <param name="Bitmaps">Textures of the bitmaps drawn (a GPU renderer's; the CPU renderer reads bitmaps where they are).</param>
/// <param name="Video">Textures of the video surfaces drawn, with their upload buffers where the device counts them.</param>
public readonly record struct RendererCaches(
    CacheMemory Masks, CacheMemory ColorGlyphs, CacheMemory LargeMasks, CacheMemory Shadows, CacheMemory Bitmaps, CacheMemory Video)
{
    /// <summary>Bytes of the managed heap every cache holds.</summary>
    public long Managed => Masks.Managed + ColorGlyphs.Managed + LargeMasks.Managed + Shadows.Managed + Bitmaps.Managed + Video.Managed;

    /// <summary>Bytes on the GPU device every cache holds.</summary>
    public long Gpu => Masks.Gpu + ColorGlyphs.Gpu + LargeMasks.Gpu + Shadows.Gpu + Bitmaps.Gpu + Video.Gpu;

    /// <summary>Whether every cache holds no more than its limits.</summary>
    public bool IsWithinLimits =>
        Masks.IsWithinLimits && ColorGlyphs.IsWithinLimits && LargeMasks.IsWithinLimits &&
        Shadows.IsWithinLimits && Bitmaps.IsWithinLimits && Video.IsWithinLimits;

    /// <summary>What two renderers' caches hold together, kind by kind (a view drawn by more than one renderer).</summary>
    public static RendererCaches operator +(RendererCaches a, RendererCaches b) =>
        new(a.Masks + b.Masks, a.ColorGlyphs + b.ColorGlyphs, a.LargeMasks + b.LargeMasks, a.Shadows + b.Shadows, a.Bitmaps + b.Bitmaps, a.Video + b.Video);

    /// <summary>What two renderers' caches hold together, kind by kind (the named form of <c>+</c>).</summary>
    public static RendererCaches Add(RendererCaches a, RendererCaches b) => a + b;
}
