using Cis.Interop.Linux;

namespace Cis.Rendering.OpenGL;

/// <summary>
/// One renderer's hold on OpenGL: a context it has to itself while it lives (<see cref="GLContext"/>, made for it or
/// handed on from a renderer disposed before on the same display) and, for a window, the EGL window surface its frames
/// are presented through.
/// </summary>
/// <remarks>
/// Each renderer has a context to itself, as each Direct3D 11 renderer has a device: each window renders on its own
/// thread, and a context is current on one thread at a time, so sharing one would serialize the windows' frames. The
/// contexts outlive their renderers, though, kept by the display for the next one: see <see cref="GLContext"/> for why.
/// The window surface is the renderer's own, made on the context's config for the presenter's window and destroyed
/// with the renderer.
/// </remarks>
internal sealed unsafe class GLDevice : IDisposable
{
    private readonly GLContext _context;
    private nint _surface;
    private bool _swapIntervalSet;
    private bool _disposed;

    private GLDevice(GLContext context, nint surface)
    {
        _context = context;
        _surface = surface;
    }

    /// <summary>The context this device holds while it lives.</summary>
    public GLContext Held => _context;

    /// <summary>The EGL display the context is on.</summary>
    public EglDisplay Display => _context.Display;

    /// <summary>The EGL context.</summary>
    public nint Context => _context.Handle;

    /// <summary>The window surface whose framebuffer frames are presented through, or 0 offscreen.</summary>
    public nint Surface => _surface;

    /// <summary>The program that draws the instances that blend (<see cref="Shaders.FragmentStage"/>).</summary>
    public uint Program => _context.Program;

    /// <summary>The program that draws the instances that replace (<see cref="Shaders.ReplacingStage"/>).</summary>
    public uint ReplacingProgram => _context.ReplacingProgram;

    /// <summary>The vertex array that feeds it the instances' bounds and offsets, bound for good.</summary>
    public uint VertexArray => _context.VertexArray;

    /// <summary>The alignment of a storage block's range in a buffer (<c>GL_SHADER_STORAGE_BUFFER_OFFSET_ALIGNMENT</c>).</summary>
    public int StorageAlignment => _context.StorageAlignment;

    /// <summary>Whether the context tells of GPU resets (<see cref="CheckLost"/>).</summary>
    public bool Robust => _context.Robust;

    /// <summary>The driver's <c>GL_RENDERER</c>, for messages and tests (llvmpipe in CI and the virtual machine).</summary>
    public string Renderer => _context.Renderer;

    /// <summary>Whether the context is a debug context whose complaints fail the frame (<see cref="ThrowIfDebugOutputComplained"/>).</summary>
    public bool OnDebugContext => _context.OnDebugContext;

    /// <summary>Whether the context was lost (a GPU reset, or a failure that ends it).</summary>
    public bool IsLost => _context.IsLost;

    /// <summary>Records that the context failed.</summary>
    public void MarkLost() => _context.MarkLost();

    /// <summary>
    /// Whether the context is current on this thread through a scope of <see cref="Use"/>: false after one that found
    /// the context lost and made nothing current, when GL calls would reach no context.
    /// </summary>
    public bool IsCurrent => !_disposed && _context.IsCurrent;

    /// <summary>How long the process's first context took to compile and link the programs.</summary>
    public static TimeSpan CompileTime => GLContext.CompileTime;

    private static readonly Lazy<bool> s_supported = new(() =>
    {
        using var device = TryCreate(null, debug: false);
        return device is not null;
    });

    /// <summary>Whether the system can make an OpenGL 4.5 core context offscreen; asked once per process.</summary>
    public static bool IsSupported => s_supported.Value;

