using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Rendering.D3D11;

namespace Cis.Platform.Windows;

/// <summary>Draws with the Direct3D 11 renderer into the window's swap chain (<see cref="SwapChainPresenter"/>).</summary>
/// <remarks>
/// <para>
/// Every frame is presented by the render thread, synchronous ones too: Windows has no transaction for a frame to
/// join, as Core Animation has on macOS. What keeps a resized window's content with its edge is that the UI thread
/// waits, inside the size message, until the render thread has presented the frame of the new size
/// (<see cref="RenderLoop.WaitIdle"/>); <see cref="ShowScheduled"/> has nothing left to do. That wait answers the
/// messages other threads send the UI thread (<see cref="SentMessageWait"/>), so whatever the swap chain or the driver
/// sends the window while the render thread makes or presents it can't deadlock.
/// </para>
/// <para>
/// The swap chain is made with the surface, at the window's size, so a window that can't have one (in a session
/// without a desktop to compose) draws with the CPU renderer from its first frame.
/// </para>
/// <para>
/// The compositor keeps what the swap chain showed last: when the system asks the window to paint
/// (<c>WM_PAINT</c>), there is nothing to copy.
/// </para>
/// </remarks>
internal sealed class D3D11WindowSurface : IRenderSurface
{
    private readonly D3D11Renderer _renderer;

    private D3D11WindowSurface(D3D11Renderer renderer) => _renderer = renderer;

    /// <summary>
    /// Creates the surface for <paramref name="window"/>, or returns null when there is no Direct3D 11 device at
    /// feature level 11_0, or the window can't have a swap chain. A <paramref name="composed"/> window (see-through,
    /// with no surface of its own) gets a composition swap chain (<see cref="SwapChainPresenter.Composed"/>).
    /// </summary>
    public static unsafe D3D11WindowSurface? TryCreate(nint window, bool composed)
    {
        var presenter = new SwapChainPresenter(window, composed);
        D3D11Renderer? renderer;
        try
        {
            renderer = D3D11Renderer.TryCreate(presenter, new MaskAtlas());
        }
        catch
        {
            presenter.Dispose();
            throw;
        }
        if (renderer is null)
        {
            presenter.Dispose();
            return null;
        }
        // The renderer owns the presenter from here.
        try
        {
            Interop.Windows.User32.RECT client;
            _ = Interop.Windows.User32.GetClientRect(window, &client);
            if (presenter.TryCreate(Math.Max(1, client.Width), Math.Max(1, client.Height))) return new D3D11WindowSurface(renderer);
        }
        catch
        {
            renderer.Dispose();
            throw;
        }
        renderer.Dispose();
        return null;
    }

    public string Name => "Direct3D 11";

    public long GpuMemory => _renderer.DeviceAllocatedSize;

    public RendererCaches Caches => _renderer.Caches;

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage, bool synchronous) => _renderer.Render(scene, size, scale, damage);

    /// <summary>Synchronous frames were presented by the render thread already (see the remarks).</summary>
    public void ShowScheduled()
    {
    }

    /// <summary>Presents are queued as they are made: nothing to wait for.</summary>
    public void WaitUntilScheduled()
    {
    }

    public CapturedFrame? Capture(float scale)
    {
        var (width, height) = (_renderer.PixelWidth, _renderer.PixelHeight);
        if (width == 0 || height == 0) return null;
        var pixels = new byte[width * height * 4];
        return _renderer.TryReadPixels(pixels) ? new CapturedFrame(width, height, scale, pixels) : null;
    }

    /// <summary>Disposes the renderer, which releases the swap chain before its device.</summary>
    public void Dispose() => _renderer.Dispose();
}
