using Cis.Interop.Windows;
using Direct3D = Cis.Interop.Windows.D3D11;

namespace Cis.Rendering.D3D11;

/// <summary>
/// Shows frames drawn on the CPU in a see-through window: a window made with <c>WS_EX_NOREDIRECTIONBITMAP</c> has no
/// surface GDI could copy into, only what DirectComposition shows over it, so the frame's pixels are uploaded into a
/// composition swap chain (<see cref="SwapChainPresenter.Composed"/>), which the compositor blends by their alpha.
/// </summary>
/// <remarks>
/// <para>
/// It has a Direct3D 11 device of its own that does nothing but take the uploads: no shaders, no state. Any feature
/// level from 10_0 does, and where there is no hardware device the system's software rasterizer (WARP), which every
/// Windows has: the window needs a device only to hand frames to the compositor. A CPU renderer draws there because
/// no device could draw the scene (none at 11_0) or because it was asked to (<c>CIS_RENDERER=software</c>).
/// </para>
/// <para>
/// The swap chain discards a buffer once shown, so each frame is uploaded whole (<c>UpdateSubresource</c>); its
/// latency is kept to one frame, as the GPU renderer's is. Used by one thread, the window's render thread.
/// </para>
/// </remarks>
internal sealed unsafe class CompositionUploader : IDisposable
{
    private readonly nint _window;
    private ID3D11Device* _device;
    private ID3D11DeviceContext* _context;
    private SwapChainPresenter? _presenter;

    private CompositionUploader(nint window, ID3D11Device* device, ID3D11DeviceContext* context)
    {
        _window = window;
        _device = device;
        _context = context;
    }

    /// <summary>
    /// The uploader for <paramref name="window"/> (made with <c>WS_EX_NOREDIRECTIONBITMAP</c>), its buffers
    /// <paramref name="width"/> x <paramref name="height"/> pixels, or null when the system can make no device or the
    /// window's session has no desktop to compose.
    /// </summary>
    public static CompositionUploader? TryCreate(nint window, int width, int height)
    {
        var device = TryCreateDevice(out var context);
        if (device is null) return null;
        var uploader = new CompositionUploader(window, device, context);
        try
        {
            if (uploader.TryMakePresenter(width, height)) return uploader;
        }
        catch
        {
            uploader.Dispose();
            throw;
        }
        uploader.Dispose();
        return null;
    }

    /// <summary>
    /// Whether a see-through window could be shown: a device can be made and a composition swap chain made on it, which
    /// a session without a desktop to compose (a service's) can't. Asked once, before a window that would need it is
    /// made, as the window can't change whether it has a surface of its own once made.
    /// </summary>
    public static bool CanCompose()
    {
        var device = TryCreateDevice(out var context);
        if (device is null) return false;
        IDCompositionDevice* composition = null;
        IDXGISwapChain1* swapChain = null;
        IDXGIFactory2* factory = null;
        try
        {
            factory = SwapChainPresenter.FactoryOf(device);
            var desc = SwapChainPresenter.CompositionDesc(1, 1);
            if (factory->CreateSwapChainForComposition((IUnknown*)device, &desc, null, &swapChain) < 0) return false;
            composition = DComp.CreateDevice((IUnknown*)device);
            return true;
        }
        catch (WindowsException)
        {
            return false;
        }
        finally
        {
            Com.Release(ref composition);
            Com.Release(ref swapChain);
            Com.Release(ref factory);
            Com.Release(ref context);
            Com.Release(ref device);
        }
    }

    private bool TryMakePresenter(int width, int height)
    {
        var presenter = new SwapChainPresenter(_window, composed: true);
        presenter.Attach(_device);
        try
        {
            if (!presenter.TryCreate(width, height))
            {
                presenter.Dispose();
                return false;
            }
        }
        catch
        {
            presenter.Dispose();
            throw;
        }
        _presenter = presenter;
        return true;
    }

    /// <summary>
    /// Shows <paramref name="pixels"/>, premultiplied BGRA8 rows from the top, <paramref name="width"/> x
    /// <paramref name="height"/>. False when it wasn't shown: the display took no frame in time, or the device went
    /// away, in which case it is made again for the next frame.
    /// </summary>
    public bool Show(ReadOnlySpan<byte> pixels, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (pixels.Length < width * height * 4) throw new ArgumentException("The pixels are fewer than the size says.", nameof(pixels));
        if (_presenter is null && !Remake(width, height)) return false;
        var presenter = _presenter!;
        if (presenter.Width != width || presenter.Height != height) presenter.Resize(width, height);
        if (!presenter.TryAcquire(out var buffer)) return false;
        try
        {
            fixed (byte* data = pixels) _context->UpdateSubresource((ID3D11Resource*)buffer, 0, null, data, (uint)(width * 4), 0);
        }
        finally
        {
            Com.Release(ref buffer);
        }
        var hr = presenter.Present();
        if (hr is Dxgi.ErrorDeviceRemoved or Dxgi.ErrorDeviceReset)
        {
            Release();
            return false;
        }
        Com.ThrowIfFailed(hr, "IDXGISwapChain::Present");
        return true;
    }

    /// <summary>The device went away: a new one and a new swap chain, before the next frame.</summary>
    private bool Remake(int width, int height)
    {
        var device = TryCreateDevice(out var context);
        if (device is null) return false;
        _device = device;
        _context = context;
        if (TryMakePresenter(width, height)) return true;
        Release();
        return false;
    }

    private void Release()
    {
        _presenter?.Dispose();
        _presenter = null;
        Com.Release(ref _context);
        Com.Release(ref _device);
    }

    /// <summary>A hardware device at 10_0 or later, else WARP; null when there is neither.</summary>
    private static ID3D11Device* TryCreateDevice(out ID3D11DeviceContext* context)
    {
        var levels = stackalloc D3DFeatureLevel[] { D3DFeatureLevel.Level11_0, D3DFeatureLevel.Level10_1, D3DFeatureLevel.Level10_0 };
        var flags = D3D11CreateDeviceFlags.BgraSupport | D3D11CreateDeviceFlags.SingleThreaded;
        foreach (var driver in (ReadOnlySpan<D3DDriverType>)[D3DDriverType.Hardware, D3DDriverType.Warp])
        {
            ID3D11Device* device;
            ID3D11DeviceContext* immediate;
            D3DFeatureLevel level;
            if (Direct3D.D3D11CreateDevice(null, driver, 0, flags, levels, 3, Direct3D.SdkVersion, &device, &level, &immediate) < 0) continue;
            context = immediate;
            return device;
        }
        context = null;
        return null;
    }

    /// <summary>Releases the swap chain, which takes the window's composition with it, then the device.</summary>
    public void Dispose()
    {
        if (_device is not null) _context->Flush();
        Release();
    }
}