    /// <summary>
    /// Takes a context with the renderer's objects on it, an idle one of the display's or a new one: drawing into
    /// <paramref name="presenter"/>'s window, or offscreen for none. Null when EGL can't make an OpenGL 4.5 core context
    /// there (no EGL installed, an older driver), in which case the platform renders on the CPU. Throws if the program
    /// doesn't compile, which is a bug in <see cref="Shaders.Source"/>, or if the presenter's window can't take a surface.
    /// </summary>
    public static GLDevice? TryCreate(IGLPresenter? presenter, bool debug)
    {
        List<(int Platform, nint Native)> candidates;
        try
        {
            candidates = presenter is null ? EglDisplay.OffscreenCandidates() : [(Egl.EGL_PLATFORM_WAYLAND_KHR, presenter.NativeDisplay)];
        }
        catch (DllNotFoundException)
        {
            return null;
        }
        foreach (var (platform, native) in candidates)
        {
            var display = EglDisplay.Acquire(platform, native);
            if (display is null) continue;
            GLDevice? device;
            try
            {
                device = TryCreateOn(display, presenter, debug);
            }
            catch
            {
                display.Release();
                throw;
            }
            if (device is not null) return device;
            display.Release();
        }
        return null;
    }

    private static GLDevice? TryCreateOn(EglDisplay display, IGLPresenter? presenter, bool debug)
    {
        if (display.Version < new Version(1, 5) && !display.Has("EGL_KHR_create_context")) return null;
        var api = Egl.eglQueryAPI();
        if (Egl.eglBindAPI(Egl.EGL_OPENGL_API) == Egl.EGL_FALSE) return null;
        try
        {
            var surfaceless = display.Has("EGL_KHR_surfaceless_context");
            nint config;
            // A window's context is current without the window outside the frame's presenting (BindWindow), on no
            // surface or a pbuffer, which its config must then make too.
            if (presenter is not null) config = ChooseConfig(display, Egl.EGL_WINDOW_BIT | (surfaceless ? 0 : Egl.EGL_PBUFFER_BIT));
            else if (display.Has("EGL_KHR_no_config_context") && surfaceless) config = 0;
            else config = ChooseConfig(display, surfaceless ? 0 : Egl.EGL_PBUFFER_BIT);
            if (presenter is not null && config == 0) return null;

            var context = display.TakeIdleContext(config, debug) ?? GLContext.TryCreate(display, config, surfaceless, debug);
            if (context is null) return null;
            nint surface = 0;
            if (presenter is not null)
            {
                surface = Egl.eglCreatePlatformWindowSurface(display.Handle, config, presenter.NativeWindow, null);
                if (surface == Egl.EGL_NO_SURFACE)
                {
                    var failure = Egl.Failure("eglCreatePlatformWindowSurface (the presenter's wl_egl_window)");
                    // The context is as it was: the next renderer may have it.
                    display.KeepIdleContext(context);
                    throw failure;
                }
            }
            return new GLDevice(context, surface);
        }
        finally
        {
            if (api is Egl.EGL_OPENGL_ES_API) _ = Egl.eglBindAPI(api);
        }
    }

    /// <summary>
    /// A config of 8-bit RGBA with no depth, stencil or multisampling that renders OpenGL and makes the surfaces in
    /// <paramref name="surfaceType"/> (none asked for 0), or 0 when the display has none.
    /// </summary>
    private static nint ChooseConfig(EglDisplay display, int surfaceType)
    {
        var attributes = stackalloc int[]
        {
            Egl.EGL_SURFACE_TYPE, surfaceType,
            Egl.EGL_RENDERABLE_TYPE, Egl.EGL_OPENGL_BIT,
            Egl.EGL_COLOR_BUFFER_TYPE, Egl.EGL_RGB_BUFFER,
            Egl.EGL_RED_SIZE, 8,
            Egl.EGL_GREEN_SIZE, 8,
            Egl.EGL_BLUE_SIZE, 8,
            Egl.EGL_ALPHA_SIZE, 8,
            Egl.EGL_NONE,
        };
        int count;
        if (Egl.eglChooseConfig(display.Handle, attributes, null, 0, &count) == Egl.EGL_FALSE || count <= 0) return 0;
        var configs = new nint[count];
        fixed (nint* list = configs)
        {
            if (Egl.eglChooseConfig(display.Handle, attributes, list, count, &count) == Egl.EGL_FALSE) return 0;
        }
        // The configs come at least as deep as asked: take one exactly 8 bits a channel, without multisampling, with the
        // least depth and stencil (none, where there is such a config).
        nint best = 0;
        var bestExtra = int.MaxValue;
        for (var i = 0; i < count; i++)
        {
            int Get(int attribute)
            {
                int value;
                return Egl.eglGetConfigAttrib(display.Handle, configs[i], attribute, &value) == Egl.EGL_FALSE ? -1 : value;
            }
            if (Get(Egl.EGL_RED_SIZE) != 8 || Get(Egl.EGL_GREEN_SIZE) != 8 || Get(Egl.EGL_BLUE_SIZE) != 8 || Get(Egl.EGL_ALPHA_SIZE) != 8) continue;
            if (Get(Egl.EGL_SAMPLE_BUFFERS) != 0) continue;
            var extra = Get(Egl.EGL_DEPTH_SIZE) + Get(Egl.EGL_STENCIL_SIZE);
            if (extra >= bestExtra) continue;
            best = configs[i];
            bestExtra = extra;
        }
        return best;
    }

