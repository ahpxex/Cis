using System.Runtime.InteropServices;
using System.Text;

namespace Cis.Interop.Linux;

/// <summary>
/// EGL 1.5 through <c>libEGL.so.1</c>, the dispatch library of glvnd that every current Linux GL stack installs (Mesa's
/// drivers and NVIDIA's are vendors behind it). It makes the displays, contexts and surfaces the OpenGL renderer draws
/// with, and gives the addresses of the GL functions (<see cref="GL"/>), which glvnd's are valid in every context.
/// </summary>
/// <remarks>
/// The raw functions keep their C names, to be looked up against the Khronos headers. Handles (displays, contexts,
/// configs, surfaces, devices) are opaque pointers; <c>EGLBoolean</c> is a 32-bit int, nonzero for true; attribute
/// lists are 32-bit (<c>EGLint</c>) for configs, contexts and window surfaces made with the 1.4-style calls, and
/// pointer-sized (<c>EGLAttrib</c>) for the 1.5 calls that take <c>EGLAttrib</c>, each ending with <see cref="EGL_NONE"/>.
/// </remarks>
internal static unsafe partial class Egl
{
    private const string Library = "libEGL.so.1";

    // ---- errors (eglGetError) ----
    public const int EGL_SUCCESS = 0x3000;
    public const int EGL_NOT_INITIALIZED = 0x3001;
    public const int EGL_BAD_ACCESS = 0x3002;
    public const int EGL_BAD_ALLOC = 0x3003;
    public const int EGL_BAD_ATTRIBUTE = 0x3004;
    public const int EGL_BAD_CONFIG = 0x3005;
    public const int EGL_BAD_CONTEXT = 0x3006;
    public const int EGL_BAD_CURRENT_SURFACE = 0x3007;
    public const int EGL_BAD_DISPLAY = 0x3008;
    public const int EGL_BAD_MATCH = 0x3009;
    public const int EGL_BAD_NATIVE_PIXMAP = 0x300A;
    public const int EGL_BAD_NATIVE_WINDOW = 0x300B;
    public const int EGL_BAD_PARAMETER = 0x300C;
    public const int EGL_BAD_SURFACE = 0x300D;
    public const int EGL_CONTEXT_LOST = 0x300E;

    // ---- config attributes ----
    public const int EGL_ALPHA_SIZE = 0x3021;
    public const int EGL_BLUE_SIZE = 0x3022;
    public const int EGL_GREEN_SIZE = 0x3023;
    public const int EGL_RED_SIZE = 0x3024;
    public const int EGL_DEPTH_SIZE = 0x3025;
    public const int EGL_STENCIL_SIZE = 0x3026;
    public const int EGL_CONFIG_ID = 0x3028;
    public const int EGL_SAMPLES = 0x3031;
    public const int EGL_SAMPLE_BUFFERS = 0x3032;
    public const int EGL_SURFACE_TYPE = 0x3033;
    public const int EGL_NONE = 0x3038;
    public const int EGL_COLOR_BUFFER_TYPE = 0x303F;
    public const int EGL_RENDERABLE_TYPE = 0x3040;
    public const int EGL_CONFORMANT = 0x3042;
    public const int EGL_RGB_BUFFER = 0x308E;
    public const int EGL_DONT_CARE = -1;

    // EGL_SURFACE_TYPE and EGL_RENDERABLE_TYPE bits.
    public const int EGL_PBUFFER_BIT = 0x0001;
    public const int EGL_WINDOW_BIT = 0x0004;
    public const int EGL_OPENGL_BIT = 0x0008;

    // ---- strings (eglQueryString) ----
    public const int EGL_VENDOR = 0x3053;
    public const int EGL_VERSION = 0x3054;
    public const int EGL_EXTENSIONS = 0x3055;
    public const int EGL_CLIENT_APIS = 0x308D;

    // ---- surfaces ----
    public const int EGL_HEIGHT = 0x3056;
    public const int EGL_WIDTH = 0x3057;
    public const int EGL_DRAW = 0x3059;
    public const int EGL_READ = 0x305A;
    public const int EGL_RENDER_BUFFER = 0x3086;
    public const int EGL_BACK_BUFFER = 0x3084;
    public const int EGL_GL_COLORSPACE = 0x309D;
    public const int EGL_GL_COLORSPACE_LINEAR = 0x308A;

