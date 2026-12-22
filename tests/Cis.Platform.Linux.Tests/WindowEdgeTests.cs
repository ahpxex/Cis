using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Rendering.Software;

namespace Cis.Platform.Linux.Tests;

/// <summary>The rounded corners and the shadow of a window that draws its own frame.</summary>
public class WindowEdgeTests
{
    [Fact]
    public void Corners_are_cut_to_the_radius_and_the_rest_is_left_alone()
    {
        const int Width = 60, Height = 40, Radius = 15;
        var pixels = new byte[Width * Height * 4];
        Array.Fill(pixels, (byte)200);
        WindowCorners.Cut(pixels, Width, Height, new PixelRect(0, 0, Width, Height), Radius);
        byte At(int x, int y) => pixels[((y * Width) + x) * 4];
        foreach (var (x, y) in new[] { (0, 0), (Width - 1, 0), (0, Height - 1), (Width - 1, Height - 1) }) Assert.Equal(0, At(x, y));
        // The circle passes 15 (1 - 1 / sqrt 2) = 4.4 from each side on the diagonal.
        foreach (var (x, y) in new[] { (5, 5), (Width - 6, 5), (5, Height - 6), (Width - 6, Height - 6), (15, 0), (0, 15), (30, 0), (30, 20) }) Assert.Equal(200, At(x, y));
        Assert.InRange(At(4, 4), 1, 199);
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                Assert.Equal(At(x, y), At(Width - 1 - x, y));
                Assert.Equal(At(x, y), At(x, Height - 1 - y));
            }
        }
    }

    /// <summary>A buffer that takes only what changed cuts only that: the corners it holds are cut once.</summary>
    [Fact]
    public void Only_the_region_copied_is_cut()
    {
        var pixels = new byte[60 * 40 * 4];
        Array.Fill(pixels, (byte)200);
        WindowCorners.Cut(pixels, 60, 40, new PixelRect(30, 0, 30, 20), 15);
        Assert.Equal(200, pixels[0]);
        Assert.Equal(0, pixels[59 * 4]);
        Assert.Equal(200, pixels[((39 * 60) + 59) * 4]);
    }

    /// <summary>
    /// The pieces, cut from the picture and stretched along the window, are the shadow drawn around the whole window:
    /// the same to a level, whatever the window's size.
    /// </summary>
    [Theory]
    [InlineData(400, 300, 1f)]
    [InlineData(400, 300, 1.5f)]
    [InlineData(89, 500, 2f)]
    [InlineData(60, 37, 1f)]
    public void The_pieces_around_a_window_are_the_shadow_of_the_whole_window(int width, int height, float scale)
    {
        foreach (var style in new[] { WindowShadow.Style.Active, WindowShadow.Style.Inactive, WindowShadow.Style.Active | WindowShadow.Style.HighContrast })
        {
            var key = new WindowShadow.Key(WindowShadow.PictureSide(width), WindowShadow.PictureSide(height), scale, style);
            var (picture, pictureWidth, pictureHeight) = Render(key);
            var (whole, wholeWidth, wholeHeight) = Render(new WindowShadow.Key(width, height, scale, style));
            var covered = new bool[wholeWidth * wholeHeight];
            for (var i = 0; i < 8; i++)
            {
                var (at, source) = WindowShadow.Slice(i, width, height, key);
                if (at.IsEmpty) continue;
                Assert.True(source.Right * scale <= pictureWidth + 1 && source.Bottom * scale <= pictureHeight + 1, $"Piece {i} reaches out of the picture.");
                for (var y = Pixel(at.Y); y < Pixel(at.Bottom); y++)
                {
                    for (var x = Pixel(at.X); x < Pixel(at.Right); x++)
                    {
                        var fromX = Math.Min(pictureWidth - 1, (int)((source.X * scale) + ((x - Pixel(at.X) + 0.5f) * source.Width / at.Width)));
                        var fromY = Math.Min(pictureHeight - 1, (int)((source.Y * scale) + ((y - Pixel(at.Y) + 0.5f) * source.Height / at.Height)));
                        Assert.False(covered[(y * wholeWidth) + x], $"Piece {i} covers ({x}, {y}) again.");
                        covered[(y * wholeWidth) + x] = true;
                        Assert.InRange(picture[(fromY * pictureWidth) + fromX] - whole[(y * wholeWidth) + x], -1, 1);
                    }
                }
            }
            // What no piece covers is under the window, where there is no shadow.
            for (var i = 0; i < covered.Length; i++) Assert.True(covered[i] || whole[i] == 0, $"No piece covers ({i % wholeWidth}, {i / wholeWidth}).");
            // It has run out by the edge of its margin.
            Assert.InRange(whole[wholeWidth / 2], 0, 1);
            Assert.InRange(whole[wholeHeight / 2 * wholeWidth], 0, 1);
        }

        int Pixel(float at) => (int)MathF.Round((at + WindowShadow.Margin) * scale);
    }

    private static (byte[] Alpha, int Width, int Height) Render(in WindowShadow.Key key)
    {
        var context = new DrawingContext();
        WindowShadow.Draw(context, key);
        var scene = new Scene();
        context.FinishScene(scene, Colors.Transparent);
        using var renderer = new SoftwareRenderer();
        renderer.Render(scene, new Size(key.Width + (2 * WindowShadow.Margin), key.Height + (2 * WindowShadow.Margin)), key.Scale, null);
        var alpha = new byte[renderer.PixelWidth * renderer.PixelHeight];
        for (var i = 0; i < alpha.Length; i++) alpha[i] = renderer.Pixels[(i * 4) + 3];
        return (alpha, renderer.PixelWidth, renderer.PixelHeight);
    }
}
