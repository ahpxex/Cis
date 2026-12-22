using System.Runtime.CompilerServices;

namespace Cis.Interop.Linux;

/// <summary>
/// The OpenGL 4.5 core functions the renderer calls, as function pointers got once per process through
/// <see cref="Load"/> (from <c>eglGetProcAddress</c>), and the constants it passes.
/// </summary>
/// <remarks>
/// <para>
/// With glvnd (every current Linux GL stack) the addresses are dispatch stubs that call into whichever context is
/// current on the calling thread, so one set serves every context of every vendor; Mesa's own loader gives
/// context-independent addresses too. A call with no context current does nothing (or crashes in some drivers), so the
/// caller makes its context current first.
/// </para>
/// <para>
/// The functions keep their C names, to be looked up against the Khronos registry; each is a plain call through its
/// pointer, which allocates nothing and needs no marshalling (<c>GLboolean</c> is a byte, <c>GLsizeiptr</c> and
/// <c>GLintptr</c> are pointer-sized, <c>GLsync</c> is an opaque pointer).
/// </para>
/// </remarks>
internal static unsafe partial class GL
{
    // ---- errors ----
    public const uint GL_NO_ERROR = 0;
    public const uint GL_INVALID_ENUM = 0x0500;
    public const uint GL_INVALID_VALUE = 0x0501;
    public const uint GL_INVALID_OPERATION = 0x0502;
    public const uint GL_STACK_OVERFLOW = 0x0503;
    public const uint GL_STACK_UNDERFLOW = 0x0504;
    public const uint GL_OUT_OF_MEMORY = 0x0505;
    public const uint GL_INVALID_FRAMEBUFFER_OPERATION = 0x0506;
    public const uint GL_CONTEXT_LOST = 0x0507;

    // ---- strings and limits ----
    public const uint GL_VENDOR = 0x1F00;
    public const uint GL_RENDERER = 0x1F01;
    public const uint GL_VERSION = 0x1F02;
    public const uint GL_EXTENSIONS = 0x1F03;
    public const uint GL_SHADING_LANGUAGE_VERSION = 0x8B8C;
    public const uint GL_MAJOR_VERSION = 0x821B;
    public const uint GL_MINOR_VERSION = 0x821C;
    public const uint GL_NUM_EXTENSIONS = 0x821D;
    public const uint GL_CONTEXT_FLAGS = 0x821E;
    public const uint GL_CONTEXT_PROFILE_MASK = 0x9126;
    public const uint GL_CONTEXT_CORE_PROFILE_BIT = 0x1;
    public const uint GL_CONTEXT_FLAG_DEBUG_BIT = 0x2;
    public const uint GL_CONTEXT_FLAG_ROBUST_ACCESS_BIT = 0x4;
    public const uint GL_RESET_NOTIFICATION_STRATEGY = 0x8256;
    public const uint GL_LOSE_CONTEXT_ON_RESET = 0x8252;
    public const uint GL_NO_RESET_NOTIFICATION = 0x8261;
    public const uint GL_GUILTY_CONTEXT_RESET = 0x8253;
    public const uint GL_INNOCENT_CONTEXT_RESET = 0x8254;
    public const uint GL_UNKNOWN_CONTEXT_RESET = 0x8255;
    public const uint GL_MAX_TEXTURE_SIZE = 0x0D33;
    public const uint GL_SHADER_STORAGE_BUFFER_OFFSET_ALIGNMENT = 0x90DF;
    public const uint GL_MAX_VERTEX_SHADER_STORAGE_BLOCKS = 0x90D6;
    public const uint GL_MAX_FRAGMENT_SHADER_STORAGE_BLOCKS = 0x90DA;
    public const uint GL_MAX_SHADER_STORAGE_BLOCK_SIZE = 0x90DE;

    // ---- textures and pixel transfers ----
    public const uint GL_TEXTURE_2D = 0x0DE1;
    public const uint GL_TEXTURE_MAG_FILTER = 0x2800;
    public const uint GL_TEXTURE_MIN_FILTER = 0x2801;
    public const uint GL_TEXTURE_MAX_LEVEL = 0x813D;
    public const int GL_NEAREST = 0x2600;
    public const uint GL_R8 = 0x8229;
    public const uint GL_RGBA8 = 0x8058;
    public const uint GL_RED = 0x1903;
    public const uint GL_RGBA = 0x1908;
    public const uint GL_BGRA = 0x80E1;
    public const uint GL_UNSIGNED_BYTE = 0x1401;
    public const uint GL_INT = 0x1404;
    public const uint GL_UNSIGNED_INT = 0x1405;
    public const uint GL_FLOAT = 0x1406;
    public const uint GL_UNPACK_ROW_LENGTH = 0x0CF2;
    public const uint GL_UNPACK_ALIGNMENT = 0x0CF5;
    public const uint GL_PACK_ROW_LENGTH = 0x0D02;
    public const uint GL_PACK_ALIGNMENT = 0x0D05;

