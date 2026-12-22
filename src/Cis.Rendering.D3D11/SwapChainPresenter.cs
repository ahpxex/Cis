using Cis.Interop.Windows;

namespace Cis.Rendering.D3D11;

/// <summary>
/// Presents a <see cref="D3D11Renderer"/>'s frames in a window, through a flip-model swap chain made for its
/// <c>HWND</c>.
/// </summary>
/// <remarks>
/// <para>
/// The swap chain has two BGRA8 buffers, which the renderer draws into in turn. It is the flip model with discard:
/// a buffer's contents are undefined once shown, which is what the renderer expects of a display's buffer (each shown
/// frame is copied into it whole from the renderer's frame texture), and the compositor takes the buffer as it is,
/// without a copy of its own. The buffers are shown at their own size, never stretched (<see cref="Dxgi.ScalingNone"/>):
/// while the window grows faster than frames come, the edge shows the window's background rather than a stretched
/// frame. Alpha is ignored: a window's swap chain is opaque.
/// </para>
/// <para>
/// A window that is see-through (<see cref="Composed"/>: made with <c>WS_EX_NOREDIRECTIONBITMAP</c>, so it has no
/// surface of its own) gets a composition swap chain instead, shown by a DirectComposition visual over the window: its
/// pixels are premultiplied, which the renderer's are, and the compositor blends them over what is behind the window.
/// A composition swap chain is always stretched to what shows it; while the window changes size the UI thread waits
/// for the frame of the new size, so a stretched frame shows only if frames stop coming.
/// </para>
/// <para>
/// Frames are paced by the platform's clock, which ticks with the compositor; the swap chain only keeps its queue to
/// one frame (<c>SetMaximumFrameLatency</c>), so what is shown is never more than a frame behind what was drawn.
/// <see cref="TryAcquire"/> waits on the swap chain's latency event, as a Metal layer's <c>nextDrawable</c> waits for
/// a free drawable, and gives up after a second; each present then waits for the vertical blank (sync interval 1), so
/// no frame replaces another before it was shown.
/// </para>
/// <para>
/// DXGI is told to leave the window's messages alone (<see cref="Dxgi.MwaNoWindowChanges"/>): it would otherwise
/// take the window full screen on Alt+Enter. Made, resized, presented and released on the render thread, the swap
/// chain sent the window no message in the window tests and the Gallery's smoke runs on Windows 11 (traced on the VM,
/// 2026-12-22); the UI thread's waits for the render thread answer sent messages regardless, so the owner doesn't rely
/// on that.
/// </para>
/// <para>
/// A window in a session without a desktop to compose (a service's, or one over SSH) can't have a swap chain: the
/// owner makes it first (<see cref="TryCreate"/>), before any frame, and draws some other way when it can't.
/// </para>
/// <para>
/// A window has one flip-model swap chain at a time: the device's work is flushed and the swap chain released
/// (<see cref="Dispose"/>) before another renderer makes a new one for the same window, after a lost device.
/// </para>
/// </remarks>
internal sealed unsafe class SwapChainPresenter : ID3D11Presenter
{
    private const int BufferCount = 2;
    private const uint Flags = Dxgi.SwapChainFlagFrameLatencyWaitableObject;

    /// <summary>How long <see cref="TryAcquire"/> waits for the display, as long as <c>nextDrawable</c> does on macOS.</summary>
    private const uint AcquireTimeoutMilliseconds = 1000;

    private readonly nint _window;
    private ID3D11Device* _device;
    private IDXGISwapChain1* _swapChain;
    private IDCompositionDevice* _composition;
    private IDCompositionTarget* _target;
    private IDCompositionVisual* _visual;
    private nint _latency;
    private bool _disposed;

    /// <param name="window">The window's handle; it must outlive the presenter.</param>
    /// <param name="composed">
    /// Whether the window is see-through, made with <c>WS_EX_NOREDIRECTIONBITMAP</c>: its frames are shown with their
    /// alpha by a composition swap chain (see the remarks).
    /// </param>
    public SwapChainPresenter(nint window, bool composed = false)
    {
        if (window == 0) throw new ArgumentException("A window is required.", nameof(window));
        _window = window;
        Composed = composed;
    }

    /// <summary>Whether the frames are shown with their alpha, through a DirectComposition visual over the window.</summary>
    public bool Composed { get; }

    public int Width { get; private set; }

