using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Interop.Linux;
using Cis.Testing;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.OpenGL.Tests;

/// <summary>The first things a renderer must get right, each telling apart a different way of getting it wrong.</summary>
/// <remarks>The colors are pure primaries rather than <see cref="Colors"/>' system tints, so each channel is all or nothing.</remarks>
public class RendererTests
{
    /// <summary>
    /// A renderer made for tests (validating) has a debug context, so the checks of what the driver reports, made after
    /// every frame and read-back, are made rather than quietly skipped; a renderer for an app's frames has none.
    /// </summary>
    [Fact]
    public void A_validating_renderer_has_a_debug_context_and_an_apps_renderer_has_none()
    {
        using var validating = Gpu.CreateRenderer();
        using var plain = GLRenderer.TryCreate(null, new MaskAtlas()) ?? throw new InvalidOperationException("EGL made no context this time.");
        TestContext.Current.TestOutputHelper?.WriteLine($"The renderers draw with {validating.DeviceName}.");
        Assert.True(validating.OnDebugContext);
        Assert.False(plain.OnDebugContext);
    }

    [Fact]
    public void A_rectangle_fills_exactly_the_pixels_it_covers_over_the_background()
    {
        var scene = Record(ctx => ctx.FillRectangle(new Rect(2, 1, 3, 2), Color.FromRgba(255, 0, 0, 255)), Colors.White);
        using var renderer = Gpu.CreateRenderer();
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(8, 4), 1, null));
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"The process's first context compiled and linked the program in {GLRenderer.ShaderCompileTime.TotalMilliseconds:F0} ms.");
        var image = Gpu.Read(renderer);
        Assert.Equal((8, 4), (image.Width, image.Height));
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var inside = x is >= 2 and < 5 && y is >= 1 and < 3;
                Assert.Equal(inside ? ((byte)0, (byte)0, (byte)255, (byte)255) : ((byte)255, (byte)255, (byte)255, (byte)255), image.PixelAt(x, y));
            }
        }
    }

    [Fact]
    public void Half_transparent_color_blends_over_what_is_drawn_before_it()
    {
        var scene = Record(ctx =>
        {
            ctx.FillRectangle(new Rect(0, 0, 4, 4), Color.FromRgba(0, 0, 255, 255));
            ctx.FillRectangle(new Rect(0, 0, 4, 4), Color.FromRgba(255, 0, 0, 128));
        }, Colors.White);
        using var renderer = Gpu.CreateRenderer();
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(4, 4), 1, null));
        var (b, g, r, a) = Gpu.Read(renderer).PixelAt(1, 1);
        Assert.Equal(255, a);
        Assert.Equal(0, g);
        Assert.InRange(r, 127, 129);
        Assert.InRange(b, 126, 128);
    }

    [Fact]
    public void Frames_are_drawn_again_into_the_same_texture_and_read_back_each_time()
    {
        using var renderer = Gpu.CreateRenderer();
        foreach (var (r, g, b) in new (byte, byte, byte)[] { (255, 0, 0), (0, 200, 0), (10, 20, 250) })
        {
            Assert.Equal(RenderResult.Presented, renderer.Render(Record(_ => { }, Color.FromRgba(r, g, b, 255)), new Size(3, 2), 1, null));
            Assert.Equal((b, g, r, (byte)255), Gpu.Read(renderer).PixelAt(2, 1));
        }
        Assert.True(renderer.FinishFrames());
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"The GPU finished {renderer.GpuTimeSpent.Frames} frames in {renderer.GpuTimeSpent.Milliseconds:F3} ms.");
        Assert.Equal(3, renderer.GpuTimeSpent.Frames);
        // Timed, and a time a frame of six pixels can take even on a software device.
        Assert.InRange(renderer.GpuTimeSpent.Milliseconds, 0, 3000);
    }

    /// <summary>
    /// On a debug context a GL error fails the frame, naming what the driver said: the check the validating renderer
    /// makes after every frame and read-back does catch what it is there for.
    /// </summary>
    [Fact]
    public void A_gl_error_on_the_debug_context_is_reported()
    {
        using var renderer = Gpu.CreateRenderer();
        Assert.Equal(RenderResult.Presented, renderer.Render(Record(_ => { }, Colors.White), new Size(4, 4), 1, null));
        using (renderer.Device.Use())
        {
            // No texture has this name.
            GL.glBindTextureUnit(0, 0x7FFFFFFF);
            var thrown = Assert.Throws<InvalidOperationException>(() => renderer.Device.ThrowIfDebugOutputComplained("a test bound a texture that doesn't exist"));
            Assert.Contains("GL_INVALID_OPERATION", thrown.Message);
            // Told once: the next check finds nothing.
            renderer.Device.ThrowIfDebugOutputComplained("the error was told");
        }
        Assert.Equal(RenderResult.Presented, renderer.Render(Record(_ => { }, Colors.Black), new Size(4, 4), 1, null));
    }

    /// <summary>
    /// The context belongs to no thread: a renderer drawn on one thread, read back on another and drawn again on a
    /// third leaves nothing current on any of them, so the next may take it.
    /// </summary>
    [Fact]
    public void A_renderer_moves_between_threads_and_leaves_none_of_them_holding_its_context()
    {
        using var renderer = Gpu.CreateRenderer();
        RenderedImage? image = null;
        foreach (var (r, g, b) in new (byte, byte, byte)[] { (255, 0, 0), (0, 0, 255) })
        {
            var color = Color.FromRgba(r, g, b, 255);
            OnThread(() =>
            {
                Assert.Equal(RenderResult.Presented, renderer.Render(Record(_ => { }, color), new Size(4, 4), 1, null));
                Assert.Equal(0, Egl.eglGetCurrentContext());
            });
            OnThread(() =>
            {
                image = Gpu.Read(renderer);
                Assert.Equal(0, Egl.eglGetCurrentContext());
            });
            Assert.Equal((b, g, r, (byte)255), image!.PixelAt(3, 3));
        }
    }

    /// <summary>
    /// Code that has its own context current on the thread (another GL library, another renderer's frame under way)
    /// finds it current again after a frame of this renderer, with the API it had bound.
    /// </summary>
    [Fact]
    public void A_frame_puts_back_the_context_and_api_the_thread_had_current()
    {
        using var renderer = Gpu.CreateRenderer();
        using var other = GLDevice.TryCreate(null, debug: false) ?? throw new InvalidOperationException("EGL made no context this time.");
        OnThread(() =>
        {
            using (other.Use())
            {
                Assert.Equal(other.Context, Egl.eglGetCurrentContext());
                Assert.Equal(RenderResult.Presented, renderer.Render(Record(_ => { }, Colors.White), new Size(4, 4), 1, null));
                Assert.Equal(other.Context, Egl.eglGetCurrentContext());
                _ = Gpu.Read(renderer);
                Assert.Equal(other.Context, Egl.eglGetCurrentContext());
            }
            Assert.Equal(0, Egl.eglGetCurrentContext());
            // The thread had OpenGL ES bound, EGL's default: still bound after a frame.
            Assert.Equal(Egl.EGL_OPENGL_ES_API, Egl.eglQueryAPI());
            Assert.Equal(RenderResult.Presented, renderer.Render(Record(_ => { }, Colors.Black), new Size(4, 4), 1, null));
            Assert.Equal(Egl.EGL_OPENGL_ES_API, Egl.eglQueryAPI());
        });
    }

    /// <summary>A renderer whose frame is under way on one thread can't be used from another: it says so.</summary>
    [Fact]
    public void Using_a_renderer_from_a_second_thread_during_a_frame_throws()
    {
        using var renderer = Gpu.CreateRenderer();
        Assert.Equal(RenderResult.Presented, renderer.Render(Record(_ => { }, Colors.White), new Size(4, 4), 1, null));
        using (renderer.Device.Use())
        {
            Exception? thrown = null;
            OnThread(() => thrown = Caught(() => Gpu.Read(renderer)));
            Assert.IsType<EglException>(thrown);
        }
        // Let go of, it works again.
        _ = Gpu.Read(renderer);
    }

    private static Exception? Caught(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    private static void OnThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        thread.Start();
        thread.Join();
        if (failure is not null) throw new AggregateException(failure);
    }
}