    // ---- framebuffers ----
    public const uint GL_FRAMEBUFFER = 0x8D40;
    public const uint GL_READ_FRAMEBUFFER = 0x8CA8;
    public const uint GL_DRAW_FRAMEBUFFER = 0x8CA9;
    public const uint GL_COLOR_ATTACHMENT0 = 0x8CE0;
    public const uint GL_FRAMEBUFFER_COMPLETE = 0x8CD5;
    public const uint GL_COLOR = 0x1800;
    public const uint GL_BACK = 0x0405;

    // ---- fixed-function state ----
    public const uint GL_BLEND = 0x0BE2;
    public const uint GL_ONE = 1;
    public const uint GL_ONE_MINUS_SRC_ALPHA = 0x0303;
    public const uint GL_DITHER = 0x0BD0;
    public const uint GL_SCISSOR_TEST = 0x0C11;
    public const uint GL_DEPTH_TEST = 0x0B71;
    public const uint GL_CULL_FACE = 0x0B44;
    public const uint GL_MULTISAMPLE = 0x809D;
    public const uint GL_FRAMEBUFFER_SRGB = 0x8DB9;
    public const uint GL_TRIANGLE_STRIP = 0x0005;

    // ---- buffers ----
    public const uint GL_ARRAY_BUFFER = 0x8892;
    public const uint GL_PIXEL_PACK_BUFFER = 0x88EB;
    public const uint GL_PIXEL_UNPACK_BUFFER = 0x88EC;
    public const uint GL_SHADER_STORAGE_BUFFER = 0x90D2;
    public const uint GL_MAP_READ_BIT = 0x0001;
    public const uint GL_MAP_WRITE_BIT = 0x0002;
    public const uint GL_MAP_PERSISTENT_BIT = 0x0040;
    public const uint GL_MAP_COHERENT_BIT = 0x0080;
    public const uint GL_DYNAMIC_STORAGE_BIT = 0x0100;
    public const uint GL_CLIENT_STORAGE_BIT = 0x0200;

    // ---- shaders and programs ----
    public const uint GL_FRAGMENT_SHADER = 0x8B30;
    public const uint GL_VERTEX_SHADER = 0x8B31;
    public const uint GL_COMPILE_STATUS = 0x8B81;
    public const uint GL_LINK_STATUS = 0x8B82;
    public const uint GL_INFO_LOG_LENGTH = 0x8B84;
    public const uint GL_UNIFORM = 0x92E1;
    public const uint GL_PROGRAM_INPUT = 0x92E3;
    public const uint GL_BUFFER_VARIABLE = 0x92E5;
    public const uint GL_SHADER_STORAGE_BLOCK = 0x92E6;
    public const uint GL_TYPE = 0x92FA;
    public const uint GL_ARRAY_SIZE = 0x92FB;
    public const uint GL_OFFSET = 0x92FC;
    public const uint GL_BUFFER_BINDING = 0x9302;
    public const uint GL_TOP_LEVEL_ARRAY_STRIDE = 0x930D;
    public const uint GL_LOCATION = 0x930E;
    public const uint GL_INVALID_INDEX = 0xFFFFFFFF;
    public const uint GL_FLOAT_VEC2 = 0x8B50;
    public const uint GL_FLOAT_VEC4 = 0x8B52;
    public const uint GL_INT_VEC2 = 0x8B53;
    public const uint GL_INT_VEC4 = 0x8B55;
    public const uint GL_BOOL = 0x8B56;
    public const uint GL_SAMPLER_2D = 0x8B5E;

    // ---- synchronization and queries ----
    public const uint GL_SYNC_GPU_COMMANDS_COMPLETE = 0x9117;
    public const uint GL_SYNC_FLUSH_COMMANDS_BIT = 0x0001;
    public const uint GL_ALREADY_SIGNALED = 0x911A;
    public const uint GL_TIMEOUT_EXPIRED = 0x911B;
    public const uint GL_CONDITION_SATISFIED = 0x911C;
    public const uint GL_WAIT_FAILED = 0x911D;
    public const uint GL_TIMESTAMP = 0x8E28;
    public const uint GL_QUERY_RESULT = 0x8866;

