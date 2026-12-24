using Cis.Graphics;

namespace Cis.Platform.Tests;

public sealed class PointerCursorTests
{
    private static Bitmap Solid(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        Array.Fill(pixels, (byte)255);
        return new Bitmap(width, height, pixels);
    }

    [Fact]
    public void There_is_one_cursor_of_each_shape_listed_in_order()
    {
        var shapes = Enum.GetValues<CursorShape>().Where(shape => shape != CursorShape.Image);
        Assert.Equal(shapes, PointerCursor.Shapes.Select(cursor => cursor.Shape));
        Assert.All(PointerCursor.Shapes, cursor => Assert.Null(cursor.Image));
        Assert.Same(PointerCursor.Grab, PointerCursor.Shapes[(int)CursorShape.Grab]);
        Assert.Equal("Grab", PointerCursor.Grab.ToString());
    }

    [Fact]
    public void An_images_cursor_has_its_size_and_hot_spot_in_units()
    {
        var image = Solid(48, 32);
        var cursor = PointerCursor.FromImage(image, new Point(23.5f, 0), scale: 2);
        Assert.Equal(CursorShape.Image, cursor.Shape);
        Assert.Same(image, cursor.Image);
        Assert.Equal(new Size(24, 16), cursor.Size);
        Assert.Equal(new Point(23.5f, 0), cursor.HotSpot);
        Assert.NotEqual(cursor, PointerCursor.FromImage(image, new Point(23.5f, 0), scale: 2));

        // For a display of its own scale, its own pixels; for another, as many as cover the same units there.
        Assert.Equal((image, 47, 0), cursor.ForScale(2));
        var (pixels, hotX, hotY) = cursor.ForScale(1.5f);
        Assert.Equal((36, 24, 35, 0), (pixels.Width, pixels.Height, hotX, hotY));
        Assert.Equal((72, 48), (cursor.ForScale(3).Pixels.Width, cursor.ForScale(3).Pixels.Height));
        Assert.All(cursor.ForScale(3).Pixels.Pixels.ToArray(), value => Assert.Equal(255, value));
    }

    [Fact]
    public void An_image_too_large_or_a_hot_spot_outside_it_is_refused()
    {
        _ = PointerCursor.FromImage(Solid(512, 8), default, scale: 2);
        Assert.Throws<ArgumentOutOfRangeException>("image", () => PointerCursor.FromImage(Solid(257, 8), default));
        Assert.Throws<ArgumentOutOfRangeException>("hotSpot", () => PointerCursor.FromImage(Solid(8, 8), new Point(8, 0)));
        Assert.Throws<ArgumentOutOfRangeException>("hotSpot", () => PointerCursor.FromImage(Solid(8, 8), new Point(0, -1)));
        Assert.Throws<ArgumentOutOfRangeException>("hotSpot", () => PointerCursor.FromImage(Solid(8, 8), new Point(float.NaN, 0)));
        Assert.Throws<ArgumentOutOfRangeException>("scale", () => PointerCursor.FromImage(Solid(8, 8), default, scale: 0));
    }
}
