using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Cis.Interop.Linux;

namespace Cis.Rendering.OpenGL;

/// <summary>
/// An OpenGL 4.5 core context on an EGL display, with what is made on it once: the programs, the vertex array that
/// feeds them and the fixed-function state. A renderer has one to itself while it lives (<see cref="GLDevice"/>); when
/// the renderer is disposed, the context goes back to its display for the next renderer there
/// (<see cref="EglDisplay.KeepIdleContext"/>) rather than being destroyed.
/// </summary>
/// <remarks>
/// <para>
/// Contexts are kept and handed on by design. Making a context and drawing its first frames is where the driver does
/// its heaviest allocating (Mesa's llvmpipe sets up the context and its rasterizer, and builds shader variants with
/// LLVM as the first frames draw), on the calling thread, which for a window is its render thread, new with each
/// window. All of it is freed when the context is destroyed, but glibc's allocator keeps what was freed in the arena
/// of the thread that allocated it, and with windows opening and closing on fresh threads the arenas' free memory grew
/// by tens of megabytes every few windows while the memory in use stayed flat. Eighty small windows opened and closed
/// beside a main window raised resident memory by 21 to 44 MB, with 56 MB in use and 72 to 89 MB freed but kept
/// (<c>MemoryTests</c>); the Gallery's soak, opening and closing four windows a cycle, went from about 390 MB to over
/// 500 MB in its first five cycles. Drawing on fresh threads with a context that was kept allocates nothing that
/// lingers: the same windows now raise it by about 1 MB, and the soak stays near 300 to 400 MB. The price is that an
/// idle context keeps what the driver holds for it (about 38 MB on llvmpipe, which keeps its scenes and compiled
/// shaders with the context), at most as many as the display once had renderers at once.
/// </para>
/// <para>
/// A display keeps its idle contexts until the last renderer on it lets go of it, when they are destroyed before the
/// display is terminated (a Wayland display must be before its connection closes). A context comes back only as it
/// was made: not lost, with no error or complaint pending, every GL object the renderer made deleted (by its backend),
/// the vertex array still bound, and the program in use and the fixed-function state the backend sets for each pass
/// left to the next renderer to set again. Every context on a display is made with the same config for its kind (window or
/// offscreen) and debugging, which are what an idle context is matched on.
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
/// be reset), the context is never lost. A lost context is destroyed, never kept.
/// </para>
/// <para>
/// Made for tests, the context is a debug context: every GL error, undefined behavior and high-severity message the
/// driver reports through <c>KHR_debug</c> is kept, and <see cref="ThrowIfDebugOutputComplained"/> throws on it after
/// each frame and read-back, as the Direct3D 11 renderer does on its debug layer.
/// </para>
/// </remarks>
internal sealed unsafe class GLContext
{
    // The context this thread made current through Use and hasn't let go of.
    [ThreadStatic] private static GLContext? s_current;

    private static readonly Lock s_compileLock = new();
    private static TimeSpan? s_compileTime;

    private readonly EglDisplay _display;
    private nint _context;
    // A 1 x 1 pbuffer made current with the context where the display can't make a context current without a surface.
    private nint _idleSurface;
    private uint _program;
    private uint _replacingProgram;
    private uint _vertexArray;
    private GCHandle _self;
    private readonly List<string>? _complaints;
    private bool _lost;
    private bool _destroyed;

    private GLContext(EglDisplay display, nint context, nint idleSurface, nint config, bool debug)
    {
        _display = display;
        _context = context;
        _idleSurface = idleSurface;
        Config = config;
        IsDebug = debug;
        if (debug) _complaints = new();
    }

    /// <summary>The EGL display the context is on.</summary>
    public EglDisplay Display => _display;

    /// <summary>The EGL context.</summary>
    public nint Handle => _context;

    /// <summary>
    /// The config the context was made with (0 for none, offscreen where the display allows), which a window surface
    /// for it is made with too.
    /// </summary>
    public nint Config { get; }

    /// <summary>Whether the context was asked to be a debug context (for tests), whether or not the driver made one.</summary>
    public bool IsDebug { get; }

