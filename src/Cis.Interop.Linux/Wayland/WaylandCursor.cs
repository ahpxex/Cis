using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

/// <summary>
/// The functions of <c>libwayland-cursor.so.0</c>: loads an XCursor theme into <c>wl_shm</c> buffers, for a pointer
/// whose shape the compositor can't be asked for by name (no <c>cursor-shape-v1</c>). Without the named theme it loads
/// the default one, and without that a few cursors built into the library.
/// </summary>
internal static unsafe partial class WaylandCursor
{
    private const string Library = "libwayland-cursor.so.0";

    /// <summary><c>struct wl_cursor_image</c>: a frame of a cursor, in buffer pixels.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Image
    {
        public uint Width;
        public uint Height;
        public uint HotspotX;
        public uint HotspotY;
        /// <summary>How long the frame shows, in milliseconds, for an animated cursor.</summary>
        public uint Delay;
    }

    /// <summary><c>struct wl_cursor</c>: a named cursor's frames.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Cursor
    {
        public uint ImageCount;
        public Image** Images;
        public byte* Name;
    }

    /// <summary>Loads the theme <paramref name="name"/> (null for the default) at <paramref name="size"/> pixels; null when it can't.</summary>
    [LibraryImport(Library)]
    public static partial nint wl_cursor_theme_load(byte* name, int size, nint shm);

    [LibraryImport(Library)]
    public static partial void wl_cursor_theme_destroy(nint theme);

    /// <summary>The theme's cursor named <paramref name="name"/>; null when it has none.</summary>
    [LibraryImport(Library)]
    public static partial Cursor* wl_cursor_theme_get_cursor(nint theme, byte* name);

    /// <summary>The image's <c>wl_buffer</c>, which the theme owns.</summary>
    [LibraryImport(Library)]
    public static partial nint wl_cursor_image_get_buffer(Image* image);
}