    /// <summary>
    /// Makes the context current on the calling thread until the returned scope is disposed, which puts back what was
    /// current before; does nothing when this thread already has it current through an outer scope. When the context
    /// is lost the scope makes nothing current (GL calls then do nothing) and <see cref="IsLost"/> says so. Throws when
    /// the context is current on another thread: the renderer was used from two threads at once.
    /// </summary>
    public GLContext.Current Use()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _context.Use();
    }

    /// <summary>
    /// Whether the context was lost: <see cref="MarkLost"/>, or the GPU was reset (asked of a robust context, which must
    /// be current).
    /// </summary>
    public bool CheckLost() => _context.CheckLost();

    /// <summary>
    /// Makes the window surface the context's draw and read surface (the default framebuffer), with the context current
    /// through <see cref="Use"/>: once the frame has resized the window and is about to draw into it, as EGL takes the
    /// window's next buffer, at the window's size then, when the surface is bound (Mesa's software path keeps that
    /// buffer, and its size, until the swap). False when the context was lost; throws on another failure.
    /// </summary>
    public bool BindWindow()
    {
        if (!_context.Bind(_surface)) return false;
        if (_swapIntervalSet) return true;
        // EGL waits for no frame callback: the platform paces the window's frames (see IGLPresenter). The interval is
        // the surface's, set while it is bound, and set here rather than when the surface is made, since binding the
        // window there would take a buffer at the window's first size and keep it for the first frame.
        if (Egl.eglSwapInterval(Display.Handle, 0) == Egl.EGL_FALSE) throw Egl.Failure("eglSwapInterval (0)");
        _swapIntervalSet = true;
        return true;
    }

    /// <summary>Makes the context current without the window again, once its frame is swapped.</summary>
    public void UnbindWindow() => _context.Unbind();

    /// <summary>
    /// Shows the window's framebuffer (<c>eglSwapBuffers</c>), with the context current. False when the context was
    /// lost; throws on another failure, which a working window doesn't give.
    /// </summary>
    public bool Swap()
    {
        if (Egl.eglSwapBuffers(Display.Handle, _surface) != Egl.EGL_FALSE) return true;
        var error = Egl.eglGetError();
        if (error != Egl.EGL_CONTEXT_LOST) throw new EglException($"eglSwapBuffers failed: {Egl.ErrorName(error)}.", error);
        _context.MarkLost();
        return false;
    }

    /// <summary>
    /// In a debug context, throws if the driver told of an error, undefined behavior or anything of high severity since
    /// it was last asked, or if <c>glGetError</c> holds an error, naming what the renderer had just done
    /// (<paramref name="after"/>); otherwise does nothing. The context must be current.
    /// </summary>
    public void ThrowIfDebugOutputComplained(string after) => _context.ThrowIfDebugOutputComplained(after);

    /// <summary>
    /// Destroys the window surface, gives the context back to the display for the next renderer (or destroys it when
    /// it was lost, see <see cref="GLContext.TryClearForReuse"/>), and lets go of the display. Called when no scope of
    /// this device is open on any thread: the backend makes the context current to delete its objects and releases it
    /// before.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        if (_context.IsCurrent) throw new InvalidOperationException("The OpenGL device was disposed while its context was current on this thread.");
        var display = Display;
        if (_surface != 0) _ = Egl.eglDestroySurface(display.Handle, _surface);
        _surface = 0;
        if (_context.TryClearForReuse()) display.KeepIdleContext(_context);
        else _context.Destroy();
        _disposed = true;
        display.Release();
    }
}
