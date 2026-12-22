using Cis.Graphics;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.OpenGL.Tests;

/// <summary>
/// Presenting into real Wayland windows of the test compositor, beyond the frame mechanics every backend shares
/// (<see cref="ContractTests"/>): many frames swapped without waiting, windows side by side, sizes changing across a
/// skipped frame, threads, and a renderer made again for a new window.
/// </summary>
public sealed class PresenterTests
{
    private static Scene Squares(int i) => Record(ctx =>
    {
        ctx.FillRectangle(new Rect(0, 0, 80, 50), Colors.Gray);
        ctx.FillRectangle(new Rect(i % 70, (i / 3) % 40, 10, 10), Colors.Red);
    }, Colors.White);

    /// <summary>
    /// Swapping with an interval of 0 never waits for the compositor, and the buffers it attached are given back as
    /// fast as frames come: hundreds of frames in a row are each shown as drawn.
    /// </summary>
    [Fact]
    public void Hundreds_of_frames_in_a_row_are_each_shown_as_drawn()
    {
        var (renderer, window) = Gpu.CreatePresenting();
        using var shown = window;
        using var _ = renderer;
        for (var i = 0; i < 300; i++)
        {
            Assert.Equal(RenderResult.Presented, renderer.Render(Squares(i), new Size(80, 50), 1, null));
            if (i % 50 == 49) Assert.Equal(Gpu.Read(renderer).Pixels, window.Read(renderer.PixelWidth, renderer.PixelHeight));
        }
        Assert.Equal(300, window.Presented);
    }

    /// <summary>Two windows' renderers, drawn in turn on one thread, each show their own frames.</summary>
    [Fact]
    public void Windows_drawn_in_turn_each_show_their_own_frames()
    {
        var (first, firstWindow) = Gpu.CreatePresenting();
        using var a = firstWindow;
        using var b = first;
        var (second, secondWindow) = Gpu.CreatePresenting();
        using var c = secondWindow;
        using var d = second;
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal(RenderResult.Presented, first.Render(Squares(i), new Size(80, 50), 1, null));
            Assert.Equal(RenderResult.Presented, second.Render(Squares(i + 30), new Size(40 + i, 30), 2, null));
            Assert.Equal(Gpu.Read(first).Pixels, firstWindow.Read(first.PixelWidth, first.PixelHeight));
            Assert.Equal(Gpu.Read(second).Pixels, secondWindow.Read(second.PixelWidth, second.PixelHeight));
        }
    }

    /// <summary>
    /// A frame that isn't shown takes none of the window's buffers, so the window can still change size before the next
    /// frame shows it whole at the new size.
    /// </summary>
    [Fact]
    public void A_window_resized_across_a_skipped_frame_shows_the_next_frame_whole_at_its_new_size()
    {
        var (renderer, window) = Gpu.CreatePresenting();
        using var shown = window;
        using var _ = renderer;
        Assert.Equal(RenderResult.Presented, renderer.Render(Squares(0), new Size(80, 50), 1, null));
        window.Available = false;
        Assert.Equal(RenderResult.Skipped, renderer.Render(Squares(1), new Size(80, 50), 1, null));
        window.Available = true;
        Assert.Equal(RenderResult.Presented, renderer.Render(Squares(2), new Size(60, 70), 1, null));
        Assert.Equal((60, 70), (window.Width, window.Height));
        Assert.Equal(Gpu.Read(renderer).Pixels, window.Read(60, 70));
    }

    /// <summary>A window's renderer moves between threads as an offscreen one does, its frames still shown.</summary>
    [Fact]
    public void A_windows_frames_are_shown_whichever_thread_draws_them()
    {
        var (renderer, window) = Gpu.CreatePresenting();
        using var shown = window;
        using var _ = renderer;
        for (var i = 0; i < 4; i++)
        {
            var thread = new Thread(() => Assert.Equal(RenderResult.Presented, renderer.Render(Squares(i), new Size(80, 50), 1, null)));
            thread.Start();
            thread.Join();
            Assert.Equal(i + 1, window.Presented);
            Assert.Equal(Gpu.Read(renderer).Pixels, window.Read(renderer.PixelWidth, renderer.PixelHeight));
        }
    }

    /// <summary>
    /// After a lost device the platform makes a new renderer for a new window surface: the first renderer let go of its
    /// own, and the new one shows its frames.
    /// </summary>
    [Fact]
    public void A_renderer_made_again_after_a_lost_device_shows_its_frames_in_a_new_window()
    {
        var (lost, lostWindow) = Gpu.CreatePresenting();
        using (lostWindow)
        using (lost)
        {
            Assert.Equal(RenderResult.Presented, lost.Render(Squares(0), new Size(80, 50), 1, null));
            lost.SimulateDeviceLoss();
            Assert.Equal(RenderResult.DeviceLost, lost.Render(Squares(1), new Size(80, 50), 1, null));
        }
        var (renderer, window) = Gpu.CreatePresenting();
        using var shown = window;
        using var _ = renderer;
        Assert.Equal(RenderResult.Presented, renderer.Render(Squares(2), new Size(80, 50), 1, null));
        Assert.Equal(Gpu.Read(renderer).Pixels, window.Read(renderer.PixelWidth, renderer.PixelHeight));
    }

    /// <summary>
    /// A window's corners are cut round as the frame goes into it: transparent outside them, faded along them, the rest
    /// and the frame itself whole; square again once the radius is 0.
    /// </summary>
    [Fact]
    public void A_windows_corners_are_cut_to_its_radius_and_its_frame_stays_whole()
    {
        var (renderer, window) = Gpu.CreatePresenting();
        using var shown = window;
        using var _ = renderer;
        window.CornerRadius = 12;
        Assert.Equal(RenderResult.Presented, renderer.Render(Squares(20), new Size(80, 50), 1, null));
        var frame = Gpu.Read(renderer).Pixels;
        var pixels = window.Read(80, 50);
        var faded = 0;
        for (var y = 0; y < 50; y++)
        {
            for (var x = 0; x < 80; x++)
            {
                var (pastX, pastY) = (MathF.Abs(x + 0.5f - 40) - 28, MathF.Abs(y + 0.5f - 25) - 13);
                var distance = pastX > 0 && pastY > 0 ? MathF.Sqrt((pastX * pastX) + (pastY * pastY)) : 0;
                var at = ((y * 80) + x) * 4;
                Assert.Equal(255, frame[at + 3]);
                if (distance > 12.5f)
                {
                    Assert.Equal(0, BitConverter.ToInt32(pixels, at));
                }
                else if (distance < 11.5f)
                {
                    Assert.Equal(BitConverter.ToInt32(frame, at), BitConverter.ToInt32(pixels, at));
                }
                else
                {
                    Assert.InRange(pixels[at + 3], 255 * (12.5f - distance) - 1, 255 * (12.5f - distance) + 1);
                    faded++;
                }
            }
        }
        Assert.True(faded >= 4 * 12, $"{faded} pixels were faded along the corners.");

        window.CornerRadius = 0;
        Assert.Equal(RenderResult.Presented, renderer.Render(Squares(20), new Size(80, 50), 1, null));
        Assert.Equal(Gpu.Read(renderer).Pixels, window.Read(80, 50));
    }
}
