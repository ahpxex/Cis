using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>AppKit's cursors for the framework's (<see cref="MacCursors"/>); that the pointer shows them is the window tests'.</summary>
public sealed class CursorTests
{
    [Fact]
    public void AppKit_has_a_cursor_for_every_shape_and_each_is_the_one_named()
    {
        foreach (var cursor in PointerCursor.Shapes)
        {
            // The names used before macOS 15 are there on any version. (Without an application the cursors themselves are nil.)
            AssertHas(MacCursors.NameOf(cursor.Shape, hasDividers: false));
            if (OperatingSystem.IsMacOSVersionAtLeast(15)) AssertHas(MacCursors.NameOf(cursor.Shape, hasDividers: true));
        }
        if (OperatingSystem.IsMacOSVersionAtLeast(15)) AssertHas("frameResizeCursorFromPosition:inDirections:");
        static void AssertHas(string name) =>
            Assert.True(Msg.SendBool(ObjCRuntime.GetClass("NSCursor"), Sel.Get("respondsToSelector:"), Sel.Get(name)), $"NSCursor has {name}");
        Assert.Equal("closedHandCursor", MacCursors.NameOf(CursorShape.Grabbing, hasDividers: true));
        Assert.Equal("resizeLeftRightCursor", MacCursors.NameOf(CursorShape.ResizeColumn, hasDividers: false));
        Assert.Equal("columnResizeCursor", MacCursors.NameOf(CursorShape.ResizeColumn, hasDividers: true));
    }

    [Fact]
    public void An_image_makes_a_cursor_of_its_size_and_hot_spot_in_points()
    {
        var cursor = PointerCursor.FromImage(new Bitmap(32, 24, new byte[32 * 24 * 4]), new Point(5, 3), scale: 2);
        var native = MacCursors.CreateFromImage(cursor);
        try
        {
            var size = Msg.SendSize(Msg.Send(native, Sel.Get("image")), Sel.Get("size"));
            Assert.Equal((16, 12), (size.Width, size.Height));
            var hotSpot = Msg.SendPoint(native, Sel.Get("hotSpot"));
            Assert.Equal((5, 3), (hotSpot.X, hotSpot.Y));
        }
        finally
        {
            ObjCRuntime.objc_release(native);
        }
        Assert.NotEqual(0, MacCursors.Hidden);
    }
}
