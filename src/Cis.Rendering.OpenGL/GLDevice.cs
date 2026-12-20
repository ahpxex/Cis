using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Cis.Interop.Linux;

namespace Cis.Rendering.OpenGL;

/// <summary>
/// One renderer's OpenGL 4.5 core context on an EGL display, with what is made on it once: the program, the vertex
/// array that feeds it, the fixed-function state, and for a window the EGL window surface.
/// </summary>
/// <remarks>
/// <para>
/// Each renderer has a context of its own, as each Direct3D 11 renderer has a device: each window renders on its own
/// thread, and a context is current on one thread at a time, so sharing one would serialize the windows' frames.
/// </para>
/// <para>
/// A context belongs to no thread: the renderer is called from one thread at a time, but not always the same one (a
/// window's render thread, a test's threads). Whatever uses the context first makes it current on the calling thread
/// (<see cref="Use"/>) and, when done, puts back what was current there before, releasing the context so that the next
/// call may come from another thread. The renderer does this once around each frame and each read-back; the backend's
/// own calls find it current and do nothing, and make it current themselves only when called outside a frame (a test
/// waiting for the GPU through the core).
/// </para>
/// <para>
/// The context is made with reset notification (<c>EGL_LOSE_CONTEXT_ON_RESET</c>) where the driver offers it: after a
/// GPU reset every call fails quietly and <c>glGetGraphicsResetStatus</c> says so (<see cref="CheckLost"/>), the frame
/// reports a lost device, and the platform makes a new renderer, as on Direct3D 11. Without it (llvmpipe, which can't
/// be reset), the context is never lost.
/// </para>
/// <para>
/// Made for tests, the context is a debug context: every GL error, undefined behavior and high-severity message the
/// driver reports through <c>KHR_debug</c> is kept, and <see cref="ThrowIfDebugOutputComplained"/> throws on it after
/// each frame and read-back, as the Direct3D 11 renderer does on its debug layer.
/// </para>
/// </remarks>
internal sealed unsafe class GLDevice : IDisposable
{
    // The device whose context this thread made current through Use and hasn't let go of.
    [ThreadStatic] private static GLDevice? s_current;

    private static readonly Lock s_compileLock = new();
    private static TimeSpan? s_compileTime;

    private readonly EglDisplay _display;
    private nint _context;
    private nint _surface;
    // A 1 x 1 pbuffer made current with the context where the display can't make a context current without a surface.
    private nint _idleSurface;
    private uint _program;
    private uint _vertexArray;
    private GCHandle _self;
    private readonly List<string>? _complaints;
    private bool _lost;
    private bool _swapIntervalSet;
    private bool _disposed;

    private GLDevice(EglDisplay display, nint context, nint surface, nint idleSurface, bool debug)
    {
        _display = display;
        _context = context;
        _surface = surface;
        _idleSurface = idleSurface;
        if (debug) _complaints = new();
    }

    /// <summary>The EGL display the context is on.</summary>
    public EglDisplay Display => _display;

    /// <summary>The EGL context.</summary>
    public nint Context => _context;

    /// <summary>The window surface whose framebuffer frames are presented through, or 0 offscreen.</summary>
    public nint Surface => _surface;

    /// <summary>The program that draws every instance (<see cref="Shaders"/>), bound for good.</summary>
    public uint Program => _program;

    /// <summary>The vertex array that feeds it the instances' bounds and offsets, bound for good.</summary>
    public uint VertexArray => _vertexArray;

    /// <summary>The alignment of a storage block's range in a buffer (<c>GL_SHADER_STORAGE_BUFFER_OFFSET_ALIGNMENT</c>).</summary>
    public int StorageAlignment { get; private set; }

    /// <summary>Whether the context tells of GPU resets (<see cref="CheckLost"/>).</summary>
    public bool Robust { get; private set; }

    /// <summary>The driver's <c>GL_RENDERER</c>, for messages and tests (llvmpipe in CI and the virtual machine).</summary>
    public string Renderer { get; private set; } = "";

    /// <summary>Whether the context is a debug context whose complaints fail the frame (<see cref="ThrowIfDebugOutputComplained"/>).</summary>
    public bool OnDebugContext { get; private set; }

    /// <summary>Whether the context was lost (a GPU reset, or a failure that ends it).</summary>
    public bool IsLost => _lost;

    /// <summary>Records that the context failed.</summary>
    public void MarkLost() => _lost = true;