    /// <summary>The program that draws the instances that blend (<see cref="Shaders.FragmentStage"/>).</summary>
    public uint Program => _program;

    /// <summary>The program that draws the instances that replace (<see cref="Shaders.ReplacingStage"/>).</summary>
    public uint ReplacingProgram => _replacingProgram;

    /// <summary>The vertex array that feeds both the instances' bounds and offsets, bound for good.</summary>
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

    /// <summary>How long the process's first context took to compile and link the programs.</summary>
    public static TimeSpan CompileTime
    {
        get
        {
            lock (s_compileLock) return s_compileTime ?? TimeSpan.Zero;
        }
    }

    /// <summary>
    /// Makes a context on <paramref name="display"/> with <paramref name="config"/>, sets it up and makes its programs
    /// (with the OpenGL API bound on this thread); null when the driver makes no OpenGL 4.5 core context with it. A
    /// display without <c>EGL_KHR_surfaceless_context</c> (<paramref name="surfaceless"/>) needs a pbuffer for the
    /// context to be current on, which the config then makes. Throws if a program doesn't compile, which is a bug in
    /// <see cref="Shaders.Source"/>.
    /// </summary>
    public static GLContext? TryCreate(EglDisplay display, nint config, bool surfaceless, bool debug)
    {
        var handle = CreateContext(display, config, debug);
        if (handle == Egl.EGL_NO_CONTEXT) return null;
        nint idle = 0;
        if (!surfaceless)
        {
            var attributes = stackalloc int[] { Egl.EGL_WIDTH, 1, Egl.EGL_HEIGHT, 1, Egl.EGL_NONE };
            idle = Egl.eglCreatePbufferSurface(display.Handle, config, attributes);
            if (idle == Egl.EGL_NO_SURFACE)
            {
                var failure = Egl.Failure("eglCreatePbufferSurface (1 x 1, to make the context current on)");
                _ = Egl.eglDestroyContext(display.Handle, handle);
                throw failure;
            }
        }
        var context = new GLContext(display, handle, idle, config, debug);
        try
        {
            if (context.Initialize()) return context;
        }
        catch
        {
            context.Destroy();
            throw;
        }
        context.Destroy();
        return null;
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
    /// With the context current: checks that it is 4.5 core, gets the functions, and makes the programs, the vertex array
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
        _program = BuildProgram(Shaders.FragmentStage, out _);
        _replacingProgram = BuildProgram(Shaders.ReplacingStage, out _);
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
    /// Compiles the vertex stage of <see cref="Shaders.Source"/> and the fragment stage defined by
    /// <paramref name="fragmentStage"/> (<see cref="Shaders.FragmentStage"/> or <see cref="Shaders.ReplacingStage"/>)
    /// and links them, with the context current; the info logs of the compiler and linker are given in
    /// <paramref name="log"/> (empty when they had nothing to say). Throws with the log when either fails, which is a
    /// bug in the source.
    /// </summary>
    internal static uint BuildProgram(string fragmentStage, out string log)
    {
        var vertex = Compile(GL.GL_VERTEX_SHADER, Shaders.VertexStage, out var vertexLog);
        uint fragment;
        try
        {
            fragment = Compile(GL.GL_FRAGMENT_SHADER, fragmentStage, out var fragmentLog);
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
            throw new InvalidOperationException($"The renderer's GLSL program ({fragmentStage.Trim()}) doesn't link:\n{linkLog}");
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
            throw new InvalidOperationException($"The renderer's GLSL ({define.Trim()}) doesn't compile:\n{log}");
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
        private GLContext? _owner;
        private readonly GLContext? _previous;
        private readonly int _api;
        private readonly nint _display;
        private readonly nint _context;
        private readonly nint _draw;
        private readonly nint _read;

        public Current(GLContext owner)
        {
            ObjectDisposedException.ThrowIf(owner._destroyed, owner);
            _api = Egl.eglQueryAPI();
            if (_api != Egl.EGL_OPENGL_API) _ = Egl.eglBindAPI(Egl.EGL_OPENGL_API);
            // What another user of GL on this thread had current, put back afterwards.
            _display = Egl.eglGetCurrentDisplay();
            _context = Egl.eglGetCurrentContext();
            _draw = Egl.eglGetCurrentSurface(Egl.EGL_DRAW);
            _read = Egl.eglGetCurrentSurface(Egl.EGL_READ);
            // Not the window: binding it makes EGL take the window's next buffer at the size the window has now, which
            // only BindWindow, after the frame has resized it, may do.
            var surface = owner._idleSurface;
            if (Egl.eglMakeCurrent(owner._display.Handle, surface, surface, owner._context) == Egl.EGL_FALSE)
            {
                var error = Egl.eglGetError();
                if (_api is Egl.EGL_OPENGL_ES_API) _ = Egl.eglBindAPI(_api);
                if (error != Egl.EGL_CONTEXT_LOST)
                    throw new EglException($"eglMakeCurrent failed: {Egl.ErrorName(error)}" + (error == Egl.EGL_BAD_ACCESS ? " (the renderer is in use on another thread)." : "."), error);
                owner._lost = true;
                return;
            }
            _previous = s_current;
            s_current = owner;
            _owner = owner;
        }

        public void Dispose()
        {
            var owner = _owner;
            if (owner is null) return;
            _owner = null;
            s_current = _previous;
            if (_context != Egl.EGL_NO_CONTEXT) _ = Egl.eglMakeCurrent(_display, _draw, _read, _context);
            else _ = Egl.eglMakeCurrent(owner._display.Handle, Egl.EGL_NO_SURFACE, Egl.EGL_NO_SURFACE, Egl.EGL_NO_CONTEXT);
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
            if (GCHandle.FromIntPtr((nint)user).Target is not GLContext { _complaints: { } complaints }) return;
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
    /// Makes <paramref name="surface"/> (a window surface made with <see cref="Config"/>) the context's draw and read
    /// surface, with the context current through <see cref="Use"/>. False when the context was lost; throws on another
    /// failure.
    /// </summary>
    public bool Bind(nint surface)
    {
        if (Egl.eglMakeCurrent(_display.Handle, surface, surface, _context) != Egl.EGL_FALSE) return true;
        var error = Egl.eglGetError();
        if (error != Egl.EGL_CONTEXT_LOST) throw new EglException($"eglMakeCurrent (the window surface) failed: {Egl.ErrorName(error)}.", error);
        _lost = true;
        return false;
    }

    /// <summary>Makes the context current without a window surface again.</summary>
    public void Unbind() => _ = Egl.eglMakeCurrent(_display.Handle, _idleSurface, _idleSurface, _context);

    /// <summary>
    /// Whether the context can be handed to the next renderer as it was made (see the remarks): not lost (asked of the
    /// driver too, which takes making it current on this thread for a moment), with any error or complaint the last
    /// renderer left dropped. Called once that renderer has deleted its objects and let go of the context.
    /// </summary>
    public bool TryClearForReuse()
    {
        if (_lost || _destroyed) return false;
        try
        {
            using var current = Use();
            if (!IsCurrent || CheckLost()) return false;
            while (GL.glGetError() is var error && error != GL.GL_NO_ERROR)
            {
                if (error == GL.GL_CONTEXT_LOST) return false;
            }
        }
        catch (EglException)
        {
            // Not made current here (still current on another thread): not handed on.
            return false;
        }
        if (_complaints is not null)
        {
            lock (_complaints) _complaints.Clear();
        }
        return true;
    }

    /// <summary>
    /// Destroys the pbuffer and the context, with every GL object on it. Called when no scope of it is open on any
    /// thread, and before the display is terminated.
    /// </summary>
    public void Destroy()
    {
        if (_destroyed) return;
        if (s_current == this) throw new InvalidOperationException("The OpenGL context was destroyed while it was current on this thread.");
        _destroyed = true;
        if (_idleSurface != 0) _ = Egl.eglDestroySurface(_display.Handle, _idleSurface);
        _idleSurface = 0;
        if (_context != 0) _ = Egl.eglDestroyContext(_display.Handle, _context);
        _context = 0;
        _program = _replacingProgram = _vertexArray = 0;
        if (_self.IsAllocated) _self.Free();
    }
}