    // ---- client APIs (eglBindAPI) ----
    public const int EGL_OPENGL_ES_API = 0x30A0;
    public const int EGL_OPENGL_API = 0x30A2;

    // ---- contexts (EGL 1.5, the same values as EGL_KHR_create_context's) ----
    public const int EGL_CONTEXT_MAJOR_VERSION = 0x3098;
    public const int EGL_CONTEXT_MINOR_VERSION = 0x30FB;
    public const int EGL_CONTEXT_OPENGL_PROFILE_MASK = 0x30FD;
    public const int EGL_CONTEXT_OPENGL_CORE_PROFILE_BIT = 0x0001;
    public const int EGL_CONTEXT_OPENGL_DEBUG = 0x31B0;
    public const int EGL_CONTEXT_OPENGL_RESET_NOTIFICATION_STRATEGY = 0x31BD;
    public const int EGL_NO_RESET_NOTIFICATION = 0x31BE;
    public const int EGL_LOSE_CONTEXT_ON_RESET = 0x31BF;

    // ---- platforms (eglGetPlatformDisplay) ----
    public const int EGL_PLATFORM_DEVICE_EXT = 0x313F;
    public const int EGL_PLATFORM_WAYLAND_KHR = 0x31D8;
    public const int EGL_PLATFORM_SURFACELESS_MESA = 0x31DD;

    public const int EGL_FALSE = 0;
    public const int EGL_TRUE = 1;

    [LibraryImport(Library)]
    public static partial int eglGetError();

    [LibraryImport(Library)]
    public static partial nint eglGetPlatformDisplay(int platform, nint nativeDisplay, nint* attribs);

    [LibraryImport(Library)]
    public static partial int eglInitialize(nint display, int* major, int* minor);

    [LibraryImport(Library)]
    public static partial int eglTerminate(nint display);

    [LibraryImport(Library)]
    public static partial byte* eglQueryString(nint display, int name);

    [LibraryImport(Library)]
    public static partial int eglBindAPI(int api);

    [LibraryImport(Library)]
    public static partial int eglQueryAPI();

    [LibraryImport(Library)]
    public static partial int eglChooseConfig(nint display, int* attribs, nint* configs, int configSize, int* count);

    [LibraryImport(Library)]
    public static partial int eglGetConfigAttrib(nint display, nint config, int attribute, int* value);

    [LibraryImport(Library)]
    public static partial nint eglCreateContext(nint display, nint config, nint shareContext, int* attribs);

    [LibraryImport(Library)]
    public static partial int eglDestroyContext(nint display, nint context);

    [LibraryImport(Library)]
    public static partial int eglMakeCurrent(nint display, nint draw, nint read, nint context);

    [LibraryImport(Library)]
    public static partial nint eglGetCurrentContext();

    [LibraryImport(Library)]
    public static partial nint eglGetCurrentDisplay();

    [LibraryImport(Library)]
    public static partial nint eglGetCurrentSurface(int readDraw);

    [LibraryImport(Library)]
    public static partial nint eglCreatePlatformWindowSurface(nint display, nint config, nint nativeWindow, nint* attribs);

    [LibraryImport(Library)]
    public static partial nint eglCreatePbufferSurface(nint display, nint config, int* attribs);

    [LibraryImport(Library)]
    public static partial int eglDestroySurface(nint display, nint surface);

    [LibraryImport(Library)]
    public static partial int eglQuerySurface(nint display, nint surface, int attribute, int* value);

    [LibraryImport(Library)]
    public static partial int eglSwapBuffers(nint display, nint surface);

    [LibraryImport(Library)]
    public static partial int eglSwapInterval(nint display, int interval);

    [LibraryImport(Library)]
    public static partial nint eglGetProcAddress(byte* name);

    [LibraryImport(Library)]
    public static partial int eglReleaseThread();

    /// <summary>The address of an EGL or GL function by name, or 0 where the implementation has none.</summary>
    public static nint GetProcAddress(string name)
    {
        Span<byte> bytes = stackalloc byte[256];
        var length = Encoding.ASCII.GetBytes(name, bytes);
        bytes[length] = 0;
        fixed (byte* text = bytes) return eglGetProcAddress(text);
    }

    // ---- EGL_EXT_device_enumeration and EGL_EXT_device_query, reached through eglGetProcAddress ----

