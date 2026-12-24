using Cis.Interop.Linux;

namespace Cis.Platform.Linux.Tests;

/// <summary>The compositor's pointer shapes for the framework's, and what themes call them.</summary>
public sealed class CursorTests
{
    [Fact]
    public void Every_shape_is_one_of_the_compositors_each_its_own()
    {
        var shapes = PointerCursor.Shapes.Where(cursor => cursor != PointerCursor.Hidden).Select(cursor => WaylandSeat.ShapeOf(cursor.Shape)).ToList();
        Assert.Equal(shapes.Count, shapes.Distinct().Count());
        // Every shape of the protocol's first version: cursor-shape-v1 took them from CSS, as the framework did.
        Assert.Equal(Enumerable.Range(1, 34), shapes.Select(shape => (int)shape).Order());
        // A theme is asked for the CSS name first, and always ends with a cursor libwayland-cursor has built in.
        Assert.Equal("nw-resize", WaylandCursorTheme.NamesOf(WpCursorShapeDeviceV1.Shape.NwResize)[0]);
        string[] builtIn = ["bottom_left_corner", "bottom_right_corner", "bottom_side", "grabbing", "left_ptr", "left_side", "right_side",
            "top_left_corner", "top_right_corner", "top_side", "xterm", "hand1", "watch"];
        Assert.All(shapes, shape => Assert.Contains(WaylandCursorTheme.NamesOf(shape), builtIn.Contains));
    }
}
