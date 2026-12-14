using Cis.Testing;

namespace Cis.Rendering.Software.Tests;

/// <summary>
/// Video frames are drawn as bitmaps are, from the pixels the scene holds; a stream of them, drawn as a window draws
/// one (taking the newest each frame, letting the one before go), redraws only what changed and allocates nothing.
/// </summary>
public class VideoFrameTests
{
    [Fact]
    public void A_video_frame_draws_exactly_as_a_bitmap_of_the_same_pixels()
    {
        Assert.True(Render("bitmaps").SequenceEqual(Render("video_frames")));

        static byte[] Render(string name)
        {
            var scene = ReferenceScenes.Get(name);
            using var renderer = new SoftwareRenderer();
            renderer.Render(scene.Record(), scene.Size, scene.Scale, null);
            return renderer.Pixels.ToArray();
        }
    }

    [Fact]
    public void Each_frame_shows_the_newest_picture_and_a_partial_redraw_matches_a_full_one_without_allocating()
    {
        var player = new VideoPlayback();
        using var renderer = new SoftwareRenderer();
        using var full = new SoftwareRenderer();
        for (var i = 0; i < 6; i++)
        {
            var (scene, value) = player.Next();
            renderer.Render(scene, VideoPlayback.Size, 2, VideoPlayback.Damage);
            full.Render(scene, VideoPlayback.Size, 2, null);
            Assert.True(renderer.Pixels.SequenceEqual(full.Pixels));
            // The picture's pixel, opaque gray (B = G = R), in the middle of the video's rectangle.
            var at = ((30 * renderer.PixelWidth) + 40) * 4;
            Assert.Equal(value, renderer.Pixels[at]);
        }
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 60; i++) renderer.Render(player.Next().Scene, VideoPlayback.Size, 2, VideoPlayback.Damage);
        }));
    }
}
