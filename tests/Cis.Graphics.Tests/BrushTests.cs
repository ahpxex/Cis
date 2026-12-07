namespace Cis.Graphics.Tests;

public sealed class BrushTests
{
    [Fact]
    public void ColorAt_samples_gradients_as_renderers_fill_with_them()
    {
        var red = new Color(1, 0, 0);
        var clearBlue = new Color(0, 0, 1, 0);
        Assert.Equal(red, Brush.Solid(red).ColorAt(new Point(123, -4)));

        var linear = Brush.LinearGradient(new Point(10, 0), new Point(30, 0), red, new Color(0, 0, 1));
        Assert.Equal(red, linear.ColorAt(new Point(0, 50)));
        Assert.Equal(new Color(0, 0, 1), linear.ColorAt(new Point(99, 0)));
        Assert.Equal(new Color(0.5f, 0, 0.5f), linear.ColorAt(new Point(20, 7)));

        // Premultiplied interpolation: halfway to a transparent color keeps the opaque one's hue at half alpha.
        Assert.Equal(new Color(1, 0, 0, 0.5f), Brush.LinearGradient(new Point(0, 0), new Point(10, 0), red, clearBlue).ColorAt(new Point(5, 0)));

        var radial = Brush.RadialGradient(new Point(0, 0), 10, red, new Color(0, 0, 1));
        Assert.Equal(new Color(0.5f, 0, 0.5f), radial.ColorAt(new Point(3, 4)));

        // A gradient with no length or radius shows its end color.
        Assert.Equal(clearBlue, Brush.LinearGradient(new Point(5, 5), new Point(5, 5), red, clearBlue).ColorAt(default));
        Assert.Equal(clearBlue, Brush.RadialGradient(new Point(5, 5), 0, red, clearBlue).ColorAt(default));
    }
}
