using Cis.Graphics;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.Taskbar;

namespace Cis.Platform.Windows.Tests;

/// <summary>Windows' cursors for the framework's (<see cref="WinCursors"/>); that the pointer shows them is the window tests'.</summary>
public sealed unsafe class CursorTests
{
    [Fact]
    public void Windows_has_a_cursor_for_every_shape_and_none_for_the_hidden_one()
    {
        foreach (var cursor in PointerCursor.Shapes)
        {
            Assert.Equal(cursor != PointerCursor.Hidden, WinCursors.OfShape(cursor.Shape) != 0);
        }
        Assert.Equal(User32.IDC_SIZEALL, WinCursors.IdOf(CursorShape.Move));
        Assert.Equal(User32.IDC_SIZENWSE, WinCursors.IdOf(CursorShape.ResizeBottomRight));
    }

    [Fact]
    public void An_image_makes_a_cursor_with_its_hot_spot_at_the_windows_scale()
    {
        var pixels = new byte[10 * 6 * 4];
        Array.Fill(pixels, (byte)255);
        var cursor = PointerCursor.FromImage(new Bitmap(10, 6, pixels), new Point(4, 2));
        var native = WinCursors.CreateFromImage(cursor, 1.5f);
        Assert.NotEqual(0, native);
        try
        {
            ICONINFO info;
            Assert.NotEqual(0, GetIconInfo(native, &info));
            try
            {
                Assert.Equal((0, 6u, 3u), (info.fIcon, info.xHotspot, info.yHotspot));
            }
            finally
            {
                _ = Gdi32.DeleteObject(info.hbmMask);
                _ = Gdi32.DeleteObject(info.hbmColor);
            }
        }
        finally
        {
            _ = DestroyIcon(native);
        }
    }
}
