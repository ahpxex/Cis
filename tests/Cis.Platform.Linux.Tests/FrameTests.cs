using Cis.Interop.Linux;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Where a press resizes a window that draws its own frame, and the pointer's shape there. The edges and shapes are given as the
/// protocols' numbers, the generated types being internal.
/// </summary>
public class FrameTests
{
    private static readonly Size s_size = new(400, 300);

    [Theory]
    [InlineData(200, 150, 0u /* None */)]
    [InlineData(2, 150, 4u /* Left */)]
    [InlineData(398, 150, 8u /* Right */)]
    [InlineData(200, 1, 1u /* Top */)]
    [InlineData(200, 297, 2u /* Bottom */)]
    [InlineData(1, 1, 5u /* TopLeft */)]
    [InlineData(398, 298, 10u /* BottomRight */)]
    // Along an edge, near a corner: the corner.
    [InlineData(10, 2, 5u /* TopLeft */)]
    [InlineData(2, 290, 6u /* BottomLeft */)]
    [InlineData(395, 10, 9u /* TopRight */)]
    // Near a corner but off the edges: nothing.
    [InlineData(10, 10, 0u /* None */)]
    // Outside the window.
    [InlineData(-1, 150, 0u /* None */)]
    [InlineData(400, 150, 0u /* None */)]
    public void A_press_inside_an_edge_resizes_by_it(float x, float y, uint edges) =>
        Assert.Equal((XdgToplevel.ResizeEdge)edges, LinuxView.EdgeAt(new Point(x, y), s_size, XdgToplevel.ResizeEdge.None));

    [Fact]
    public void A_tiled_edge_doesnt_resize()
    {
        var tiled = XdgToplevel.ResizeEdge.Left | XdgToplevel.ResizeEdge.Top;
        Assert.Equal(XdgToplevel.ResizeEdge.None, LinuxView.EdgeAt(new Point(2, 150), s_size, tiled));
        Assert.Equal(XdgToplevel.ResizeEdge.Right, LinuxView.EdgeAt(new Point(398, 150), s_size, tiled));
        // The corner of a tiled edge and a free one: the free one.
        Assert.Equal(XdgToplevel.ResizeEdge.Bottom, LinuxView.EdgeAt(new Point(1, 299), s_size, tiled));
    }

    [Theory]
    [InlineData(4u /* Left */, 26u /* EwResize */)]
    [InlineData(2u /* Bottom */, 27u /* NsResize */)]
    [InlineData(5u /* TopLeft */, 29u /* NwseResize */)]
    [InlineData(6u /* BottomLeft */, 28u /* NeswResize */)]
    public void The_pointer_shows_the_edge_it_would_resize(uint edges, uint shape) =>
        Assert.Equal((WpCursorShapeDeviceV1.Shape)shape, LinuxView.ResizeShape((XdgToplevel.ResizeEdge)edges));

    [Fact]
    public void Off_the_edges_the_pointer_is_the_windows() => Assert.Null(LinuxView.ResizeShape(XdgToplevel.ResizeEdge.None));
}