    public int Height { get; private set; }

    /// <summary>How many presents found nothing of the window visible (<see cref="Dxgi.StatusOccluded"/>), for tests.</summary>
    internal int Occluded { get; private set; }

    public void Attach(ID3D11Device* device)
    {
        if (_device is not null && _device != device) throw new InvalidOperationException("The presenter is attached to another device.");
        _device = device;
    }

    /// <summary>
    /// Makes the swap chain, its buffers <paramref name="width"/> x <paramref name="height"/> pixels, once the presenter
    /// is attached to the renderer's device and before the renderer's first frame. False when the window's session has
    /// no desktop to compose (<see cref="Dxgi.ErrorNotCurrentlyAvailable"/>): it can show no swap chain. Throws on other
    /// failures.
    /// </summary>
    public bool TryCreate(int width, int height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (_device is null) throw new InvalidOperationException("Attach the presenter to the renderer's device first.");
        if (_swapChain is not null) throw new InvalidOperationException("The swap chain was made already.");
        if (!Create(width, height)) return false;
        (Width, Height) = (width, height);
        return true;
    }

    public void Resize(int width, int height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (_swapChain is null) throw new InvalidOperationException("Make the swap chain (TryCreate) before the renderer's first frame.");
        var hr = _swapChain->ResizeBuffers(0, (uint)width, (uint)height, DxgiFormat.Unknown, Flags);
        // A removed device can't resize; the frame finds the device gone (BeginFrame) and the renderer is remade.
        if (hr is Dxgi.ErrorDeviceRemoved or Dxgi.ErrorDeviceReset) return;
        Com.ThrowIfFailed(hr, "IDXGISwapChain::ResizeBuffers");
        (Width, Height) = (width, height);
    }

    private bool Create(int width, int height)
    {
        var factory = FactoryOf(_device);
        try
        {
            var desc = Composed ? CompositionDesc(width, height) : WindowDesc(width, height);
            IDXGISwapChain1* swapChain;
            if (Composed)
            {
                var hr = factory->CreateSwapChainForComposition((IUnknown*)_device, &desc, null, &swapChain);
                if (hr == Dxgi.ErrorNotCurrentlyAvailable) return false;
                Com.ThrowIfFailed(hr, "IDXGIFactory2::CreateSwapChainForComposition");
                _swapChain = swapChain;
                Compose();
            }
            else
            {
                var hr = factory->CreateSwapChainForHwnd((IUnknown*)_device, _window, &desc, null, null, &swapChain);
                if (hr == Dxgi.ErrorNotCurrentlyAvailable) return false;
                Com.ThrowIfFailed(hr, "IDXGIFactory2::CreateSwapChainForHwnd");
                _swapChain = swapChain;
                Com.ThrowIfFailed(factory->MakeWindowAssociation(_window, Dxgi.MwaNoWindowChanges | Dxgi.MwaNoAltEnter), "IDXGIFactory::MakeWindowAssociation");
            }
        }
        finally
        {
            Com.Release(ref factory);
        }

        var iid = IDXGISwapChain2.Iid;
        IDXGISwapChain2* latency;
        Com.ThrowIfFailed(((IUnknown*)_swapChain)->QueryInterface(&iid, (void**)&latency), "IDXGISwapChain1::QueryInterface (IDXGISwapChain2)");
        try
        {
            Com.ThrowIfFailed(latency->SetMaximumFrameLatency(1), "IDXGISwapChain2::SetMaximumFrameLatency");
            _latency = latency->GetFrameLatencyWaitableObject();
            if (_latency == 0) throw new WindowsException("IDXGISwapChain2::GetFrameLatencyWaitableObject gave no event.", 0);
        }
        finally
        {
            Com.Release(ref latency);
        }
        return true;
    }

    /// <summary>The description of a window's swap chain: opaque, shown at its own size.</summary>
    private static DxgiSwapChainDesc1 WindowDesc(int width, int height) => new()
    {
        Width = (uint)width,
        Height = (uint)height,
        Format = DxgiFormat.B8G8R8A8Unorm,
        SampleDesc = new DxgiSampleDesc { Count = 1 },
        BufferUsage = Dxgi.UsageRenderTargetOutput,
        BufferCount = BufferCount,
        Scaling = Dxgi.ScalingNone,
        SwapEffect = Dxgi.SwapEffectFlipDiscard,
        AlphaMode = Dxgi.AlphaModeIgnore,
        Flags = Flags,
    };

