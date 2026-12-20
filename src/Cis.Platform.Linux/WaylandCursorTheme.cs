using System.Text;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The user's pointer theme, for a compositor that can't be asked for a pointer shape by name (no
/// <c>cursor-shape-v1</c>: older GNOME and others): the shapes are loaded from the XCursor theme into <c>wl_shm</c>
/// buffers by <c>libwayland-cursor</c>, at the theme's size times the scale of the window the pointer is on, and shown
/// on a surface of the seat's (<see cref="WaylandSeat"/>).
/// </summary>
/// <remarks>
/// <para>
/// The theme and its size are the desktop's (GNOME's <c>cursor-theme</c> and <c>cursor-size</c>, through the portal),
/// else <c>XCURSOR_THEME</c> and <c>XCURSOR_SIZE</c> (which sway and KDE set for their sessions), else the default
/// theme at 24 pixels. A shape is looked up by its CSS name first, then the names older themes give it, ending with
/// ones the library's own few built-in cursors have, so each shape has an image even without any theme installed.
/// </para>
/// <para>
/// Only a cursor's first frame shows: the shapes the views ask for don't animate. Themes are loaded on the UI thread,
/// once per pixel size, and kept until the theme or size changes or the connection closes.
/// </para>
/// </remarks>
internal sealed unsafe class WaylandCursorTheme(WaylandConnection wayland) : IDisposable
{
    private const int DefaultSize = 24;

    private readonly Dictionary<int, nint> _themes = new();
    private string? _name = Environment.GetEnvironmentVariable("XCURSOR_THEME") is { Length: > 0 } theme ? theme : null;
    private int _size = int.TryParse(Environment.GetEnvironmentVariable("XCURSOR_SIZE"), out var size) && size is > 0 and <= 256 ? size : DefaultSize;

    /// <summary>Takes the theme the desktop names, and its size: what isn't given stays as the environment says.</summary>
    /// <returns>Whether the theme or its size changed, so pointers shown should be shown again.</returns>
    public bool Configure(string? name, int? size)
    {
        var newName = name ?? _name;
        var newSize = size is > 0 and <= 256 ? size.Value : _size;
        if (newName == _name && newSize == _size) return false;
        _name = newName;
        _size = newSize;
        Unload();
        return true;
    }

    /// <summary>The image of <paramref name="shape"/> for a window at <paramref name="scale"/>; false when the theme has none.</summary>
    public bool TryGet(WpCursorShapeDeviceV1.Shape shape, int scale, out CursorImage image)
    {
        image = default;
        if (Theme(_size * scale) is not (var theme and not 0)) return false;
        foreach (var name in NamesOf(shape))
        {
            var bytes = Encoding.UTF8.GetBytes(name + "\0");
            WaylandCursor.Cursor* cursor;
            fixed (byte* text = bytes) cursor = WaylandCursor.wl_cursor_theme_get_cursor(theme, text);
            if (cursor is null || cursor->ImageCount == 0) continue;
            var first = cursor->Images[0];
            var buffer = WaylandCursor.wl_cursor_image_get_buffer(first);
            if (buffer == 0) continue;
            image = new CursorImage(buffer, (int)first->Width, (int)first->Height, (int)first->HotspotX, (int)first->HotspotY);
            return true;
        }
        return false;
    }

    /// <summary>The names an XCursor theme may give <paramref name="shape"/>, the CSS name first and the library's built-in last.</summary>
    internal static string[] NamesOf(WpCursorShapeDeviceV1.Shape shape) => shape switch
    {
        WpCursorShapeDeviceV1.Shape.Text => s_text,
        WpCursorShapeDeviceV1.Shape.Pointer => s_pointer,
        WpCursorShapeDeviceV1.Shape.EwResize => s_ewResize,
        WpCursorShapeDeviceV1.Shape.NsResize => s_nsResize,
        WpCursorShapeDeviceV1.Shape.NwseResize => s_nwseResize,
        WpCursorShapeDeviceV1.Shape.NeswResize => s_neswResize,
        _ => s_default,
    };

    private static readonly string[] s_default = ["default", "left_ptr"];
    private static readonly string[] s_text = ["text", "xterm"];
    private static readonly string[] s_pointer = ["pointer", "hand2", "hand1"];
    private static readonly string[] s_ewResize = ["ew-resize", "sb_h_double_arrow", "col-resize", "left_side"];
    private static readonly string[] s_nsResize = ["ns-resize", "sb_v_double_arrow", "row-resize", "top_side"];
    private static readonly string[] s_nwseResize = ["nwse-resize", "bd_double_arrow", "size_fdiag", "top_left_corner"];
    private static readonly string[] s_neswResize = ["nesw-resize", "fd_double_arrow", "size_bdiag", "top_right_corner"];

    private nint Theme(int pixels)
    {
        if (_themes.TryGetValue(pixels, out var theme)) return theme;
        var name = _name is null ? null : Encoding.UTF8.GetBytes(_name + "\0");
        fixed (byte* text = name) theme = WaylandCursor.wl_cursor_theme_load(text, pixels, wayland.Shm);
        // Kept even when it couldn't load, so it isn't tried again on every move.
        _themes[pixels] = theme;
        return theme;
    }

    private void Unload()
    {
        foreach (var theme in _themes.Values)
        {
            if (theme != 0) WaylandCursor.wl_cursor_theme_destroy(theme);
        }
        _themes.Clear();
    }

    public void Dispose() => Unload();
}

/// <summary>A cursor's image: its buffer (the theme's), its size and hotspot in buffer pixels.</summary>
internal readonly record struct CursorImage(nint Buffer, int Width, int Height, int HotspotX, int HotspotY);