    // ---- debug output (KHR_debug, core in 4.3) ----
    public const uint GL_DEBUG_OUTPUT = 0x92E0;
    public const uint GL_DEBUG_OUTPUT_SYNCHRONOUS = 0x8242;
    public const uint GL_DONT_CARE = 0x1100;
    public const uint GL_DEBUG_SOURCE_API = 0x8246;
    public const uint GL_DEBUG_SOURCE_WINDOW_SYSTEM = 0x8247;
    public const uint GL_DEBUG_SOURCE_SHADER_COMPILER = 0x8248;
    public const uint GL_DEBUG_SOURCE_THIRD_PARTY = 0x8249;
    public const uint GL_DEBUG_SOURCE_APPLICATION = 0x824A;
    public const uint GL_DEBUG_SOURCE_OTHER = 0x824B;
    public const uint GL_DEBUG_TYPE_ERROR = 0x824C;
    public const uint GL_DEBUG_TYPE_DEPRECATED_BEHAVIOR = 0x824D;
    public const uint GL_DEBUG_TYPE_UNDEFINED_BEHAVIOR = 0x824E;
    public const uint GL_DEBUG_TYPE_PORTABILITY = 0x824F;
    public const uint GL_DEBUG_TYPE_PERFORMANCE = 0x8250;
    public const uint GL_DEBUG_TYPE_OTHER = 0x8251;
    public const uint GL_DEBUG_TYPE_MARKER = 0x8268;
    public const uint GL_DEBUG_SEVERITY_HIGH = 0x9146;
    public const uint GL_DEBUG_SEVERITY_MEDIUM = 0x9147;
    public const uint GL_DEBUG_SEVERITY_LOW = 0x9148;
    public const uint GL_DEBUG_SEVERITY_NOTIFICATION = 0x826B;

    private static readonly Lock s_lock = new();
    private static bool s_loaded;

    /// <summary>
    /// Gets every function's address through <paramref name="getProcAddress"/>, once per process; later calls do
    /// nothing. Throws, naming them, when some are missing: the implementation is older than 4.5 core.
    /// </summary>
    public static void Load(Func<string, nint> getProcAddress)
    {
        ArgumentNullException.ThrowIfNull(getProcAddress);
        lock (s_lock)
        {
            if (s_loaded) return;
            List<string>? missing = null;
            nint Get(string name)
            {
                var address = getProcAddress(name);
                if (address == 0) (missing ??= []).Add(name);
                return address;
            }
            LoadFunctions(Get);
            if (missing is not null) throw new EntryPointNotFoundException($"The OpenGL implementation lacks {string.Join(", ", missing)}.");
            s_loaded = true;
        }
    }

    /// <summary>Whether <see cref="Load"/> has got every function.</summary>
    public static bool IsLoaded
    {
        get
        {
            lock (s_lock) return s_loaded;
        }
    }

    /// <summary>The name of a GL error code, for messages.</summary>
    public static string ErrorName(uint error) => error switch
    {
        GL_NO_ERROR => "GL_NO_ERROR",
        GL_INVALID_ENUM => "GL_INVALID_ENUM",
        GL_INVALID_VALUE => "GL_INVALID_VALUE",
        GL_INVALID_OPERATION => "GL_INVALID_OPERATION",
        GL_STACK_OVERFLOW => "GL_STACK_OVERFLOW",
        GL_STACK_UNDERFLOW => "GL_STACK_UNDERFLOW",
        GL_OUT_OF_MEMORY => "GL_OUT_OF_MEMORY",
        GL_INVALID_FRAMEBUFFER_OPERATION => "GL_INVALID_FRAMEBUFFER_OPERATION",
        GL_CONTEXT_LOST => "GL_CONTEXT_LOST",
        _ => $"0x{error:X4}",
    };

