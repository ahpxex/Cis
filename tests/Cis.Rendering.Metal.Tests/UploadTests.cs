using Cis.Graphics;
using Cis.Testing;

namespace Cis.Rendering.Metal.Tests;

/// <summary>
/// Uploads are bounded: a large image goes up through a buffer of its own, given up once copied, and the staging grown
/// for a spike of small uploads is given back once frames no longer need it.
/// </summary>
public class UploadTests
{
    /// <summary>An opaque image whose every pixel differs from its neighbors, in straight RGBA.</summary>
    private static Bitmap Pattern(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = ((y * width) + x) * 4;
                rgba[i] = (byte)(x * 7);
                rgba[i + 1] = (byte)(y * 5);
                rgba[i + 2] = (byte)((x + y) * 3);
                rgba[i + 3] = 255;
            }
        }
        return Bitmap.FromStraightRgba(width, height, rgba);
    }

    [Fact]
    public void A_large_image_goes_up_whole_and_leaves_no_buffer_grown_to_its_size()
    {
        // 2000 x 1500 pixels: twelve megabytes.
        var image = Pattern(2000, 1500);
        var size = new Size(2000, 1500);
        var scene = TestScenes.Record(ctx => ctx.DrawBitmap(image, new Rect(0, 0, 2000, 1500)), Colors.White);
        using var renderer = Gpu.CreateRenderer();
        renderer.Render(scene, size, 1, null);
        var shown = Gpu.Read(renderer);
        for (var y = 0; y < 1500; y += 7)
        {
            for (var x = 0; x < 2000; x += 13)
            {
                var i = ((y * 2000) + x) * 4;
                // Read back as BGRA.
                Assert.Equal(((byte)((x + y) * 3), (byte)(y * 5), (byte)(x * 7)), (shown.Pixels[i], shown.Pixels[i + 1], shown.Pixels[i + 2]));
            }
        }
        // Neither the staging array nor the frames' upload buffers grew to the image's twelve megabytes.
        Assert.InRange(renderer.StagingCapacity, 0, 1 << 20);
        Assert.InRange(renderer.UploadBufferCapacity, 0, 2 << 20);
    }

    [Fact]
    public void Staging_grown_for_a_spike_of_uploads_is_given_back()
    {
        // Sixty paths drawn once each, too many to keep in the atlas the first time: their masks, each under the size
        // that gets a buffer of its own, are staged together, megabytes in all.
        var paths = Enumerable.Range(0, 60).Select(i => Path.Circle(new Point(150 + (i % 10 * 9), 150 + (i / 10 * 9)), 140 + (i * 0.37f))).ToArray();
        var spike = TestScenes.Record(ctx =>
        {
            foreach (var path in paths) ctx.FillPath(path, Color.FromRgba(0, 0, 200, 20));
        }, Colors.White);
        var plain = TestScenes.Record(ctx => ctx.FillRectangle(new Rect(10, 10, 100, 100), Colors.Teal), Colors.White);
        var size = new Size(400, 400);
        using var renderer = Gpu.CreateRenderer();
        renderer.Render(spike, size, 1, null);
        Assert.True(renderer.StagingCapacity > 4 * 1024 * 1024, $"The spike staged only {renderer.StagingCapacity} bytes.");
        // Frames that draw something (a frame with nothing to draw does no work), long enough for each frame's buffers,
        // used every other frame, to go a whole trimming period after the one the spike was in.
        for (var i = 0; i < (4 * MetalRenderer.TrimFrames) + 8; i++) renderer.Render(plain, size, 1, new Rect(10, 10, 20, 20));
        Assert.InRange(renderer.StagingCapacity, 0, 64 * 1024);
        Assert.InRange(renderer.UploadBufferCapacity, 0, 2 * 64 * 1024);
    }
}