    /// <summary>
    /// The description of a composition swap chain (<see cref="Composed"/>): premultiplied, stretched (the only scaling
    /// it has), otherwise as a window's.
    /// </summary>
    internal static DxgiSwapChainDesc1 CompositionDesc(int width, int height)
    {
        var desc = WindowDesc(width, height);
        desc.Scaling = Dxgi.ScalingStretch;
        desc.AlphaMode = Dxgi.AlphaModePremultiplied;
        return desc;
    }

    /// <summary>
    /// Shows the composition swap chain over the window: a DirectComposition device of the renderer's device, a target
    /// for the window above its (absent) content, and a visual at its root showing the swap chain, committed once;
    /// presents need no commit of their own.
    /// </summary>
    private void Compose()
    {
        _composition = DComp.CreateDevice((IUnknown*)_device);
        IDCompositionTarget* target;
        Com.ThrowIfFailed(_composition->CreateTargetForHwnd(_window, topmost: true, &target), "IDCompositionDevice::CreateTargetForHwnd");
        _target = target;
        IDCompositionVisual* visual;
        Com.ThrowIfFailed(_composition->CreateVisual(&visual), "IDCompositionDevice::CreateVisual");
        _visual = visual;
        Com.ThrowIfFailed(_visual->SetContent((IUnknown*)_swapChain), "IDCompositionVisual::SetContent");
        Com.ThrowIfFailed(_target->SetRoot(_visual), "IDCompositionTarget::SetRoot");
        Com.ThrowIfFailed(_composition->Commit(), "IDCompositionDevice::Commit");
    }

    /// <summary>
    /// The factory that made the device's adapter, which the swap chain must come from (a factory of one's own would
    /// fail to make it for the device).
    /// </summary>
    internal static IDXGIFactory2* FactoryOf(ID3D11Device* device)
    {
        var iid = IDXGIDevice.Iid;
        IDXGIDevice* dxgiDevice;
        Com.ThrowIfFailed(((IUnknown*)device)->QueryInterface(&iid, (void**)&dxgiDevice), "ID3D11Device::QueryInterface (IDXGIDevice)");
        IDXGIAdapter1* adapter = null;
        try
        {
            Com.ThrowIfFailed(dxgiDevice->GetAdapter(&adapter), "IDXGIDevice::GetAdapter");
            iid = IDXGIFactory2.Iid;
            IDXGIFactory2* factory;
            Com.ThrowIfFailed(adapter->GetParent(&iid, (void**)&factory), "IDXGIAdapter::GetParent (IDXGIFactory2)");
            return factory;
        }
        finally
        {
            Com.Release(ref adapter);
            Com.Release(ref dxgiDevice);
        }
    }

    public bool TryAcquire(out ID3D11Texture2D* buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        buffer = null;
        if (_swapChain is null) throw new InvalidOperationException("Make the swap chain (TryCreate) before acquiring a buffer.");
        var waited = Kernel32.WaitForSingleObjectEx(_latency, AcquireTimeoutMilliseconds, 0);
        if (waited == Kernel32.WAIT_TIMEOUT) return false;
        if (waited != Kernel32.WAIT_OBJECT_0)
            throw new WindowsException($"Waiting for the swap chain's frame latency event failed: {waited:X}.", System.Runtime.InteropServices.Marshal.GetLastPInvokeError());
        var iid = ID3D11Texture2D.Iid;
        ID3D11Texture2D* texture;
        Com.ThrowIfFailed(_swapChain->GetBuffer(0, &iid, (void**)&texture), "IDXGISwapChain::GetBuffer");
        buffer = texture;
        return true;
    }

    public int Present()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var hr = _swapChain->Present(1, 0);
        if (hr == Dxgi.StatusOccluded) Occluded++;
        return hr;
    }

    /// <summary>
    /// Releases the swap chain. The renderer calls it once the device's work is flushed and before the device is
    /// released, so another swap chain can be made for the window right away.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_latency != 0) _ = Kernel32.CloseHandle(_latency);
        _latency = 0;
        // The window's target goes with the composition device, so another presenter can make one for it.
        Com.Release(ref _visual);
        Com.Release(ref _target);
        Com.Release(ref _composition);
        Com.Release(ref _swapChain);
        _device = null;
    }
}
