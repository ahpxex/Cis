using Cis.Graphics;
using Cis.Graphics.Rasterization;

namespace Cis.Rendering.D3D11;

/// <summary>
/// Renders scenes with Direct3D 11, into an offscreen image (<see cref="TryCreate()"/>, read back with
/// <see cref="TryReadPixels"/>) or for a display (a window's swap chain, <see cref="SwapChainPresenter"/>).
/// </summary>
/// <remarks>
/// The scene is recorded, batched and cached by the renderer core shared with the other GPU backends
/// (<see cref="GpuRenderer"/>); this class gives it a <see cref="D3D11Backend"/> on a device of its own
/// (<see cref="D3D11Device"/>). The image matches the CPU reference renderer within anti-aliasing differences along
/// edges, as the Metal renderer's does; a partial redraw is identical to a full one.
/// </remarks>
public sealed class D3D11Renderer : IRenderer
{
    private readonly GpuRenderer _core;
    private readonly D3D11Backend _backend;
    private bool _disposed;

    private D3D11Renderer(D3D11Backend backend, MaskAtlas atlas, MaskAtlas? colorAtlas, bool validate)
    {
        _backend = backend;
        _core = new GpuRenderer(validate ? new ValidatingGpuBackend(backend) : backend, atlas, colorAtlas);
    }

    /// <summary>Whether this machine can make a Direct3D 11 device at feature level 11_0.</summary>
    public static bool IsSupported => D3D11Device.IsSupported;

    /// <summary>Creates a renderer that draws offscreen, or returns null when there is no device at feature level 11_0.</summary>
    public static D3D11Renderer? TryCreate() => TryCreate(null, new MaskAtlas());

    /// <summary>
    /// Creates a renderer that shows its frames through <paramref name="presenter"/> (null to draw offscreen), whose
    /// glyph and path masks live in <paramref name="atlas"/>, and its color glyphs in <paramref name="colorAtlas"/> (an
    /// RGBA atlas of two 1024-pixel pages by default). The renderer owns the presenter once made and disposes it; when
    /// none is made (null), the caller still does. Tests ask it to
    /// <paramref name="validate"/> that the core keeps the backend's contract (<see cref="ValidatingGpuBackend"/>), and
    /// that the backend keeps Direct3D's: the device is then on the debug layer where it is installed, and the renderer
    /// throws on anything the layer tells of, or on objects left alive when it is disposed.
    /// </summary>
    internal static D3D11Renderer? TryCreate(ID3D11Presenter? presenter, MaskAtlas atlas, MaskAtlas? colorAtlas = null, bool validate = false)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        var device = D3D11Device.TryCreate(debugLayer: validate);
        if (device is null) return null;
        D3D11Backend backend;
        try
        {
            backend = new D3D11Backend(device, presenter);
        }
        catch
        {
            device.Dispose();
            throw;
        }
        return new D3D11Renderer(backend, atlas, colorAtlas, validate);
    }

    /// <summary>Width of the rendered image in device pixels.</summary>
    public int PixelWidth => _core.PixelWidth;

    /// <summary>Height of the rendered image in device pixels.</summary>
    public int PixelHeight => _core.PixelHeight;

    /// <inheritdoc/>
    /// <remarks>
    /// The mask and color atlases' pages in the managed heap and the textures mirroring them on the device; the masks
    /// of paths too large for the atlas, the bitmaps' and the video surfaces' textures on the device.
    /// </remarks>
    public RendererCaches Caches => _core.Caches;

    /// <summary>
    /// The memory the process uses on the adapter, by every renderer in it: for statistics that show memory stays
    /// bounded over long runs (see <see cref="D3D11Backend.AllocatedBytes"/>).
    /// </summary>
    internal long DeviceAllocatedSize => _backend.AllocatedBytes;

    /// <summary>Whether the device is on the debug layer: a validating renderer's is where the layer is installed.</summary>
    internal bool OnDebugLayer => _backend.OnDebugLayer;

    /// <summary>The number of device pixels that <paramref name="logical"/> units span at <paramref name="scale"/>.</summary>
    public static int ToPixels(float logical, float scale) => GpuRenderer.ToPixels(logical, scale);

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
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

    /// <summary>The renderer's core, whose caches and counts the GPU tests shared by every backend read.</summary>
    internal GpuRenderer Core => _core;

    /// <summary>How long the process took to get the shaders, compiled or from the disk, the first time a device was made.</summary>
    internal static TimeSpan ShaderCompileTime => D3D11Device.CompiledShaders.CompileTime;

    /// <inheritdoc cref="GpuRenderer.GpuTimeSpent"/>
    internal GpuTime GpuTimeSpent => _core.GpuTimeSpent;

    /// <inheritdoc cref="GpuRenderer.FinishFrames"/>
    internal bool FinishFrames() => _core.FinishFrames();

    /// <inheritdoc cref="GpuRenderer.LastFrameWork"/>
    internal FrameWork LastFrameWork => _core.LastFrameWork;
}
