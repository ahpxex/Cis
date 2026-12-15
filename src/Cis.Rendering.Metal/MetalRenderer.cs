using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Interop.ObjC;

namespace Cis.Rendering.Metal;

/// <summary>
/// Where a renderer that draws for a display puts finished frames: a window's <c>CAMetalLayer</c>, or a stand-in in
/// tests. Called on the renderer's thread, in the order <see cref="TryAcquire"/>, <see cref="Present"/> (before the
/// frame's command buffer is committed), <see cref="Committed"/> (after).
/// </summary>
internal interface IMetalPresenter
{
    /// <summary>The renderer draws with <paramref name="device"/>; acquired textures must belong to it.</summary>
    void Attach(nint device);

    /// <summary>
    /// Acquires the texture to put the next frame in, <paramref name="width"/> x <paramref name="height"/> BGRA8 pixels.
    /// The renderer asks as late as it can, once the frame is recorded, so a display buffer is held only while the
    /// frame is encoded and drawn. False when none is available now (the window is hidden, or the display is not
    /// ready): the frame is drawn but not shown.
    /// </summary>
    bool TryAcquire(int width, int height, out nint texture);

    /// <summary>Schedules the acquired texture to be shown once <paramref name="commandBuffer"/> completes.</summary>
    void Present(nint commandBuffer);

    /// <summary>
    /// <paramref name="commandBuffer"/>, which draws into the acquired texture, was committed. The texture is no longer
    /// used by the renderer.
    /// </summary>
    void Committed(nint commandBuffer);
}

/// <summary>
/// Renders scenes with Metal, into an offscreen image (<see cref="TryCreate()"/>, read back with
/// <see cref="TryReadPixels"/>) or for a display.
/// </summary>
/// <remarks>
/// The scene is recorded, batched and cached by the renderer core shared with the other GPU backends
/// (<see cref="GpuRenderer"/>); this class gives it a <see cref="MetalBackend"/> on the system's Metal device, whose
/// compiled pipelines every renderer on the device shares (<see cref="MetalContext"/>). The image matches the CPU
/// reference renderer within anti-aliasing differences along edges; a partial redraw is identical to a full one.
/// </remarks>
public sealed class MetalRenderer : IRenderer
{
    private readonly GpuRenderer _core;
    private readonly MetalBackend _backend;
    private bool _disposed;

    private MetalRenderer(MetalBackend backend, MaskAtlas atlas, MaskAtlas? colorAtlas, bool validate)
    {
        _backend = backend;
        _core = new GpuRenderer(validate ? new ValidatingGpuBackend(backend) : backend, atlas, colorAtlas);
    }

    /// <summary>Whether this machine has a Metal device.</summary>
    public static bool IsSupported => MetalContext.IsSupported;

    /// <summary>Creates a renderer that draws offscreen, or returns null when there is no Metal device.</summary>
    public static MetalRenderer? TryCreate() => TryCreate(null, new MaskAtlas());

    /// <summary>
    /// Creates a renderer whose glyph and path masks live in <paramref name="atlas"/>, and its color glyphs in
    /// <paramref name="colorAtlas"/> (an RGBA atlas of two 1024-pixel pages by default). Tests ask it to
    /// <paramref name="validate"/> that the core keeps the backend's contract (<see cref="ValidatingGpuBackend"/>).
    /// </summary>
    internal static MetalRenderer? TryCreate(IMetalPresenter? presenter, MaskAtlas atlas, MaskAtlas? colorAtlas = null, bool validate = false)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        var context = MetalContext.Acquire();
        return context is null ? null : new MetalRenderer(new MetalBackend(context, presenter), atlas, colorAtlas, validate);
    }

    /// <summary>Width of the rendered image in device pixels.</summary>
    public int PixelWidth => _core.PixelWidth;

    /// <summary>Height of the rendered image in device pixels.</summary>
    public int PixelHeight => _core.PixelHeight;

    /// <summary>The Metal device, for tests that check its memory.</summary>
    internal nint Device => _backend.Device;

    /// <summary>
    /// Bytes allocated on the device (<c>currentAllocatedSize</c>), by every renderer sharing it: for statistics that
    /// show memory stays bounded over long runs.
    /// </summary>
    internal long DeviceAllocatedSize => _backend.AllocatedBytes;

    /// <summary>The number of device pixels that <paramref name="logical"/> units span at <paramref name="scale"/>.</summary>
    public static int ToPixels(float logical, float scale) => GpuRenderer.ToPixels(logical, scale);

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Objects Metal hands back autoreleased while a frame is encoded are let go when the frame is.
        using var pool = AutoreleasePool.Push();
        return _core.Render(scene, size, scale, damage);
    }

    /// <summary>
    /// Copies the last rendered frame into <paramref name="destination"/> as premultiplied BGRA8, rows of
    /// <see cref="PixelWidth"/> * 4 bytes, waiting for the GPU to finish it.
    /// </summary>
    /// <returns>False when there is no frame or the device was lost.</returns>
    public bool TryReadPixels(Span<byte> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _core.TryReadPixels(destination);
    }

    /// <summary>Makes the renderer behave as if the GPU reported a lost device, for tests of the recovery path.</summary>
    internal void SimulateDeviceLoss() => _core.SimulateDeviceLoss();

    public void Dispose()
    {
        _disposed = true;
        _core.Dispose();
    }

    // ---- for tests and statistics ------------------------------------------------------------------------

    /// <inheritdoc cref="GpuRenderer.GpuTimeSpent"/>
    internal GpuTime GpuTimeSpent => _core.GpuTimeSpent;

    /// <inheritdoc cref="GpuRenderer.FinishFrames"/>
    internal bool FinishFrames() => _core.FinishFrames();

    /// <inheritdoc cref="GpuRenderer.LastFrameWork"/>
    internal FrameWork LastFrameWork => _core.LastFrameWork;

    /// <inheritdoc cref="GpuRenderer.SkipsCoveredShadowInterior"/>
    internal bool SkipsCoveredShadowInterior
    {
        get => _core.SkipsCoveredShadowInterior;
        set => _core.SkipsCoveredShadowInterior = value;
    }

    /// <inheritdoc cref="MetalBackend.UploadBufferCapacity"/>
    internal long UploadBufferCapacity => _backend.UploadBufferCapacity;

    /// <inheritdoc cref="GpuRenderer.StagingCapacity"/>
    internal int StagingCapacity => _core.StagingCapacity;

    /// <inheritdoc cref="GpuRenderer.TrimFrames"/>
    internal const int TrimFrames = GpuRenderer.TrimFrames;

    /// <inheritdoc cref="GpuRenderer.VideoIdleFrames"/>
    internal const int VideoIdleFrames = GpuRenderer.VideoIdleFrames;

    /// <inheritdoc cref="GpuRenderer.VideoTextureCount"/>
    internal int VideoTextureCount => _core.VideoTextureCount;

    /// <inheritdoc cref="GpuRenderer.LayerPageCount"/>
    internal int LayerPageCount => _core.LayerPageCount;

    /// <inheritdoc cref="GpuRenderer.LayerPagesCreated"/>
    internal int LayerPagesCreated => _core.LayerPagesCreated;

    /// <inheritdoc cref="GpuRenderer.BitmapTexturesMade"/>
    internal int BitmapTexturesMade => _core.BitmapTexturesMade;

    /// <inheritdoc cref="GpuRenderer.BitmapRewrites"/>
    internal int BitmapRewrites => _core.BitmapRewrites;

    /// <inheritdoc cref="GpuRenderer.CachedBitmaps"/>
    internal (int Count, long Bytes) CachedBitmaps => _core.CachedBitmaps;
}