    /// <summary>A GL string (<see cref="GL_VERSION"/>, <see cref="GL_RENDERER"/>) of the current context, or an empty one.</summary>
    public static string GetString(uint name) => System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)glGetString(name)) ?? "";

    /// <summary>An integer state of the current context.</summary>
    public static int GetInteger(uint name)
    {
        int value;
        glGetIntegerv(name, &value);
        return value;
    }

    // ---- the functions ----------------------------------------------------------------------------------

    private static delegate* unmanaged<uint> s_glGetError;
    private static delegate* unmanaged<uint, byte*> s_glGetString;
    private static delegate* unmanaged<uint, uint, byte*> s_glGetStringi;
    private static delegate* unmanaged<uint, int*, void> s_glGetIntegerv;
    private static delegate* unmanaged<uint, void> s_glEnable;
    private static delegate* unmanaged<uint, void> s_glDisable;
    private static delegate* unmanaged<uint, uint, void> s_glBlendFunc;
    private static delegate* unmanaged<int, int, int, int, void> s_glViewport;
    private static delegate* unmanaged<uint, int, void> s_glPixelStorei;
    private static delegate* unmanaged<void> s_glFlush;
    private static delegate* unmanaged<void> s_glFinish;
    private static delegate* unmanaged<uint> s_glGetGraphicsResetStatus;

    private static delegate* unmanaged<uint, int, uint*, void> s_glCreateTextures;
    private static delegate* unmanaged<int, uint*, void> s_glDeleteTextures;
    private static delegate* unmanaged<uint, int, uint, int, int, void> s_glTextureStorage2D;
    private static delegate* unmanaged<uint, uint, int, void> s_glTextureParameteri;
    private static delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void> s_glTextureSubImage2D;
    private static delegate* unmanaged<uint, int, int, int, int, int, int, int, uint, uint, int, void*, void> s_glGetTextureSubImage;
    private static delegate* unmanaged<uint, uint, void> s_glBindTextureUnit;

    private static delegate* unmanaged<int, uint*, void> s_glCreateFramebuffers;
    private static delegate* unmanaged<int, uint*, void> s_glDeleteFramebuffers;
    private static delegate* unmanaged<uint, uint, uint, int, void> s_glNamedFramebufferTexture;
    private static delegate* unmanaged<uint, uint, uint> s_glCheckNamedFramebufferStatus;
    private static delegate* unmanaged<uint, uint, void> s_glBindFramebuffer;
    private static delegate* unmanaged<uint, uint, int, float*, void> s_glClearNamedFramebufferfv;
    private static delegate* unmanaged<uint, void> s_glReadBuffer;
    private static delegate* unmanaged<int, int, int, int, uint, uint, void*, void> s_glReadPixels;

    private static delegate* unmanaged<int, uint*, void> s_glCreateBuffers;
    private static delegate* unmanaged<int, uint*, void> s_glDeleteBuffers;
    private static delegate* unmanaged<uint, nint, void*, uint, void> s_glNamedBufferStorage;
    private static delegate* unmanaged<uint, nint, nint, uint, void*> s_glMapNamedBufferRange;
    private static delegate* unmanaged<uint, byte> s_glUnmapNamedBuffer;
    private static delegate* unmanaged<uint, uint, void> s_glBindBuffer;
    private static delegate* unmanaged<uint, uint, uint, nint, nint, void> s_glBindBufferRange;

    private static delegate* unmanaged<int, uint*, void> s_glCreateVertexArrays;
    private static delegate* unmanaged<int, uint*, void> s_glDeleteVertexArrays;
    private static delegate* unmanaged<uint, void> s_glBindVertexArray;
    private static delegate* unmanaged<uint, uint, void> s_glEnableVertexArrayAttrib;
    private static delegate* unmanaged<uint, uint, int, uint, uint, void> s_glVertexArrayAttribIFormat;
    private static delegate* unmanaged<uint, uint, uint, void> s_glVertexArrayAttribBinding;
    private static delegate* unmanaged<uint, uint, uint, void> s_glVertexArrayBindingDivisor;
    private static delegate* unmanaged<uint, uint, uint, nint, int, void> s_glVertexArrayVertexBuffer;

    private static delegate* unmanaged<uint, uint> s_glCreateShader;
    private static delegate* unmanaged<uint, int, byte**, int*, void> s_glShaderSource;
    private static delegate* unmanaged<uint, void> s_glCompileShader;
    private static delegate* unmanaged<uint, uint, int*, void> s_glGetShaderiv;
    private static delegate* unmanaged<uint, int, int*, byte*, void> s_glGetShaderInfoLog;
    private static delegate* unmanaged<uint, void> s_glDeleteShader;
    private static delegate* unmanaged<uint> s_glCreateProgram;
    private static delegate* unmanaged<uint, uint, void> s_glAttachShader;
    private static delegate* unmanaged<uint, uint, void> s_glDetachShader;
    private static delegate* unmanaged<uint, void> s_glLinkProgram;
    private static delegate* unmanaged<uint, uint, int*, void> s_glGetProgramiv;
    private static delegate* unmanaged<uint, int, int*, byte*, void> s_glGetProgramInfoLog;
    private static delegate* unmanaged<uint, void> s_glDeleteProgram;
    private static delegate* unmanaged<uint, void> s_glUseProgram;
    private static delegate* unmanaged<uint, int, float, float, void> s_glProgramUniform2f;
    private static delegate* unmanaged<uint, int, uint, void> s_glProgramUniform1ui;
    private static delegate* unmanaged<uint, int, int, void> s_glProgramUniform1i;
    private static delegate* unmanaged<uint, int, float, void> s_glProgramUniform1f;
    private static delegate* unmanaged<uint, uint, byte*, uint> s_glGetProgramResourceIndex;
    private static delegate* unmanaged<uint, uint, uint, int, uint*, int, int*, int*, void> s_glGetProgramResourceiv;
    private static delegate* unmanaged<uint, uint, byte*, int> s_glGetProgramResourceLocation;

    private static delegate* unmanaged<uint, int, int, int, uint, void> s_glDrawArraysInstancedBaseInstance;

    private static delegate* unmanaged<uint, uint, nint> s_glFenceSync;
    private static delegate* unmanaged<nint, uint, ulong, uint> s_glClientWaitSync;
    private static delegate* unmanaged<nint, void> s_glDeleteSync;
    private static delegate* unmanaged<uint, int, uint*, void> s_glCreateQueries;
    private static delegate* unmanaged<int, uint*, void> s_glDeleteQueries;
    private static delegate* unmanaged<uint, uint, void> s_glQueryCounter;
    private static delegate* unmanaged<uint, uint, ulong*, void> s_glGetQueryObjectui64v;

    private static delegate* unmanaged<delegate* unmanaged<uint, uint, uint, uint, int, byte*, void*, void>, void*, void> s_glDebugMessageCallback;
    private static delegate* unmanaged<uint, uint, uint, int, uint*, byte, void> s_glDebugMessageControl;
    private static delegate* unmanaged<uint, uint, uint, uint, int, byte*, void> s_glDebugMessageInsert;

    private static void LoadFunctions(Func<string, nint> get)
    {
        s_glGetError = (delegate* unmanaged<uint>)get("glGetError");
        s_glGetString = (delegate* unmanaged<uint, byte*>)get("glGetString");
        s_glGetStringi = (delegate* unmanaged<uint, uint, byte*>)get("glGetStringi");
        s_glGetIntegerv = (delegate* unmanaged<uint, int*, void>)get("glGetIntegerv");
        s_glEnable = (delegate* unmanaged<uint, void>)get("glEnable");
        s_glDisable = (delegate* unmanaged<uint, void>)get("glDisable");
        s_glBlendFunc = (delegate* unmanaged<uint, uint, void>)get("glBlendFunc");
        s_glViewport = (delegate* unmanaged<int, int, int, int, void>)get("glViewport");
        s_glPixelStorei = (delegate* unmanaged<uint, int, void>)get("glPixelStorei");
        s_glFlush = (delegate* unmanaged<void>)get("glFlush");
        s_glFinish = (delegate* unmanaged<void>)get("glFinish");
        s_glGetGraphicsResetStatus = (delegate* unmanaged<uint>)get("glGetGraphicsResetStatus");

        s_glCreateTextures = (delegate* unmanaged<uint, int, uint*, void>)get("glCreateTextures");
        s_glDeleteTextures = (delegate* unmanaged<int, uint*, void>)get("glDeleteTextures");
        s_glTextureStorage2D = (delegate* unmanaged<uint, int, uint, int, int, void>)get("glTextureStorage2D");
        s_glTextureParameteri = (delegate* unmanaged<uint, uint, int, void>)get("glTextureParameteri");
        s_glTextureSubImage2D = (delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void>)get("glTextureSubImage2D");
        s_glGetTextureSubImage = (delegate* unmanaged<uint, int, int, int, int, int, int, int, uint, uint, int, void*, void>)get("glGetTextureSubImage");
        s_glBindTextureUnit = (delegate* unmanaged<uint, uint, void>)get("glBindTextureUnit");

        s_glCreateFramebuffers = (delegate* unmanaged<int, uint*, void>)get("glCreateFramebuffers");
        s_glDeleteFramebuffers = (delegate* unmanaged<int, uint*, void>)get("glDeleteFramebuffers");
        s_glNamedFramebufferTexture = (delegate* unmanaged<uint, uint, uint, int, void>)get("glNamedFramebufferTexture");
        s_glCheckNamedFramebufferStatus = (delegate* unmanaged<uint, uint, uint>)get("glCheckNamedFramebufferStatus");
        s_glBindFramebuffer = (delegate* unmanaged<uint, uint, void>)get("glBindFramebuffer");
        s_glClearNamedFramebufferfv = (delegate* unmanaged<uint, uint, int, float*, void>)get("glClearNamedFramebufferfv");
        s_glReadBuffer = (delegate* unmanaged<uint, void>)get("glReadBuffer");
        s_glReadPixels = (delegate* unmanaged<int, int, int, int, uint, uint, void*, void>)get("glReadPixels");

        s_glCreateBuffers = (delegate* unmanaged<int, uint*, void>)get("glCreateBuffers");
        s_glDeleteBuffers = (delegate* unmanaged<int, uint*, void>)get("glDeleteBuffers");
        s_glNamedBufferStorage = (delegate* unmanaged<uint, nint, void*, uint, void>)get("glNamedBufferStorage");
        s_glMapNamedBufferRange = (delegate* unmanaged<uint, nint, nint, uint, void*>)get("glMapNamedBufferRange");
        s_glUnmapNamedBuffer = (delegate* unmanaged<uint, byte>)get("glUnmapNamedBuffer");
        s_glBindBuffer = (delegate* unmanaged<uint, uint, void>)get("glBindBuffer");
        s_glBindBufferRange = (delegate* unmanaged<uint, uint, uint, nint, nint, void>)get("glBindBufferRange");

        s_glCreateVertexArrays = (delegate* unmanaged<int, uint*, void>)get("glCreateVertexArrays");
        s_glDeleteVertexArrays = (delegate* unmanaged<int, uint*, void>)get("glDeleteVertexArrays");
        s_glBindVertexArray = (delegate* unmanaged<uint, void>)get("glBindVertexArray");
        s_glEnableVertexArrayAttrib = (delegate* unmanaged<uint, uint, void>)get("glEnableVertexArrayAttrib");
        s_glVertexArrayAttribIFormat = (delegate* unmanaged<uint, uint, int, uint, uint, void>)get("glVertexArrayAttribIFormat");
        s_glVertexArrayAttribBinding = (delegate* unmanaged<uint, uint, uint, void>)get("glVertexArrayAttribBinding");
        s_glVertexArrayBindingDivisor = (delegate* unmanaged<uint, uint, uint, void>)get("glVertexArrayBindingDivisor");
        s_glVertexArrayVertexBuffer = (delegate* unmanaged<uint, uint, uint, nint, int, void>)get("glVertexArrayVertexBuffer");

        s_glCreateShader = (delegate* unmanaged<uint, uint>)get("glCreateShader");
        s_glShaderSource = (delegate* unmanaged<uint, int, byte**, int*, void>)get("glShaderSource");
        s_glCompileShader = (delegate* unmanaged<uint, void>)get("glCompileShader");
        s_glGetShaderiv = (delegate* unmanaged<uint, uint, int*, void>)get("glGetShaderiv");
        s_glGetShaderInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)get("glGetShaderInfoLog");
        s_glDeleteShader = (delegate* unmanaged<uint, void>)get("glDeleteShader");
        s_glCreateProgram = (delegate* unmanaged<uint>)get("glCreateProgram");
        s_glAttachShader = (delegate* unmanaged<uint, uint, void>)get("glAttachShader");
        s_glDetachShader = (delegate* unmanaged<uint, uint, void>)get("glDetachShader");
        s_glLinkProgram = (delegate* unmanaged<uint, void>)get("glLinkProgram");
        s_glGetProgramiv = (delegate* unmanaged<uint, uint, int*, void>)get("glGetProgramiv");
        s_glGetProgramInfoLog = (delegate* unmanaged<uint, int, int*, byte*, void>)get("glGetProgramInfoLog");
        s_glDeleteProgram = (delegate* unmanaged<uint, void>)get("glDeleteProgram");
        s_glUseProgram = (delegate* unmanaged<uint, void>)get("glUseProgram");
        s_glProgramUniform2f = (delegate* unmanaged<uint, int, float, float, void>)get("glProgramUniform2f");
        s_glProgramUniform1ui = (delegate* unmanaged<uint, int, uint, void>)get("glProgramUniform1ui");
        s_glProgramUniform1i = (delegate* unmanaged<uint, int, int, void>)get("glProgramUniform1i");
        s_glProgramUniform1f = (delegate* unmanaged<uint, int, float, void>)get("glProgramUniform1f");
        s_glGetProgramResourceIndex = (delegate* unmanaged<uint, uint, byte*, uint>)get("glGetProgramResourceIndex");
        s_glGetProgramResourceiv = (delegate* unmanaged<uint, uint, uint, int, uint*, int, int*, int*, void>)get("glGetProgramResourceiv");
        s_glGetProgramResourceLocation = (delegate* unmanaged<uint, uint, byte*, int>)get("glGetProgramResourceLocation");

        s_glDrawArraysInstancedBaseInstance = (delegate* unmanaged<uint, int, int, int, uint, void>)get("glDrawArraysInstancedBaseInstance");

        s_glFenceSync = (delegate* unmanaged<uint, uint, nint>)get("glFenceSync");
        s_glClientWaitSync = (delegate* unmanaged<nint, uint, ulong, uint>)get("glClientWaitSync");
        s_glDeleteSync = (delegate* unmanaged<nint, void>)get("glDeleteSync");
        s_glCreateQueries = (delegate* unmanaged<uint, int, uint*, void>)get("glCreateQueries");
        s_glDeleteQueries = (delegate* unmanaged<int, uint*, void>)get("glDeleteQueries");
        s_glQueryCounter = (delegate* unmanaged<uint, uint, void>)get("glQueryCounter");
        s_glGetQueryObjectui64v = (delegate* unmanaged<uint, uint, ulong*, void>)get("glGetQueryObjectui64v");

        s_glDebugMessageCallback = (delegate* unmanaged<delegate* unmanaged<uint, uint, uint, uint, int, byte*, void*, void>, void*, void>)get("glDebugMessageCallback");
        s_glDebugMessageControl = (delegate* unmanaged<uint, uint, uint, int, uint*, byte, void>)get("glDebugMessageControl");
        s_glDebugMessageInsert = (delegate* unmanaged<uint, uint, uint, uint, int, byte*, void>)get("glDebugMessageInsert");
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static uint glGetError() => s_glGetError();
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static byte* glGetString(uint name) => s_glGetString(name);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static byte* glGetStringi(uint name, uint index) => s_glGetStringi(name, index);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glGetIntegerv(uint name, int* data) => s_glGetIntegerv(name, data);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glEnable(uint cap) => s_glEnable(cap);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glDisable(uint cap) => s_glDisable(cap);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glBlendFunc(uint source, uint destination) => s_glBlendFunc(source, destination);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glViewport(int x, int y, int width, int height) => s_glViewport(x, y, width, height);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glPixelStorei(uint name, int value) => s_glPixelStorei(name, value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glFlush() => s_glFlush();
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glFinish() => s_glFinish();
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static uint glGetGraphicsResetStatus() => s_glGetGraphicsResetStatus();

    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glCreateTextures(uint target, int count, uint* textures) => s_glCreateTextures(target, count, textures);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glDeleteTextures(int count, uint* textures) => s_glDeleteTextures(count, textures);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glTextureStorage2D(uint texture, int levels, uint format, int width, int height) => s_glTextureStorage2D(texture, levels, format, width, height);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glTextureParameteri(uint texture, uint name, int value) => s_glTextureParameteri(texture, name, value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void glTextureSubImage2D(uint texture, int level, int x, int y, int width, int height, uint format, uint type, void* pixels) =>
        s_glTextureSubImage2D(texture, level, x, y, width, height, format, type, pixels);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void glGetTextureSubImage(uint texture, int level, int x, int y, int z, int width, int height, int depth, uint format, uint type, int size, void* pixels) =>
        s_glGetTextureSubImage(texture, level, x, y, z, width, height, depth, format, type, size, pixels);

    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glBindTextureUnit(uint unit, uint texture) => s_glBindTextureUnit(unit, texture);

    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glCreateFramebuffers(int count, uint* framebuffers) => s_glCreateFramebuffers(count, framebuffers);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glDeleteFramebuffers(int count, uint* framebuffers) => s_glDeleteFramebuffers(count, framebuffers);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glNamedFramebufferTexture(uint framebuffer, uint attachment, uint texture, int level) => s_glNamedFramebufferTexture(framebuffer, attachment, texture, level);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static uint glCheckNamedFramebufferStatus(uint framebuffer, uint target) => s_glCheckNamedFramebufferStatus(framebuffer, target);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glBindFramebuffer(uint target, uint framebuffer) => s_glBindFramebuffer(target, framebuffer);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glClearNamedFramebufferfv(uint framebuffer, uint buffer, int drawBuffer, float* value) => s_glClearNamedFramebufferfv(framebuffer, buffer, drawBuffer, value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glReadBuffer(uint source) => s_glReadBuffer(source);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void glReadPixels(int x, int y, int width, int height, uint format, uint type, void* pixels) => s_glReadPixels(x, y, width, height, format, type, pixels);

    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glCreateBuffers(int count, uint* buffers) => s_glCreateBuffers(count, buffers);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glDeleteBuffers(int count, uint* buffers) => s_glDeleteBuffers(count, buffers);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glNamedBufferStorage(uint buffer, nint size, void* data, uint flags) => s_glNamedBufferStorage(buffer, size, data, flags);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void* glMapNamedBufferRange(uint buffer, nint offset, nint length, uint access) => s_glMapNamedBufferRange(buffer, offset, length, access);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static byte glUnmapNamedBuffer(uint buffer) => s_glUnmapNamedBuffer(buffer);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glBindBuffer(uint target, uint buffer) => s_glBindBuffer(target, buffer);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glBindBufferRange(uint target, uint index, uint buffer, nint offset, nint size) => s_glBindBufferRange(target, index, buffer, offset, size);

    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glCreateVertexArrays(int count, uint* arrays) => s_glCreateVertexArrays(count, arrays);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glDeleteVertexArrays(int count, uint* arrays) => s_glDeleteVertexArrays(count, arrays);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glBindVertexArray(uint array) => s_glBindVertexArray(array);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glEnableVertexArrayAttrib(uint array, uint index) => s_glEnableVertexArrayAttrib(array, index);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glVertexArrayAttribIFormat(uint array, uint index, int size, uint type, uint offset) => s_glVertexArrayAttribIFormat(array, index, size, type, offset);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glVertexArrayAttribBinding(uint array, uint index, uint binding) => s_glVertexArrayAttribBinding(array, index, binding);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glVertexArrayBindingDivisor(uint array, uint binding, uint divisor) => s_glVertexArrayBindingDivisor(array, binding, divisor);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glVertexArrayVertexBuffer(uint array, uint binding, uint buffer, nint offset, int stride) => s_glVertexArrayVertexBuffer(array, binding, buffer, offset, stride);

    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static uint glCreateShader(uint type) => s_glCreateShader(type);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glShaderSource(uint shader, int count, byte** sources, int* lengths) => s_glShaderSource(shader, count, sources, lengths);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glCompileShader(uint shader) => s_glCompileShader(shader);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glGetShaderiv(uint shader, uint name, int* value) => s_glGetShaderiv(shader, name, value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glGetShaderInfoLog(uint shader, int size, int* length, byte* log) => s_glGetShaderInfoLog(shader, size, length, log);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glDeleteShader(uint shader) => s_glDeleteShader(shader);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static uint glCreateProgram() => s_glCreateProgram();
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glAttachShader(uint program, uint shader) => s_glAttachShader(program, shader);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glDetachShader(uint program, uint shader) => s_glDetachShader(program, shader);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glLinkProgram(uint program) => s_glLinkProgram(program);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glGetProgramiv(uint program, uint name, int* value) => s_glGetProgramiv(program, name, value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glGetProgramInfoLog(uint program, int size, int* length, byte* log) => s_glGetProgramInfoLog(program, size, length, log);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glDeleteProgram(uint program) => s_glDeleteProgram(program);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glUseProgram(uint program) => s_glUseProgram(program);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glProgramUniform2f(uint program, int location, float x, float y) => s_glProgramUniform2f(program, location, x, y);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glProgramUniform1ui(uint program, int location, uint value) => s_glProgramUniform1ui(program, location, value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glProgramUniform1i(uint program, int location, int value) => s_glProgramUniform1i(program, location, value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glProgramUniform1f(uint program, int location, float value) => s_glProgramUniform1f(program, location, value);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static uint glGetProgramResourceIndex(uint program, uint programInterface, byte* name) => s_glGetProgramResourceIndex(program, programInterface, name);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void glGetProgramResourceiv(uint program, uint programInterface, uint index, int propertyCount, uint* properties, int size, int* length, int* values) =>
        s_glGetProgramResourceiv(program, programInterface, index, propertyCount, properties, size, length, values);

    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int glGetProgramResourceLocation(uint program, uint programInterface, byte* name) => s_glGetProgramResourceLocation(program, programInterface, name);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void glDrawArraysInstancedBaseInstance(uint mode, int first, int count, int instanceCount, uint baseInstance) =>
        s_glDrawArraysInstancedBaseInstance(mode, first, count, instanceCount, baseInstance);

    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static nint glFenceSync(uint condition, uint flags) => s_glFenceSync(condition, flags);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static uint glClientWaitSync(nint sync, uint flags, ulong timeout) => s_glClientWaitSync(sync, flags, timeout);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glDeleteSync(nint sync) => s_glDeleteSync(sync);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glCreateQueries(uint target, int count, uint* queries) => s_glCreateQueries(target, count, queries);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glDeleteQueries(int count, uint* queries) => s_glDeleteQueries(count, queries);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glQueryCounter(uint query, uint target) => s_glQueryCounter(query, target);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static void glGetQueryObjectui64v(uint query, uint name, ulong* value) => s_glGetQueryObjectui64v(query, name, value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void glDebugMessageCallback(delegate* unmanaged<uint, uint, uint, uint, int, byte*, void*, void> callback, void* userParameter) =>
        s_glDebugMessageCallback(callback, userParameter);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void glDebugMessageControl(uint source, uint type, uint severity, int count, uint* ids, byte enabled) =>
        s_glDebugMessageControl(source, type, severity, count, ids, enabled);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void glDebugMessageInsert(uint source, uint type, uint id, uint severity, int length, byte* message) =>
        s_glDebugMessageInsert(source, type, id, severity, length, message);
}
