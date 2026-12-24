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

    /// <summary>
    /// The names an XCursor theme may give <paramref name="shape"/>: the CSS name first, then the ones older themes know
    /// it by, then the nearest shape's, ending with one of the library's built-in cursors.
    /// </summary>
    internal static string[] NamesOf(WpCursorShapeDeviceV1.Shape shape) => s_names.TryGetValue(shape, out var names) ? names : s_default;

    private static readonly string[] s_default = ["default", "left_ptr"];

    private static readonly Dictionary<WpCursorShapeDeviceV1.Shape, string[]> s_names = new()
    {
        [WpCursorShapeDeviceV1.Shape.ContextMenu] = ["context-menu", "default", "left_ptr"],
        [WpCursorShapeDeviceV1.Shape.Help] = ["help", "question_arrow", "whats_this", "left_ptr"],
        [WpCursorShapeDeviceV1.Shape.Pointer] = ["pointer", "hand2", "hand1"],
        [WpCursorShapeDeviceV1.Shape.Progress] = ["progress", "left_ptr_watch", "half-busy", "watch", "left_ptr"],
        [WpCursorShapeDeviceV1.Shape.Wait] = ["wait", "watch"],
        [WpCursorShapeDeviceV1.Shape.Cell] = ["cell", "plus", "crosshair", "cross", "left_ptr"],
        [WpCursorShapeDeviceV1.Shape.Crosshair] = ["crosshair", "cross", "tcross", "left_ptr"],
        [WpCursorShapeDeviceV1.Shape.Text] = ["text", "xterm"],
        [WpCursorShapeDeviceV1.Shape.VerticalText] = ["vertical-text", "text", "xterm"],
        [WpCursorShapeDeviceV1.Shape.Alias] = ["alias", "link", "dnd-link", "left_ptr"],
        [WpCursorShapeDeviceV1.Shape.Copy] = ["copy", "dnd-copy", "left_ptr"],
        [WpCursorShapeDeviceV1.Shape.Move] = ["move", "fleur", "size_all", "dnd-move", "left_ptr"],
        [WpCursorShapeDeviceV1.Shape.NoDrop] = ["no-drop", "dnd-none", "not-allowed", "crossed_circle", "left_ptr"],
        [WpCursorShapeDeviceV1.Shape.NotAllowed] = ["not-allowed", "crossed_circle", "forbidden", "left_ptr"],
        [WpCursorShapeDeviceV1.Shape.Grab] = ["grab", "openhand", "hand1", "left_ptr"],
        [WpCursorShapeDeviceV1.Shape.Grabbing] = ["grabbing", "closedhand", "fleur", "hand1", "left_ptr"],
        [WpCursorShapeDeviceV1.Shape.EResize] = ["e-resize", "right_side", "ew-resize", "sb_h_double_arrow"],
        [WpCursorShapeDeviceV1.Shape.WResize] = ["w-resize", "left_side", "ew-resize", "sb_h_double_arrow"],
        [WpCursorShapeDeviceV1.Shape.NResize] = ["n-resize", "top_side", "ns-resize", "sb_v_double_arrow"],
        [WpCursorShapeDeviceV1.Shape.SResize] = ["s-resize", "bottom_side", "ns-resize", "sb_v_double_arrow"],
        [WpCursorShapeDeviceV1.Shape.NwResize] = ["nw-resize", "top_left_corner", "nwse-resize"],
        [WpCursorShapeDeviceV1.Shape.NeResize] = ["ne-resize", "top_right_corner", "nesw-resize"],
        [WpCursorShapeDeviceV1.Shape.SwResize] = ["sw-resize", "bottom_left_corner", "nesw-resize"],
        [WpCursorShapeDeviceV1.Shape.SeResize] = ["se-resize", "bottom_right_corner", "nwse-resize"],
        [WpCursorShapeDeviceV1.Shape.EwResize] = ["ew-resize", "sb_h_double_arrow", "col-resize", "left_side"],
        [WpCursorShapeDeviceV1.Shape.NsResize] = ["ns-resize", "sb_v_double_arrow", "row-resize", "top_side"],
        [WpCursorShapeDeviceV1.Shape.NwseResize] = ["nwse-resize", "bd_double_arrow", "size_fdiag", "top_left_corner"],
        [WpCursorShapeDeviceV1.Shape.NeswResize] = ["nesw-resize", "fd_double_arrow", "size_bdiag", "top_right_corner"],
        [WpCursorShapeDeviceV1.Shape.ColResize] = ["col-resize", "split_h", "ew-resize", "sb_h_double_arrow", "left_side"],
        [WpCursorShapeDeviceV1.Shape.RowResize] = ["row-resize", "split_v", "ns-resize", "sb_v_double_arrow", "top_side"],
        [WpCursorShapeDeviceV1.Shape.AllScroll] = ["all-scroll", "size_all", "fleur", "left_ptr"],
        [WpCursorShapeDeviceV1.Shape.ZoomIn] = ["zoom-in", "crosshair", "cross", "left_ptr"],
        [WpCursorShapeDeviceV1.Shape.ZoomOut] = ["zoom-out", "crosshair", "cross", "left_ptr"],
    };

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