    /// <summary>
    /// Whether the context is current on this thread through a scope of <see cref="Use"/>: false after one that found
    /// the context lost and made nothing current, when GL calls would reach no context.
    /// </summary>
    public bool IsCurrent => s_current == this;

    /// <summary>How long the process's first device took to compile and link the program.</summary>
    public static TimeSpan CompileTime
    {
        get
        {
            lock (s_compileLock) return s_compileTime ?? TimeSpan.Zero;
        }
    }

    private static readonly Lazy<bool> s_supported = new(() =>
    {
        using var device = TryCreate(null, debug: false);
        return device is not null;
    });

    /// <summary>Whether the system can make an OpenGL 4.5 core context offscreen; asked once per process.</summary>
    public static bool IsSupported => s_supported.Value;

    /// <summary>
    /// Makes a context with the renderer's objects on it: drawing into <paramref name="presenter"/>'s window, or
    /// offscreen for none. Null when EGL can't make an OpenGL 4.5 core context there (no EGL installed, an older
    /// driver), in which case the platform renders on the CPU. Throws if the program doesn't compile, which is a bug in
    /// <see cref="Shaders.Source"/>, or if the presenter's window can't take a surface.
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

            var context = CreateContext(display, config, debug);
            if (context == Egl.EGL_NO_CONTEXT) return null;
            nint surface = 0, idle = 0;
            try
            {
                if (presenter is not null)
                {
                    surface = Egl.eglCreatePlatformWindowSurface(display.Handle, config, presenter.NativeWindow, null);
                    if (surface == Egl.EGL_NO_SURFACE) throw Egl.Failure("eglCreatePlatformWindowSurface (the presenter's wl_egl_window)");
                }
                if (!surfaceless)
                {
                    var attributes = stackalloc int[] { Egl.EGL_WIDTH, 1, Egl.EGL_HEIGHT, 1, Egl.EGL_NONE };
                    idle = Egl.eglCreatePbufferSurface(display.Handle, config, attributes);
                    if (idle == Egl.EGL_NO_SURFACE) throw Egl.Failure("eglCreatePbufferSurface (1 x 1, to make the context current on)");
                }
            }
            catch
            {
                if (surface != 0) _ = Egl.eglDestroySurface(display.Handle, surface);
                _ = Egl.eglDestroyContext(display.Handle, context);
                throw;
            }

