using Cis.Graphics;
using Cis.Interop.Windows;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.D3D11.Tests;

/// <summary>
/// A real window's swap chain (<see cref="SwapChainPresenter"/>) through a renderer's life on the debug layer: made,
/// resized, presented to, released, and made again for the same window by the next renderer, as after a lost device.
/// What the window then shows is the Windows backend's window tests' to check, in a desktop session. A session
/// without a desktop to compose (over SSH) can't have a swap chain, which the presenter says
/// (<see cref="SwapChainPresenter.TryCreate"/>): the test skips there, or fails with <c>CIS_REQUIRE_D3D11=1</c> (CI).
/// </summary>
public sealed unsafe class SwapChainTests
{
    [Fact]
    public void A_window_s_swap_chain_is_resized_presented_and_made_again_by_the_next_renderer()
    {
        Gpu.Require();
        var window = CreateWindow();
        try
        {
            var scene = Record(Everything, Colors.White);
            for (var renderer = 0; renderer < 3; renderer++)
            {
                var presenter = new SwapChainPresenter(window);
                var presenting = Gpu.CreateRenderer(presenter: presenter);
                try
                {
                    if (!presenter.TryCreate(240, 120))
                    {
                        presenting.Dispose();
                        NoDesktop();
                    }
                    var presented = 0;
                    foreach (var size in (ReadOnlySpan<Size>)[new(100, 76), new(160, 120), new(100, 76), new(240, 90)])
                    {
                        var result = presenting.Render(scene, size, 1, null);
                        Assert.True(result is RenderResult.Presented or RenderResult.Skipped, $"A frame of {size} gave {result}.");
                        if (result == RenderResult.Presented) presented++;
                        Assert.Equal(((int)size.Width, (int)size.Height), (presenter.Width, presenter.Height));
                    }
                    TestContext.Current.TestOutputHelper?.WriteLine(
                        $"Renderer {renderer + 1}: {presented} of 4 frames presented, {presenter.Occluded} of them with nothing of the window visible.");
                    Assert.True(presenting.FinishFrames());
                }
                catch
                {
                    // A frame that threw leaves the renderer mid-frame, which disposing it would report instead of the cause.
                    presenter.Dispose();
                    throw;
                }
                presenting.Dispose();
            }
        }
        finally
        {
            _ = User32.DestroyWindow(window);
        }
    }

    [Fact]
    public void A_presenter_wants_a_window_its_renderer_s_device_and_its_swap_chain_made_first()
    {
        Assert.Throws<ArgumentException>(() => new SwapChainPresenter(0));
        using var presenter = new SwapChainPresenter(1);
        Assert.Throws<InvalidOperationException>(() => presenter.TryCreate(10, 10));
        Assert.Throws<InvalidOperationException>(() => presenter.Resize(10, 10));
        Assert.Throws<InvalidOperationException>(() => presenter.TryAcquire(out _));
    }

    private static void NoDesktop()
    {
        const string Why = "This session has no desktop to compose a swap chain in (DXGI_ERROR_NOT_CURRENTLY_AVAILABLE).";
        if (Environment.GetEnvironmentVariable(Gpu.RequireVariable) == "1") Assert.Fail($"{Why} {Gpu.RequireVariable}=1 requires one.");
        Assert.Skip(Why);
    }

    /// <summary>A plain popup of the system's static class, shown without taking the focus, which nothing pumps: DXGI sends it no messages.</summary>
    private static nint CreateWindow()
    {
        const uint WS_EX_NOACTIVATE = 0x08000000;
        const uint WS_EX_TOOLWINDOW = 0x00000080;
        fixed (char* className = "STATIC")
        {
            var window = User32.CreateWindowExW(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, className, null, User32.WS_POPUP | User32.WS_VISIBLE,
                0, 0, 240, 120, 0, 0, 0, 0);
            Assert.True(window != 0, $"CreateWindowExW failed: {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()}.");
            return window;
        }
    }
}
