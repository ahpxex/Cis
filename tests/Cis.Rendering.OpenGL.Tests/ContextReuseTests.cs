using Cis.Graphics;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.OpenGL.Tests;

/// <summary>
/// Contexts outlive their renderers (<see cref="GLContext"/>): a renderer disposed gives its context to the next one made
/// on the same display, whatever thread either is on, as a window opened after another closed takes its context; a lost
/// context is destroyed instead; and the display's last renderer takes the idle contexts with it. Each test has a
/// Wayland connection of its own, so a display of its own that no other test makes renderers on.
/// </summary>
public sealed class ContextReuseTests
{
    private static Scene Frame(int i) => Record(ctx => ctx.FillRectangle(new Rect(i % 20, 4, 10, 10), Colors.Red), Colors.White);

    /// <summary>
    /// Like an app whose main window stays open while others open and close, each on a render thread of its own: every
    /// window after the first that closed draws on that one's context, and shows its frames there.
    /// </summary>
    [Fact]
    public void A_window_opened_after_another_closed_takes_its_context_on_a_thread_of_its_own()
    {
        using var connection = new WaylandTestConnection(Gpu.RequireCompositor());
        using var main = Gpu.CreateRenderer(presenter: new WaylandTestPresenter(connection));
        Assert.Equal(RenderResult.Presented, main.Render(Frame(0), new Size(40, 30), 1, null));
        GLContext? handedOn = null;
        for (var i = 0; i < 4; i++)
        {
            OnThread(() =>
            {
                var window = new WaylandTestPresenter(connection);
                using var renderer = Gpu.CreateRenderer(presenter: window);
                Assert.NotSame(main.Device.Held, renderer.Device.Held);
                handedOn ??= renderer.Device.Held;
                Assert.Same(handedOn, renderer.Device.Held);
                for (var f = 0; f < 3; f++)
                {
                    Assert.Equal(RenderResult.Presented, renderer.Render(Frame(i + f), new Size(40 + i, 30), 1, null));
                    var (frame, shown) = (Gpu.Read(renderer).Pixels, window.Read(renderer.PixelWidth, renderer.PixelHeight));
                    // Seen once, on CI, black: which window and frame it was, and whether all of it, says where to look.
                    Assert.True(frame.AsSpan().SequenceEqual(shown),
                        $"Window {i}, frame {f} of {renderer.PixelWidth} x {renderer.PixelHeight}: {frame.Zip(shown).Count(static bytes => bytes.First != bytes.Second)} of {frame.Length} bytes " +
                        $"the window was given aren't the frame's; {shown.Count(static value => value == 0)} are zero.");
                }
            });
        }
        // The main window still draws on its own.
        Assert.Equal(RenderResult.Presented, main.Render(Frame(1), new Size(40, 30), 1, null));
    }

    /// <summary>A context a renderer lost isn't given to the next: it gets a new one, which works.</summary>
    [Fact]
    public void A_lost_context_is_destroyed_rather_than_handed_on()
    {
        using var connection = new WaylandTestConnection(Gpu.RequireCompositor());
        using var main = Gpu.CreateRenderer(presenter: new WaylandTestPresenter(connection));
        GLContext lostContext;
        using (var lost = Gpu.CreateRenderer(presenter: new WaylandTestPresenter(connection)))
        {
            Assert.Equal(RenderResult.Presented, lost.Render(Frame(0), new Size(40, 30), 1, null));
            lostContext = lost.Device.Held;
            lost.SimulateDeviceLoss();
            Assert.Equal(RenderResult.DeviceLost, lost.Render(Frame(1), new Size(40, 30), 1, null));
        }
        using var next = Gpu.CreateRenderer(presenter: new WaylandTestPresenter(connection));
        Assert.NotSame(lostContext, next.Device.Held);
        Assert.Equal(RenderResult.Presented, next.Render(Frame(2), new Size(40, 30), 1, null));
    }

    /// <summary>
    /// When the last renderer on a display is disposed the display is terminated, its idle contexts destroyed first
    /// (a Wayland display must be terminated before its connection closes): a renderer made there afterwards gets a new
    /// context, and windows drawn side by side each have their own.
    /// </summary>
    [Fact]
    public void The_last_renderer_on_a_display_takes_its_idle_contexts_with_it()
    {
        using var connection = new WaylandTestConnection(Gpu.RequireCompositor());
        GLContext before;
        using (var first = Gpu.CreateRenderer(presenter: new WaylandTestPresenter(connection)))
        using (var second = Gpu.CreateRenderer(presenter: new WaylandTestPresenter(connection)))
        {
            Assert.NotSame(first.Device.Held, second.Device.Held);
            Assert.Equal(RenderResult.Presented, first.Render(Frame(0), new Size(40, 30), 1, null));
            Assert.Equal(RenderResult.Presented, second.Render(Frame(1), new Size(40, 30), 1, null));
            before = second.Device.Held;
        }
        using var after = Gpu.CreateRenderer(presenter: new WaylandTestPresenter(connection));
        Assert.NotSame(before, after.Device.Held);
        Assert.Equal(RenderResult.Presented, after.Render(Frame(2), new Size(40, 30), 1, null));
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
