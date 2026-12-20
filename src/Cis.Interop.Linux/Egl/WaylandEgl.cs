using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

/// <summary>
/// <c>libwayland-egl.so.1</c>: the native window an EGL window surface on a Wayland display is made from
/// (<c>wl_egl_window</c>), which wraps a <c>wl_surface</c> and carries the size of the buffers EGL makes for it.
/// </summary>
/// <remarks>
/// Resizing takes effect for the next frame drawn: Mesa's EGL hears of it at once (the window calls back into the
/// surface made on it) and makes its next buffer at the new size; the offsets move the surface's content relative to
/// where it was, as a <c>wl_surface.attach</c> with an offset does (0, 0 when the window grows to the right and down).
/// The window must be destroyed after the EGL surface made on it and before its <c>wl_surface</c>.
/// </remarks>
internal static unsafe partial class WaylandEgl
{
    private const string Library = "libwayland-egl.so.1";

    /// <summary>A window of <paramref name="width"/> x <paramref name="height"/> buffer pixels for <paramref name="surface"/> (a <c>wl_surface*</c>); 0 if it can't be made.</summary>
    [LibraryImport(Library)]
    public static partial nint wl_egl_window_create(nint surface, int width, int height);

    [LibraryImport(Library)]
    public static partial void wl_egl_window_destroy(nint window);

    [LibraryImport(Library)]
    public static partial void wl_egl_window_resize(nint window, int width, int height, int dx, int dy);

    /// <summary>The size of the buffer last attached to the surface by EGL (0 x 0 before the first swap).</summary>
    [LibraryImport(Library)]
    public static partial void wl_egl_window_get_attached_size(nint window, int* width, int* height);
}
