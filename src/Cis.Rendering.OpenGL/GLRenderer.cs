using Cis.Graphics;
using Cis.Graphics.Rasterization;

namespace Cis.Rendering.OpenGL;

/// <summary>
/// Renders scenes with OpenGL 4.5 core on EGL, into an offscreen image (<see cref="TryCreate()"/>, read back with
/// <see cref="TryReadPixels"/>) or for a display (a Wayland window, <see cref="IGLPresenter"/>).
/// </summary>
/// <remarks>
/// <para>
/// The scene is recorded, batched and cached by the renderer core shared with the other GPU backends
/// (<see cref="GpuRenderer"/>); this class gives it a <see cref="GLBackend"/> on a context it has to itself while it
/// lives (<see cref="GLDevice"/>), handed on to the next renderer on the display when it is disposed
/// (<see cref="GLContext"/>). The image matches the CPU reference renderer within anti-aliasing differences along
/// edges, as the Metal and Direct3D 11 renderers' do; a partial redraw is identical to a full one.
/// </para>
/// <para>
/// The renderer may be called from any thread, one at a time: its context is made current on the calling thread for
/// each frame and read-back and let go of after, with whatever the thread had current before put back.
/// </para>
/// </remarks>
public sealed class GLRenderer : IRenderer
{
    private readonly GpuRenderer _core;
    private readonly GLBackend _backend;
    private readonly GLDevice _device;
    private bool _disposed;

    private GLRenderer(GLDevice device, GLBackend backend, MaskAtlas atlas, MaskAtlas? colorAtlas, bool validate)
    {
        _device = device;
        _backend = backend;
        using var current = device.Use();
        _core = new GpuRenderer(validate ? new ValidatingGpuBackend(backend) : backend, atlas, colorAtlas);
    }

    /// <summary>Whether this machine can make an OpenGL 4.5 core context through EGL.</summary>
    public static bool IsSupported => GLDevice.IsSupported;

    /// <summary>Creates a renderer that draws offscreen, or returns null when EGL can't make an OpenGL 4.5 core context.</summary>
    public static GLRenderer? TryCreate() => TryCreate(null, new MaskAtlas());

    /// <summary>
    /// Creates a renderer that shows its frames through <paramref name="presenter"/> (null to draw offscreen), whose
    /// glyph and path masks live in <paramref name="atlas"/>, and its color glyphs in <paramref name="colorAtlas"/> (an
    /// RGBA atlas of two 1024-pixel pages by default). The renderer owns the presenter once made and disposes it; when
    /// none is made (null), the caller still does. Tests ask it to <paramref name="validate"/> that the core keeps the
    /// backend's contract (<see cref="ValidatingGpuBackend"/>), and that the backend keeps OpenGL's: the context is then
    /// a debug context where the driver offers one, and the renderer throws on any error or high-severity message the
    /// driver tells of.
    /// </summary>
    internal static GLRenderer? TryCreate(IGLPresenter? presenter, MaskAtlas atlas, MaskAtlas? colorAtlas = null, bool validate = false)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        var device = GLDevice.TryCreate(presenter, debug: validate);
        if (device is null) return null;
        GLBackend backend;
        try
        {
            backend = new GLBackend(device, presenter);
        }
        catch
        {
            device.Dispose();
            throw;
        }
        try
        {
            return new GLRenderer(device, backend, atlas, colorAtlas, validate);
        }
        catch
        {
            backend.Dispose();
            throw;
        }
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
    /// The memory the renderer's GL objects take: for statistics that show memory stays bounded over long runs (see
    /// <see cref="GLBackend.AllocatedBytes"/>).
    /// </summary>
    internal long DeviceAllocatedSize => _backend.AllocatedBytes;

    /// <summary>Whether the context is a debug context: a validating renderer's is where the driver offers one.</summary>
    internal bool OnDebugContext => _backend.OnDebugContext;

    /// <summary>The driver's name for the device (<c>GL_RENDERER</c>).</summary>
    internal string DeviceName => _device.Renderer;

    /// <summary>The number of device pixels that <paramref name="logical"/> units span at <paramref name="scale"/>.</summary>
    public static int ToPixels(float logical, float scale) => GpuRenderer.ToPixels(logical, scale);

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // One scope for the whole frame: the backend's calls within it find the context current.
        using var current = _device.Use();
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
        using var current = _device.Use();
        return _core.TryReadPixels(destination);
    }

    /// <summary>Makes the renderer behave as if the GPU reported a lost device, for tests of the recovery path.</summary>
    internal void SimulateDeviceLoss() => _core.SimulateDeviceLoss();

    /// <summary>
    /// Gives up the context and everything on it, and the presenter. Called with no frame of this renderer under way on
    /// any thread.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // No scope here: the backend makes the context current for its clean-up and destroys the context after.
        _core.Dispose();
    }

    // ---- for tests and statistics ------------------------------------------------------------------------

    /// <summary>The renderer's context.</summary>
    internal GLDevice Device => _device;

    /// <summary>The renderer's core, whose caches and counts the GPU tests shared by every backend read.</summary>
    internal GpuRenderer Core => _core;

    /// <summary>How long the process took to compile and link the program the first time a context was made.</summary>
    internal static TimeSpan ShaderCompileTime => GLDevice.CompileTime;

    /// <inheritdoc cref="GpuRenderer.GpuTimeSpent"/>
    internal GpuTime GpuTimeSpent => _core.GpuTimeSpent;

    /// <inheritdoc cref="GpuRenderer.FinishFrames"/>
    internal bool FinishFrames()
    {
        using var current = _device.Use();
        return _core.FinishFrames();
    }

    /// <inheritdoc cref="GpuRenderer.LastFrameWork"/>
    internal FrameWork LastFrameWork => _core.LastFrameWork;
}