    /// <summary>The devices EGL can make displays on (EGL_EXT_device_enumeration); empty where it can't tell.</summary>
    public static nint[] QueryDevices()
    {
        var query = (delegate* unmanaged<int, nint*, int*, int>)GetProcAddress("eglQueryDevicesEXT");
        if (query == null) return [];
        int count;
        if (query(0, null, &count) == EGL_FALSE || count <= 0) return [];
        var devices = new nint[count];
        fixed (nint* list = devices)
        {
            if (query(count, list, &count) == EGL_FALSE) return [];
        }
        return devices.AsSpan(0, count).ToArray();
    }

    /// <summary>A device's string (<see cref="EGL_EXTENSIONS"/>), or null where the implementation can't tell it.</summary>
    public static string? QueryDeviceString(nint device, int name)
    {
        var query = (delegate* unmanaged<nint, int, byte*>)GetProcAddress("eglQueryDeviceStringEXT");
        return query == null ? null : Marshal.PtrToStringUTF8((nint)query(device, name));
    }

    /// <summary>The display's string (or, for <see cref="EGL_NO_DISPLAY"/>, the client's), or null.</summary>
    public static string? QueryString(nint display, int name) => Marshal.PtrToStringUTF8((nint)eglQueryString(display, name));

    /// <summary>EGL_NO_DISPLAY, EGL_NO_CONTEXT, EGL_NO_SURFACE and EGL_NO_CONFIG_KHR are all null pointers.</summary>
    public const nint EGL_NO_DISPLAY = 0;

    /// <inheritdoc cref="EGL_NO_DISPLAY"/>
    public const nint EGL_NO_CONTEXT = 0;

    /// <inheritdoc cref="EGL_NO_DISPLAY"/>
    public const nint EGL_NO_SURFACE = 0;

    /// <summary>Whether an extension string (space-separated names) holds <paramref name="extension"/> exactly.</summary>
    public static bool HasExtension(string? extensions, string extension)
    {
        if (extensions is null) return false;
        foreach (var range in extensions.AsSpan().Split(' '))
        {
            if (extensions.AsSpan(range).SequenceEqual(extension)) return true;
        }
        return false;
    }

    /// <summary>The name of an EGL error code, for messages.</summary>
    public static string ErrorName(int error) => error switch
    {
        EGL_SUCCESS => "EGL_SUCCESS",
        EGL_NOT_INITIALIZED => "EGL_NOT_INITIALIZED",
        EGL_BAD_ACCESS => "EGL_BAD_ACCESS",
        EGL_BAD_ALLOC => "EGL_BAD_ALLOC",
        EGL_BAD_ATTRIBUTE => "EGL_BAD_ATTRIBUTE",
        EGL_BAD_CONFIG => "EGL_BAD_CONFIG",
        EGL_BAD_CONTEXT => "EGL_BAD_CONTEXT",
        EGL_BAD_CURRENT_SURFACE => "EGL_BAD_CURRENT_SURFACE",
        EGL_BAD_DISPLAY => "EGL_BAD_DISPLAY",
        EGL_BAD_MATCH => "EGL_BAD_MATCH",
        EGL_BAD_NATIVE_PIXMAP => "EGL_BAD_NATIVE_PIXMAP",
        EGL_BAD_NATIVE_WINDOW => "EGL_BAD_NATIVE_WINDOW",
        EGL_BAD_PARAMETER => "EGL_BAD_PARAMETER",
        EGL_BAD_SURFACE => "EGL_BAD_SURFACE",
        EGL_CONTEXT_LOST => "EGL_CONTEXT_LOST",
        _ => $"0x{error:X4}",
    };

    /// <summary>An exception naming the call that failed and the error EGL reports for it.</summary>
    public static EglException Failure(string call)
    {
        var error = eglGetError();
        return new EglException($"{call} failed: {ErrorName(error)}.", error);
    }
}

/// <summary>An EGL call failed; <see cref="Error"/> is what <c>eglGetError</c> said.</summary>
internal sealed class EglException : Exception
{
    public EglException()
    {
    }

    public EglException(string message)
        : base(message)
    {
    }

    public EglException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public EglException(string message, int error)
        : base(message) => Error = error;

    /// <summary>The EGL error code, or 0 when none was given.</summary>
    public int Error { get; }
}