            var device = new GLDevice(display, context, surface, idle, debug);
            try
            {
                if (!device.Initialize()) return Discard(device);
            }
            catch
            {
                Discard(device);
                throw;
            }
            return device;
        }
        finally
        {
            if (api is Egl.EGL_OPENGL_ES_API) _ = Egl.eglBindAPI(api);
        }
    }

    /// <summary>Lets go of a device made on a display the caller still holds and releases itself.</summary>
    private static GLDevice? Discard(GLDevice device)
    {
        device.DestroyContext();
        return null;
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
    /// An OpenGL 4.5 core context, asking for reset notification and (for tests) debug output, and for less where the
    /// driver refuses that; 0 when it makes no 4.5 core context at all.
    /// </summary>
    private static nint CreateContext(EglDisplay display, nint config, bool debug)
    {
        // EGL 1.5 names the debug flag as an attribute; EGL_KHR_create_context as a bit in EGL_CONTEXT_FLAGS_KHR.
        const int ContextFlagsKhr = 0x30FC;
        const int DebugBitKhr = 0x0001;
        var core = display.Version >= new Version(1, 5);
        ReadOnlySpan<(bool Robust, bool Debug)> attempts = debug
            ? [(true, true), (false, true), (true, false), (false, false)]
            : [(true, false), (false, false)];
        var attributes = stackalloc int[16];
        foreach (var (robust, withDebug) in attempts)
        {
            var n = 0;
            attributes[n++] = Egl.EGL_CONTEXT_MAJOR_VERSION;
            attributes[n++] = 4;
            attributes[n++] = Egl.EGL_CONTEXT_MINOR_VERSION;
            attributes[n++] = 5;
            attributes[n++] = Egl.EGL_CONTEXT_OPENGL_PROFILE_MASK;
            attributes[n++] = Egl.EGL_CONTEXT_OPENGL_CORE_PROFILE_BIT;
            if (withDebug)
            {
                attributes[n++] = core ? Egl.EGL_CONTEXT_OPENGL_DEBUG : ContextFlagsKhr;
                attributes[n++] = core ? Egl.EGL_TRUE : DebugBitKhr;
            }
            if (robust)
            {
                attributes[n++] = Egl.EGL_CONTEXT_OPENGL_RESET_NOTIFICATION_STRATEGY;
                attributes[n++] = Egl.EGL_LOSE_CONTEXT_ON_RESET;
            }
            attributes[n] = Egl.EGL_NONE;
            var context = Egl.eglCreateContext(display.Handle, config, Egl.EGL_NO_CONTEXT, attributes);
            if (context != Egl.EGL_NO_CONTEXT) return context;
        }
        return Egl.EGL_NO_CONTEXT;
    }

    /// <summary>
    /// With the context current: checks that it is 4.5 core, gets the functions, and makes the program, the vertex array
    /// and the state. False when the context is older than 4.5 or not core.
    /// </summary>
    private bool Initialize()
    {
        using var current = Use();
        if (_lost) return false;
        try
        {
            GL.Load(Egl.GetProcAddress);
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
        var version = (GL.GetInteger(GL.GL_MAJOR_VERSION) * 10) + GL.GetInteger(GL.GL_MINOR_VERSION);
        if (version < 45 || (GL.GetInteger(GL.GL_CONTEXT_PROFILE_MASK) & GL.GL_CONTEXT_CORE_PROFILE_BIT) == 0) return false;
        Renderer = GL.GetString(GL.GL_RENDERER);
        Robust = GL.GetInteger(GL.GL_RESET_NOTIFICATION_STRATEGY) == GL.GL_LOSE_CONTEXT_ON_RESET;

        if (_complaints is not null && (GL.GetInteger(GL.GL_CONTEXT_FLAGS) & GL.GL_CONTEXT_FLAG_DEBUG_BIT) != 0)
        {
            _self = GCHandle.Alloc(this, GCHandleType.Weak);
            GL.glEnable(GL.GL_DEBUG_OUTPUT);
            // Told within the call that caused it, on its thread, so each complaint follows what the renderer just did.
            GL.glEnable(GL.GL_DEBUG_OUTPUT_SYNCHRONOUS);
            GL.glDebugMessageCallback(&OnDebugMessage, (void*)GCHandle.ToIntPtr(_self));
            GL.glDebugMessageControl(GL.GL_DONT_CARE, GL.GL_DONT_CARE, GL.GL_DEBUG_SEVERITY_NOTIFICATION, 0, null, 0);
            OnDebugContext = true;
        }

        StorageAlignment = Math.Max(16, GL.GetInteger(GL.GL_SHADER_STORAGE_BUFFER_OFFSET_ALIGNMENT));

        // Drawing is source-over blending of premultiplied, sRGB-encoded values, or replacing, into 8-bit targets
        // written as they are: no dithering, no sRGB conversion, nothing tested or culled.
        GL.glDisable(GL.GL_DITHER);
        GL.glDisable(GL.GL_DEPTH_TEST);
        GL.glDisable(GL.GL_SCISSOR_TEST);
        GL.glDisable(GL.GL_CULL_FACE);
        GL.glDisable(GL.GL_MULTISAMPLE);
        GL.glDisable(GL.GL_FRAMEBUFFER_SRGB);
        GL.glBlendFunc(GL.GL_ONE, GL.GL_ONE_MINUS_SRC_ALPHA);
        GL.glPixelStorei(GL.GL_UNPACK_ALIGNMENT, 1);
        GL.glPixelStorei(GL.GL_PACK_ALIGNMENT, 1);

        var started = Stopwatch.GetTimestamp();
        _program = BuildProgram(out _);
        lock (s_compileLock) s_compileTime ??= Stopwatch.GetElapsedTime(started);
        GL.glUseProgram(_program);

        // Where the attributes are in an instance, measured on one (the layout is explicit, so this is fixed).
        GpuInstance layout = default;
        var bounds = (uint)((byte*)&layout.Bounds - (byte*)&layout);
        var offset = (uint)((byte*)&layout.Offset - (byte*)&layout);
        uint array;
        GL.glCreateVertexArrays(1, &array);
        _vertexArray = array;
        GL.glEnableVertexArrayAttrib(array, Shaders.BoundsAttribute);
        GL.glVertexArrayAttribIFormat(array, Shaders.BoundsAttribute, 4, GL.GL_INT, bounds);
        GL.glVertexArrayAttribBinding(array, Shaders.BoundsAttribute, 0);
        GL.glEnableVertexArrayAttrib(array, Shaders.OffsetAttribute);
        GL.glVertexArrayAttribIFormat(array, Shaders.OffsetAttribute, 2, GL.GL_INT, offset);
        GL.glVertexArrayAttribBinding(array, Shaders.OffsetAttribute, 0);
        // One element per instance, not per vertex.
        GL.glVertexArrayBindingDivisor(array, 0, 1);
        GL.glBindVertexArray(array);

        ThrowIfDebugOutputComplained("the context was set up");
        return true;
    }

    /// <summary>
    /// Compiles both stages of <see cref="Shaders.Source"/> and links them, with the context current; the info logs of
    /// the compiler and linker are given in <paramref name="log"/> (empty when they had nothing to say). Throws with
    /// the log when either fails, which is a bug in the source.
    /// </summary>
    internal static uint BuildProgram(out string log)
    {
        var vertex = Compile(GL.GL_VERTEX_SHADER, Shaders.VertexStage, out var vertexLog);
        uint fragment;
        try
        {
            fragment = Compile(GL.GL_FRAGMENT_SHADER, Shaders.FragmentStage, out var fragmentLog);
            vertexLog += fragmentLog;
        }
        catch
        {
            GL.glDeleteShader(vertex);
            throw;
        }
        var program = GL.glCreateProgram();
        GL.glAttachShader(program, vertex);
        GL.glAttachShader(program, fragment);
        GL.glLinkProgram(program);
        GL.glDetachShader(program, vertex);
        GL.glDetachShader(program, fragment);
        GL.glDeleteShader(vertex);
        GL.glDeleteShader(fragment);
        int linked, length;
        GL.glGetProgramiv(program, GL.GL_LINK_STATUS, &linked);
        GL.glGetProgramiv(program, GL.GL_INFO_LOG_LENGTH, &length);
        var linkLog = InfoLog(length, (size, written, text) => GL.glGetProgramInfoLog(program, size, written, text));
        log = vertexLog + linkLog;
        if (linked == 0)
        {
            GL.glDeleteProgram(program);
            throw new InvalidOperationException($"The renderer's GLSL program doesn't link:\n{linkLog}");
        }
        return program;
    }

    private delegate void ReadLog(int size, int* written, byte* text);

    private static uint Compile(uint stage, string define, out string log)
    {
        var shader = GL.glCreateShader(stage);
        var source = Encoding.UTF8.GetBytes(Shaders.Version + define + Shaders.Source);
        fixed (byte* text = source)
        {
            var length = source.Length;
            GL.glShaderSource(shader, 1, &text, &length);
        }
        GL.glCompileShader(shader);
        int compiled, logLength;
        GL.glGetShaderiv(shader, GL.GL_COMPILE_STATUS, &compiled);
        GL.glGetShaderiv(shader, GL.GL_INFO_LOG_LENGTH, &logLength);
        log = InfoLog(logLength, (size, written, text) => GL.glGetShaderInfoLog(shader, size, written, text));
        if (compiled == 0)
        {
            GL.glDeleteShader(shader);
            throw new InvalidOperationException($"The renderer's GLSL ({(stage == GL.GL_VERTEX_SHADER ? "vertex" : "fragment")} stage) doesn't compile:\n{log}");
        }
        return shader;
    }

    private static string InfoLog(int length, ReadLog read)
    {
        if (length <= 1) return "";
        var bytes = new byte[length];
        int written;
        fixed (byte* text = bytes) read(length, &written, text);
        return Encoding.UTF8.GetString(bytes, 0, Math.Clamp(written, 0, length)).Trim('\0', '\n', ' ') is { Length: > 0 } trimmed ? trimmed + "\n" : "";
    }

    /// <summary>
    /// Makes the context current on the calling thread until the returned scope is disposed, which puts back what was
    /// current before; does nothing when this thread already has it current through an outer scope. When the context
    /// is lost the scope makes nothing current (GL calls then do nothing) and <see cref="IsLost"/> says so. Throws when
    /// the context is current on another thread: the renderer was used from two threads at once.
    /// </summary>
    public Current Use() => s_current == this ? default : new Current(this);

    /// <summary>The context made current on a thread for a while: see <see cref="Use"/>.</summary>
    internal ref struct Current
    {
        private GLDevice? _device;
        private readonly GLDevice? _previous;
        private readonly int _api;
        private readonly nint _display;
        private readonly nint _context;
        private readonly nint _draw;
        private readonly nint _read;

        public Current(GLDevice device)
        {
            ObjectDisposedException.ThrowIf(device._disposed, device);
            _api = Egl.eglQueryAPI();
            if (_api != Egl.EGL_OPENGL_API) _ = Egl.eglBindAPI(Egl.EGL_OPENGL_API);
            // What another user of GL on this thread had current, put back afterwards.
            _display = Egl.eglGetCurrentDisplay();
            _context = Egl.eglGetCurrentContext();
            _draw = Egl.eglGetCurrentSurface(Egl.EGL_DRAW);
            _read = Egl.eglGetCurrentSurface(Egl.EGL_READ);
            // Not the window: binding it makes EGL take the window's next buffer at the size the window has now, which
            // only BindWindow, after the frame has resized it, may do.
            var surface = device._idleSurface;
            if (Egl.eglMakeCurrent(device._display.Handle, surface, surface, device._context) == Egl.EGL_FALSE)
            {
                var error = Egl.eglGetError();
                if (_api is Egl.EGL_OPENGL_ES_API) _ = Egl.eglBindAPI(_api);
                if (error != Egl.EGL_CONTEXT_LOST)
                    throw new EglException($"eglMakeCurrent failed: {Egl.ErrorName(error)}" + (error == Egl.EGL_BAD_ACCESS ? " (the renderer is in use on another thread)." : "."), error);
                device._lost = true;
                return;
            }
            _previous = s_current;
            s_current = device;
            _device = device;
        }

        public void Dispose()
        {
            var device = _device;
            if (device is null) return;
            _device = null;
            s_current = _previous;
            if (_context != Egl.EGL_NO_CONTEXT) _ = Egl.eglMakeCurrent(_display, _draw, _read, _context);
            else _ = Egl.eglMakeCurrent(device._display.Handle, Egl.EGL_NO_SURFACE, Egl.EGL_NO_SURFACE, Egl.EGL_NO_CONTEXT);
            if (_api is Egl.EGL_OPENGL_ES_API) _ = Egl.eglBindAPI(_api);
        }
    }

    /// <summary>
    /// Whether the context was lost: <see cref="MarkLost"/>, or the GPU was reset (asked of a robust context, which must
    /// be current).
    /// </summary>
    public bool CheckLost()
    {
        if (!_lost && Robust && GL.glGetGraphicsResetStatus() != GL.GL_NO_ERROR) _lost = true;
        return _lost;
    }

    /// <summary>
    /// Makes the window surface the context's draw and read surface (the default framebuffer), with the context current
    /// through <see cref="Use"/>: once the frame has resized the window and is about to draw into it, as EGL takes the
    /// window's next buffer, at the window's size then, when the surface is bound (Mesa's software path keeps that
    /// buffer, and its size, until the swap). False when the context was lost; throws on another failure.
    /// </summary>
    public bool BindWindow()
    {
        if (Egl.eglMakeCurrent(_display.Handle, _surface, _surface, _context) != Egl.EGL_FALSE)
        {
            if (_swapIntervalSet) return true;
            // EGL waits for no frame callback: the platform paces the window's frames (see IGLPresenter). The interval
            // is the surface's, set while it is bound, and set here rather than when the context is made, since
            // binding the window there would take a buffer at the window's first size and keep it for the first frame.
            if (Egl.eglSwapInterval(_display.Handle, 0) == Egl.EGL_FALSE) throw Egl.Failure("eglSwapInterval (0)");
            _swapIntervalSet = true;
            return true;
        }
        var error = Egl.eglGetError();
        if (error != Egl.EGL_CONTEXT_LOST) throw new EglException($"eglMakeCurrent (the window surface) failed: {Egl.ErrorName(error)}.", error);
        _lost = true;
        return false;
    }

    /// <summary>Makes the context current without the window again, once its frame is swapped.</summary>
    public void UnbindWindow() => _ = Egl.eglMakeCurrent(_display.Handle, _idleSurface, _idleSurface, _context);

    /// <summary>
    /// Shows the window's framebuffer (<c>eglSwapBuffers</c>), with the context current. False when the context was
    /// lost; throws on another failure, which a working window doesn't give.
    /// </summary>
    public bool Swap()
    {
        if (Egl.eglSwapBuffers(_display.Handle, _surface) != Egl.EGL_FALSE) return true;
        var error = Egl.eglGetError();
        if (error != Egl.EGL_CONTEXT_LOST) throw new EglException($"eglSwapBuffers failed: {Egl.ErrorName(error)}.", error);
        _lost = true;
        return false;
    }

    /// <summary>
    /// In a debug context, throws if the driver told of an error, undefined behavior or anything of high severity since
    /// it was last asked, or if <c>glGetError</c> holds an error, naming what the renderer had just done
    /// (<paramref name="after"/>); otherwise does nothing. The context must be current.
    /// </summary>
    public void ThrowIfDebugOutputComplained(string after)
    {
        if (_complaints is null) return;
        List<string>? complaints = null;
        for (var error = GL.glGetError(); error != GL.GL_NO_ERROR; error = GL.glGetError())
        {
            (complaints ??= []).Add($"glGetError: {GL.ErrorName(error)}");
            // A lost context reports GL_CONTEXT_LOST for good; once is enough.
            if (error == GL.GL_CONTEXT_LOST) break;
        }
        lock (_complaints)
        {
            if (_complaints.Count > 0)
            {
                (complaints ??= []).InsertRange(0, _complaints);
                _complaints.Clear();
            }
        }
        if (complaints is null) return;
        throw new InvalidOperationException($"The OpenGL debug output complained after {after}:\n  {string.Join("\n  ", complaints)}");
    }

    [UnmanagedCallersOnly]
    private static void OnDebugMessage(uint source, uint type, uint id, uint severity, int length, byte* message, void* user)
    {
        try
        {
            if (type is not (GL.GL_DEBUG_TYPE_ERROR or GL.GL_DEBUG_TYPE_UNDEFINED_BEHAVIOR) && severity != GL.GL_DEBUG_SEVERITY_HIGH) return;
            if (GCHandle.FromIntPtr((nint)user).Target is not GLDevice { _complaints: { } complaints }) return;
            var text = length >= 0 ? Encoding.UTF8.GetString(message, length) : Marshal.PtrToStringUTF8((nint)message) ?? "";
            lock (complaints) complaints.Add($"{DebugName(type)} from {DebugName(source)} ({DebugName(severity)}, id {id}): {text}");
        }
        catch (Exception e)
        {
            // Nothing may unwind into the driver; what can't be kept is said where it can be seen.
            Debug.Fail($"Keeping a GL debug message failed: {e}");
        }
    }

    private static string DebugName(uint value) => value switch
    {
        GL.GL_DEBUG_TYPE_ERROR => "error",
        GL.GL_DEBUG_TYPE_UNDEFINED_BEHAVIOR => "undefined behavior",
        GL.GL_DEBUG_TYPE_DEPRECATED_BEHAVIOR => "deprecated behavior",
        GL.GL_DEBUG_TYPE_PORTABILITY => "portability",
        GL.GL_DEBUG_TYPE_PERFORMANCE => "performance",
        GL.GL_DEBUG_TYPE_OTHER => "other",
        GL.GL_DEBUG_SOURCE_API => "the API",
        GL.GL_DEBUG_SOURCE_WINDOW_SYSTEM => "the window system",
        GL.GL_DEBUG_SOURCE_SHADER_COMPILER => "the shader compiler",
        GL.GL_DEBUG_SOURCE_THIRD_PARTY => "a third party",
        GL.GL_DEBUG_SOURCE_APPLICATION => "the application",
        GL.GL_DEBUG_SOURCE_OTHER => "elsewhere",
        GL.GL_DEBUG_SEVERITY_HIGH => "high",
        GL.GL_DEBUG_SEVERITY_MEDIUM => "medium",
        GL.GL_DEBUG_SEVERITY_LOW => "low",
        _ => $"0x{value:X4}",
    };

    /// <summary>
    /// Destroys the window surface and the context, with every GL object on it, and lets go of the display. Called
    /// when no scope of this device is open on any thread: the backend makes the context current for its own
    /// clean-up and releases it before.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        if (s_current == this) throw new InvalidOperationException("The OpenGL device was disposed while its context was current on this thread.");
        DestroyContext();
        _display.Release();
    }

    private void DestroyContext()
    {
        _disposed = true;
        if (_surface != 0) _ = Egl.eglDestroySurface(_display.Handle, _surface);
        if (_idleSurface != 0) _ = Egl.eglDestroySurface(_display.Handle, _idleSurface);
        _surface = _idleSurface = 0;
        if (_context != 0) _ = Egl.eglDestroyContext(_display.Handle, _context);
        _context = 0;
        _program = _vertexArray = 0;
        if (_self.IsAllocated) _self.Free();
    }
}
