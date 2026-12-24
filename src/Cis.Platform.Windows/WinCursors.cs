using Cis.Interop.Windows;
using static Cis.Interop.Windows.Taskbar;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>Windows' cursors for the framework's: its own shapes, and new ones of an app's images.</summary>
internal static unsafe class WinCursors
{
    /// <summary>
    /// The system's cursor for <paramref name="shape"/>, in the user's scheme and size (shared, never destroyed), or the
    /// nearest it has: Windows has no hands that grab, no magnifying glasses and no divider arrows of their own. 0 for
    /// none (<see cref="CursorShape.Hidden"/>).
    /// </summary>
    public static nint OfShape(CursorShape shape) => shape == CursorShape.Hidden ? 0 : LoadCursorW(0, IdOf(shape));

    internal static int IdOf(CursorShape shape) => shape switch
    {
        CursorShape.Text or CursorShape.VerticalText => IDC_IBEAM,
        CursorShape.PointingHand => IDC_HAND,
        CursorShape.Help => IDC_HELP,
        CursorShape.Progress => IDC_APPSTARTING,
        CursorShape.Wait => IDC_WAIT,
        CursorShape.Crosshair or CursorShape.Cell or CursorShape.ZoomIn or CursorShape.ZoomOut => IDC_CROSS,
        CursorShape.NoDrop or CursorShape.NotAllowed => IDC_NO,
        CursorShape.Move or CursorShape.AllScroll or CursorShape.Grab or CursorShape.Grabbing => IDC_SIZEALL,
        CursorShape.ResizeColumn or CursorShape.ResizeLeftRight or CursorShape.ResizeLeft or CursorShape.ResizeRight => IDC_SIZEWE,
        CursorShape.ResizeRow or CursorShape.ResizeUpDown or CursorShape.ResizeTop or CursorShape.ResizeBottom => IDC_SIZENS,
        CursorShape.ResizeTopLeftBottomRight or CursorShape.ResizeTopLeft or CursorShape.ResizeBottomRight => IDC_SIZENWSE,
        CursorShape.ResizeTopRightBottomLeft or CursorShape.ResizeTopRight or CursorShape.ResizeBottomLeft => IDC_SIZENESW,
        _ => IDC_ARROW,
    };

    /// <summary>
    /// A new cursor of <paramref name="cursor"/>'s image for a window at <paramref name="scale"/> (Windows draws a cursor's
    /// pixels one to one), destroyed with <c>DestroyIcon</c>; 0 where the system has no memory for it.
    /// </summary>
    public static nint CreateFromImage(PointerCursor cursor, float scale)
    {
        var (pixels, hotX, hotY) = cursor.ForScale(scale);
        var (width, height) = (pixels.Width, pixels.Height);
        var header = new Gdi32.BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(Gdi32.BITMAPINFOHEADER),
            biWidth = width,
            biHeight = -height,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = Gdi32.BI_RGB,
        };
        void* bits;
        var color = Gdi32.CreateDIBSection(0, &header, Gdi32.DIB_RGB_COLORS, &bits, 0, 0);
        // The mask is all zeros: the color bitmap's alpha says what shows.
        var maskBits = new byte[(width + 15) / 16 * 2 * height];
        nint mask;
        fixed (byte* zero = maskBits) mask = Gdi32.CreateBitmap(width, height, 1, 1, zero);
        try
        {
            if (color == 0 || mask == 0) return 0;
            WinAppIcon.WriteIconPixels(pixels.Pixels, new Span<uint>(bits, width * height));
            var info = new ICONINFO { fIcon = 0, xHotspot = (uint)hotX, yHotspot = (uint)hotY, hbmMask = mask, hbmColor = color };
            return CreateIconIndirect(&info);
        }
        finally
        {
            if (color != 0) _ = Gdi32.DeleteObject(color);
            if (mask != 0) _ = Gdi32.DeleteObject(mask);
        }
    }
}
