using Cis.Interop.Linux;

namespace Cis.Rendering.OpenGL;

/// <summary>
/// An initialized EGL display shared by every renderer made on the same platform and native display, counted so that
/// the last renderer to let go of it terminates it, and keeping the contexts its renderers are done with for the next
/// ones (<see cref="GLContext"/>) until then.
/// </summary>
/// <remarks>
/// <para>
/// EGL gives one display per platform and native display, and <c>eglTerminate</c> ends it for everyone at once, so
/// renderers can't each initialize and terminate their own. A Wayland display must be terminated before the platform
/// disconnects its <c>wl_display</c> (EGL keeps proxies on it), which holds as long as the platform disposes its
/// renderers first; the offscreen displays (<see cref="OffscreenCandidates"/>) live while any renderer uses them.
/// </para>
/// <para>
/// Offscreen rendering asks for Mesa's surfaceless platform first (<c>EGL_MESA_platform_surfaceless</c>: no window
/// system at all, every Mesa driver including llvmpipe), then the device platform (<c>EGL_EXT_platform_device</c>, which
/// NVIDIA's driver offers), hardware devices before software ones.
/// </para>
/// </remarks>
internal sealed class EglDisplay
{
    private static readonly Lock s_lock = new();
    private static readonly List<EglDisplay> s_open = new();

    private readonly List<GLContext> _idle = new();
    private int _references;

    private EglDisplay(int platform, nint native, nint handle, int major, int minor, string? extensions)
    {
        Platform = platform;
        Native = native;
        Handle = handle;
        Version = new Version(major, minor);
        Extensions = extensions ?? "";
    }

    /// <summary>The EGL platform the display is on (<c>EGL_PLATFORM_*</c>).</summary>
    public int Platform { get; }

    /// <summary>The native display (a <c>wl_display*</c>, an <c>EGLDeviceEXT</c>) or 0.</summary>
    public nint Native { get; }

    /// <summary>The <c>EGLDisplay</c>.</summary>
    public nint Handle { get; }

    /// <summary>The EGL version the display implements.</summary>
    public Version Version { get; }

    /// <summary>The display's extensions, space-separated.</summary>
    public string Extensions { get; }

    public bool Has(string extension) => Egl.HasExtension(Extensions, extension);

    /// <summary>The platform's name, for messages.</summary>
    public string PlatformName => Platform switch
    {
        Egl.EGL_PLATFORM_SURFACELESS_MESA => "surfaceless",
        Egl.EGL_PLATFORM_DEVICE_EXT => "device",
        Egl.EGL_PLATFORM_WAYLAND_KHR => "Wayland",
        _ => $"0x{Platform:X}",
    };

    /// <summary>
    /// The display on <paramref name="platform"/> for <paramref name="native"/>, initialized and counted as used once
    /// more; null when EGL has none or can't initialize it. Each successful call is matched by a <see cref="Release"/>.
    /// </summary>
    public static EglDisplay? Acquire(int platform, nint native)
    {
        lock (s_lock)
        {
            foreach (var open in s_open)
            {
                if (open.Platform != platform || open.Native != native) continue;
                open._references++;
                return open;
            }
            unsafe
            {
                var handle = Egl.eglGetPlatformDisplay(platform, native, null);
                if (handle == Egl.EGL_NO_DISPLAY) return null;
                int major, minor;
                if (Egl.eglInitialize(handle, &major, &minor) == Egl.EGL_FALSE) return null;
                var display = new EglDisplay(platform, native, handle, major, minor, Egl.QueryString(handle, Egl.EGL_EXTENSIONS)) { _references = 1 };
                s_open.Add(display);
                return display;
            }
        }
    }

    /// <summary>
    /// Counts one use fewer; when none is left, destroys the idle contexts and terminates the display, as no renderer
    /// is left to want them and the native display may go away.
    /// </summary>
    public void Release()
    {
        lock (s_lock)
        {
            if (--_references > 0) return;
            s_open.Remove(this);
            foreach (var context in _idle) context.Destroy();
            _idle.Clear();
            _ = Egl.eglTerminate(Handle);
        }
    }

    /// <summary>
    /// An idle context of this display's made with <paramref name="config"/> and, for tests, as a debug context
    /// (<paramref name="debug"/>), taken out of the idle ones for a renderer; null when there is none.
    /// </summary>
    public GLContext? TakeIdleContext(nint config, bool debug)
    {
        lock (s_lock)
        {
            // The one kept last, whose memory was touched most recently.
            for (var i = _idle.Count - 1; i >= 0; i--)
            {
                var context = _idle[i];
                if (context.Config != config || context.IsDebug != debug) continue;
                _idle.RemoveAt(i);
                return context;
            }
            return null;
        }
    }

    /// <summary>
    /// Keeps <paramref name="context"/>, which a renderer is done with and which is current nowhere, for the next
    /// renderer on this display. The caller still holds the display.
    /// </summary>
    public void KeepIdleContext(GLContext context)
    {
        lock (s_lock)
        {
            if (_references <= 0) throw new InvalidOperationException("An idle context was given to a display nothing holds.");
            _idle.Add(context);
        }
    }

    /// <summary>
    /// The platforms and native displays to try for offscreen rendering, best first (see the remarks); empty when EGL
    /// has no platform without a window system, or no EGL is installed.
    /// </summary>
    public static List<(int Platform, nint Native)> OffscreenCandidates()
    {
        var candidates = new List<(int Platform, nint Native)>();
        string? client;
        try
        {
            // Client extensions are asked of no display; an EGL older than 1.5 without EGL_EXT_client_extensions gives null.
            client = Egl.QueryString(Egl.EGL_NO_DISPLAY, Egl.EGL_EXTENSIONS);
        }
        catch (DllNotFoundException)
        {
            return candidates;
        }
        if (Egl.HasExtension(client, "EGL_MESA_platform_surfaceless")) candidates.Add((Egl.EGL_PLATFORM_SURFACELESS_MESA, 0));
        if (Egl.HasExtension(client, "EGL_EXT_platform_device") && Egl.HasExtension(client, "EGL_EXT_device_enumeration"))
        {
            // Hardware first: Mesa lists a software device (llvmpipe) among the GPUs.
            var devices = Egl.QueryDevices();
            foreach (var software in (ReadOnlySpan<bool>)[false, true])
            {
                foreach (var device in devices)
                {
                    if (Egl.HasExtension(Egl.QueryDeviceString(device, Egl.EGL_EXTENSIONS), "EGL_MESA_device_software") == software)
                        candidates.Add((Egl.EGL_PLATFORM_DEVICE_EXT, device));
                }
            }
        }
        return candidates;
    }
}
