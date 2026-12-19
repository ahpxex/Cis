using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Graphics;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// A frame of a capture as the CPU reads it, on the system's thread it arrived on: premultiplied BGRA in rows
/// <see cref="Stride"/> bytes apart, valid only during the callback that is handed it.
/// </summary>
/// <param name="Pixels">The first row's first pixel.</param>
/// <param name="Stride">The bytes from one row to the next.</param>
/// <param name="Width">Its width in pixels: what the source showed.</param>
/// <param name="Height">Its height in pixels.</param>
/// <param name="Time">When the system took it, in 100-nanosecond units of the performance counter's clock.</param>
/// <param name="Scale">The source's pixels per logical unit, as it was when the capture started.</param>
internal readonly unsafe record struct WgcFrame(nint Pixels, int Stride, int Width, int Height, long Time, float Scale)
{
    /// <summary>
    /// Writes it as premultiplied RGBA into <paramref name="destination"/>, an image of <paramref name="width"/> ×
    /// <paramref name="height"/>: shrunk to fit where larger, its proportions kept, and centered; what it doesn't cover
    /// is cleared.
    /// </summary>
    public void WriteFitted(Span<byte> destination, int width, int height)
    {
        if (destination.Length != width * height * 4) throw new ArgumentException("The destination's size does not match the dimensions.", nameof(destination));
        var (fitWidth, fitHeight) = Width <= width && Height <= height ? (Width, Height) : BitmapScaler.Fit(Width, Height, width, height);
        if (fitWidth < width || fitHeight < height) destination.Clear();
        var stride = width * 4;
        var offset = ((((height - fitHeight) / 2) * width) + ((width - fitWidth) / 2)) * 4;
        var placed = destination[offset..];
        var source = new ReadOnlySpan<byte>((void*)Pixels, ((Height - 1) * Stride) + (Width * 4));
        if (fitWidth == Width && fitHeight == Height)
        {
            for (var y = 0; y < Height; y++) BgraPixels.SwapRedBlue(source.Slice(y * Stride, Width * 4), placed.Slice(y * stride, Width * 4));
            return;
        }
        // Averaged channel by channel, so it comes out BGRA, swapped where it lies.
        BitmapScaler.Downscale(source, Width, Height, Stride, placed, fitWidth, fitHeight, stride);
        for (var y = 0; y < fitHeight; y++)
        {
            var row = placed.Slice(y * stride, fitWidth * 4);
            BgraPixels.SwapRedBlue(row, row);
        }
    }
}

/// <summary>
/// The Direct3D 11 device captures are made on, shared by the app's captures, with uses counted: let go of once lost
/// (or the run ended) and no capture uses it.
/// </summary>
internal sealed unsafe class CaptureDevice
{
    private ID3D11Device* _device;
    private ID3D11DeviceContext* _context;
    private void* _runtimeDevice;
    // One for the platform's holding it as the shared device, one for each capture made on it.
    private int _uses = 1;
    private volatile bool _lost;

    private CaptureDevice(ID3D11Device* device, ID3D11DeviceContext* context, void* runtimeDevice)
    {
        _device = device;
        _context = context;
        _runtimeDevice = runtimeDevice;
    }

    /// <summary>Whether the device was lost (removed, reset): captures still on it end, and new ones are made on another.</summary>
    public bool IsLost => _lost;

    public ID3D11Device* Device => _device;

    public ID3D11DeviceContext* Context => _context;

    /// <summary>The Windows Runtime's device over it (<c>IDirect3DDevice</c>), which frame pools are made with.</summary>
    public void* RuntimeDevice => _runtimeDevice;

    /// <summary>A device on the GPU (WARP where there is none), the Windows Runtime's over it, its immediate context protected for several threads.</summary>
    public static CaptureDevice Create()
    {
        var levels = stackalloc D3DFeatureLevel[] { D3DFeatureLevel.Level11_0, D3DFeatureLevel.Level10_1, D3DFeatureLevel.Level10_0 };
        ID3D11Device* device = null;
        var hr = D3D11.D3D11CreateDevice(null, D3DDriverType.Hardware, 0, D3D11CreateDeviceFlags.BgraSupport, levels, 3, D3D11.SdkVersion, &device, null, null);
        if (hr < 0) hr = D3D11.D3D11CreateDevice(null, D3DDriverType.Warp, 0, D3D11CreateDeviceFlags.BgraSupport, levels, 3, D3D11.SdkVersion, &device, null, null);
        Com.ThrowIfFailed(hr, "D3D11CreateDevice");
        IDXGIDevice* dxgi = null;
        ID3D10Multithread* multithread = null;
        void* runtime = null;
        try
        {
            dxgi = Com.Query<ID3D11Device, IDXGIDevice>(device, IDXGIDevice.Iid);
            if (dxgi is null) throw new WindowsException("The Direct3D device has no IDXGIDevice.");
            multithread = Com.Query<ID3D11Device, ID3D10Multithread>(device, ID3D10Multithread.IID);
            if (multithread is not null) _ = multithread->SetMultithreadProtected(1);
            Com.ThrowIfFailed(GraphicsCapture.CreateDirect3D11DeviceFromDXGIDevice(dxgi, &runtime), "CreateDirect3D11DeviceFromDXGIDevice");
            ID3D11DeviceContext* context = null;
            device->GetImmediateContext(&context);
            var made = new CaptureDevice(device, context, runtime);
            device = null;
            runtime = null;
            return made;
        }
        finally
        {
            Com.Release(ref multithread);
            Com.Release(ref dxgi);
            if (runtime is not null) _ = ((IUnknown*)runtime)->Release();
            Com.Release(ref device);
        }
    }

    public void AddUse() => Interlocked.Increment(ref _uses);

    /// <summary>Marks it lost: a call on it failed because the device was removed.</summary>
    public void Lose() => _lost = true;

    /// <summary>Ends a use; the last lets go of the device.</summary>
    public void Release()
    {
        if (Interlocked.Decrement(ref _uses) != 0) return;
        if (_runtimeDevice is not null) _ = ((IUnknown*)_runtimeDevice)->Release();
        _runtimeDevice = null;
        Com.Release(ref _context);
        Com.Release(ref _device);
    }
}

/// <summary>
/// One capture of a monitor or window with <c>Windows.Graphics.Capture</c>: its item, a free-threaded frame pool, the
/// session, and the texture frames are read through; each frame is handed to <see cref="FrameArrived"/> on the system's
/// thread it arrived on, one at a time.
/// </summary>
/// <remarks>
/// Opened, started and closed on the UI thread (its device made beforehand off it); frames arrive on the system's
/// threads. Closing waits for a frame being read to be done with, then lets go of everything;
/// frames arriving after find it closed.
/// </remarks>
internal sealed unsafe partial class WgcCapture
{
    private readonly Lock _gate = new();
    private readonly CaptureSource _source;
    private readonly CaptureDevice _device;
    private readonly int _buffers;
    private readonly float _scale;
    private IGraphicsCaptureItem* _item;
    private IDirect3D11CaptureFramePool* _pool;
    private IGraphicsCaptureSession* _session;
    private ID3D11Texture2D* _staging;
    private SizeInt32 _poolSize;
    private SizeInt32 _stagingSize;
    private long _frameToken;
    private long _closedToken;
    private bool _closed;

    private WgcCapture(CaptureSource source, CaptureDevice device, int buffers, float scale)
    {
        _source = source;
        _device = device;
        _buffers = buffers;
        _scale = scale;
    }

    /// <summary>Hears each frame, on the system's thread, while the capture is open.</summary>
    public FrameHandler? FrameArrived { get; set; }

    /// <summary>Hears the source close (the window closed, the monitor went away), on the system's thread.</summary>
    public Action? SourceClosed { get; set; }

    /// <summary>Hears a frame that couldn't be read (the device lost), on the system's thread.</summary>
    public Action<Exception>? Failed { get; set; }

    /// <summary>The source's size in pixels as the capture started.</summary>
    public SizeInt32 ContentSize { get; private set; }

    /// <summary>The source's pixels per logical unit as the capture started: its monitor's.</summary>
    public float Scale => _scale;

    /// <summary>
    /// A capture of <paramref name="source"/>, its session set up and not started: <paramref name="buffers"/> frames in
    /// the pool, the pointer shown or not, without the border where the user allows it, and frames no more often than
    /// <paramref name="framesPerSecond"/> where the system takes that (Windows 11 24H2).
    /// </summary>
    /// <param name="device">The device to capture on, with a use the capture takes over: ended as it closes, or here if it fails.</param>
    /// <exception cref="CaptureSourceGoneException">The monitor or window is gone.</exception>
    /// <exception cref="WindowsException">The system couldn't capture it.</exception>
    /// <remarks>
    /// On the UI thread: the item made of a window there hears the window close (<see cref="SourceClosed"/>), where one
    /// made on a thread pool's thread never did on Windows 11.
    /// </remarks>
    public static WgcCapture Open(CaptureDevice device, CaptureSource source, int buffers, bool showsCursor, bool borderless, double? framesPerSecond)
    {
        if (WinCaptureSources.HandleOf(source) is not { } handle || !WinCaptureSources.Exists(source))
        {
            device.Release();
            throw new CaptureSourceGoneException(source);
        }
        var scale = WinScreens.ScaleOf(WinScreens.DpiOf(source.Kind == CaptureSourceKind.Display ? handle : MonitorFromWindow(handle, MONITOR_DEFAULTTONEAREST)));
        var capture = new WgcCapture(source, device, buffers, scale);
        try
        {
            capture.Make(handle, showsCursor, borderless, framesPerSecond);
        }
        catch
        {
            capture.Close();
            throw;
        }
        return capture;
    }

    private void Make(nint handle, bool showsCursor, bool borderless, double? framesPerSecond)
    {
        var interop = Toasts.Factory<IGraphicsCaptureItemInterop>(GraphicsCapture.ItemClass, IGraphicsCaptureItemInterop.IID);
        try
        {
            var iid = IGraphicsCaptureItem.IID;
            IGraphicsCaptureItem* item = null;
            var hr = _source.Kind == CaptureSourceKind.Display
                ? interop->CreateForMonitor(handle, &iid, (void**)&item)
                : interop->CreateForWindow(handle, &iid, (void**)&item);
            if (hr < 0 && !WinCaptureSources.Exists(_source)) throw new CaptureSourceGoneException(_source);
            Com.ThrowIfFailed(hr, _source.Kind == CaptureSourceKind.Display ? "IGraphicsCaptureItemInterop::CreateForMonitor" : "IGraphicsCaptureItemInterop::CreateForWindow");
            _item = item;
        }
        finally
        {
            Com.Release(ref interop);
        }
        SizeInt32 size;
        Com.ThrowIfFailed(_item->GetSize(&size), "IGraphicsCaptureItem::get_Size");
        if (size.Width < 1 || size.Height < 1) throw new InvalidOperationException("The window shows nothing to capture: it has no size.");
        ContentSize = size;
        _poolSize = size;

        var statics = Toasts.Factory<IDirect3D11CaptureFramePoolStatics2>(GraphicsCapture.FramePoolClass, IDirect3D11CaptureFramePoolStatics2.IID);
        try
        {
            IDirect3D11CaptureFramePool* pool = null;
            Com.ThrowIfFailed(statics->CreateFreeThreaded(_device.RuntimeDevice, GraphicsCapture.PixelFormatBgra8, _buffers, size, &pool), "Direct3D11CaptureFramePool.CreateFreeThreaded");
            _pool = pool;
        }
        finally
        {
            Com.Release(ref statics);
        }
        IGraphicsCaptureSession* session = null;
        Com.ThrowIfFailed(_pool->CreateCaptureSession(_item, &session), "IDirect3D11CaptureFramePool::CreateCaptureSession");
        _session = session;

        // Each setting where this Windows has it: the pointer from 2004, the border from 2104, the interval from 24H2.
        var cursor = Com.Query<IGraphicsCaptureSession, IGraphicsCaptureSession2>(_session, IGraphicsCaptureSession2.IID);
        if (cursor is not null)
        {
            _ = cursor->PutIsCursorCaptureEnabled(showsCursor ? (byte)1 : (byte)0);
            Com.Release(ref cursor);
        }
        if (borderless)
        {
            var border = Com.Query<IGraphicsCaptureSession, IGraphicsCaptureSession3>(_session, IGraphicsCaptureSession3.IID);
            if (border is not null)
            {
                _ = border->PutIsBorderRequired(0);
                Com.Release(ref border);
            }
        }
        if (framesPerSecond is { } rate)
        {
            var interval = Com.Query<IGraphicsCaptureSession, IGraphicsCaptureSession5>(_session, IGraphicsCaptureSession5.IID);
            if (interval is not null)
            {
                _ = interval->PutMinUpdateInterval((long)Math.Round(TimeSpan.TicksPerSecond / rate));
                Com.Release(ref interval);
            }
        }

        var arrived = ComObjects.InterfaceOf<IFrameArrivedHandler>(new FrameArrivedHandler(this));
        try
        {
            long token;
            Com.ThrowIfFailed(_pool->AddFrameArrived(arrived, &token), "IDirect3D11CaptureFramePool::add_FrameArrived");
            _frameToken = token;
        }
        finally
        {
            _ = ((IUnknown*)arrived)->Release();
        }
        var closed = ComObjects.InterfaceOf<IItemClosedHandler>(new ItemClosedHandler(this));
        try
        {
            long token;
            Com.ThrowIfFailed(_item->AddClosed(closed, &token), "IGraphicsCaptureItem::add_Closed");
            _closedToken = token;
        }
        finally
        {
            _ = ((IUnknown*)closed)->Release();
        }
    }

    /// <summary>Starts the capture: frames arrive from now.</summary>
    public void Start() => Com.ThrowIfFailed(_session->StartCapture(), "IGraphicsCaptureSession::StartCapture");

    /// <summary>A frame arrived: reads it into the texture the CPU reads, and hands it on. On the system's thread.</summary>
    private void OnFrameArrived()
    {
        IDirect3D11CaptureFrame* frame = null;
        void* surface = null;
        IDirect3DDxgiInterfaceAccess* access = null;
        ID3D11Texture2D* texture = null;
        try
        {
            lock (_gate)
            {
                if (_closed) return;
                if (_pool->TryGetNextFrame(&frame) < 0 || frame is null) return;
                SizeInt32 content;
                long time;
                Com.ThrowIfFailed(frame->GetContentSize(&content), "IDirect3D11CaptureFrame::get_ContentSize");
                Com.ThrowIfFailed(frame->GetSystemRelativeTime(&time), "IDirect3D11CaptureFrame::get_SystemRelativeTime");
                Com.ThrowIfFailed(frame->GetSurface(&surface), "IDirect3D11CaptureFrame::get_Surface");
                access = Com.Query<IUnknown, IDirect3DDxgiInterfaceAccess>((IUnknown*)surface, IDirect3DDxgiInterfaceAccess.IID);
                if (access is null) throw new WindowsException("The capture's surface has no IDirect3DDxgiInterfaceAccess.");
                var textureIid = ID3D11Texture2D.Iid;
                Com.ThrowIfFailed(access->GetInterface(&textureIid, (void**)&texture), "IDirect3DDxgiInterfaceAccess::GetInterface");
                D3D11Texture2DDesc desc;
                texture->GetDesc(&desc);
                var width = Math.Min(content.Width, (int)desc.Width);
                var height = Math.Min(content.Height, (int)desc.Height);
                if (width > 0 && height > 0) Read(texture, width, height, time);
                // The source changed size: the pool's frames are made at its new size, for the frames to come.
                if (content.Width != _poolSize.Width || content.Height != _poolSize.Height)
                {
                    _poolSize = content;
                    Com.ThrowIfFailed(_pool->Recreate(_device.RuntimeDevice, GraphicsCapture.PixelFormatBgra8, _buffers, content), "IDirect3D11CaptureFramePool::Recreate");
                }
            }
        }
        catch (WindowsException e)
        {
            if (_device.Device->GetDeviceRemovedReason() < 0) _device.Lose();
            Failed?.Invoke(e);
        }
        finally
        {
            Com.Release(ref texture);
            Com.Release(ref access);
            if (surface is not null) _ = ((IUnknown*)surface)->Release();
            if (frame is not null)
            {
                IClosable.CloseIfClosable(frame);
                Com.Release(ref frame);
            }
        }
    }

    // Under the gate: copies the frame's content into the texture the CPU reads, maps it, and hands it on.
    private void Read(ID3D11Texture2D* texture, int width, int height, long time)
    {
        if (_staging is null || _stagingSize.Width != width || _stagingSize.Height != height)
        {
            Com.Release(ref _staging);
            var desc = new D3D11Texture2DDesc
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = DxgiFormat.B8G8R8A8Unorm,
                SampleDesc = new DxgiSampleDesc { Count = 1 },
                Usage = D3D11Usage.Staging,
                BindFlags = D3D11Bind.None,
                CpuAccessFlags = D3D11CpuAccess.Read,
            };
            ID3D11Texture2D* staging = null;
            Com.ThrowIfFailed(_device.Device->CreateTexture2D(&desc, null, &staging), "ID3D11Device::CreateTexture2D");
            _staging = staging;
            _stagingSize = new SizeInt32 { Width = width, Height = height };
        }
        var context = _device.Context;
        var box = D3D11Box.Region(0, 0, width, height);
        context->CopySubresourceRegion((ID3D11Resource*)_staging, 0, 0, 0, 0, (ID3D11Resource*)texture, 0, &box);
        D3D11MappedSubresource mapped;
        Com.ThrowIfFailed(context->Map((ID3D11Resource*)_staging, 0, D3D11Map.Read, 0, &mapped), "ID3D11DeviceContext::Map");
        try
        {
            FrameArrived?.Invoke(new WgcFrame((nint)mapped.Data, (int)mapped.RowPitch, width, height, time, _scale));
        }
        finally
        {
            context->Unmap((ID3D11Resource*)_staging, 0);
        }
    }

    private void OnItemClosed()
    {
        lock (_gate)
        {
            if (_closed) return;
        }
        SourceClosed?.Invoke();
    }

    /// <summary>
    /// Stops the capture and lets go of it: waits for a frame being read, then closes the session and the pool. On the
    /// UI thread; again, nothing.
    /// </summary>
    public void Close()
    {
        IGraphicsCaptureSession* session;
        IDirect3D11CaptureFramePool* pool;
        IGraphicsCaptureItem* item;
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            Com.Release(ref _staging);
            session = _session;
            pool = _pool;
            item = _item;
            _session = null;
            _pool = null;
            _item = null;
        }
        if (pool is not null && _frameToken != 0) _ = pool->RemoveFrameArrived(_frameToken);
        if (item is not null && _closedToken != 0) _ = item->RemoveClosed(_closedToken);
        IClosable.CloseIfClosable(session);
        IClosable.CloseIfClosable(pool);
        Com.Release(ref session);
        Com.Release(ref pool);
        Com.Release(ref item);
        _device.Release();
    }

    /// <summary>Hears a frame, during which it is valid.</summary>
    public delegate void FrameHandler(in WgcFrame frame);

    [GeneratedComClass]
    private sealed partial class FrameArrivedHandler(WgcCapture capture) : IFrameArrivedHandler, IAgileObject
    {
        public int Invoke(void* sender, void* args)
        {
            capture.OnFrameArrived();
            return Ole32.NOERROR;
        }
    }

    [GeneratedComClass]
    private sealed partial class ItemClosedHandler(WgcCapture capture) : IItemClosedHandler, IAgileObject
    {
        public int Invoke(void* sender, void* args)
        {
            capture.OnItemClosed();
            return Ole32.NOERROR;
        }
    }
}

/// <summary>A frame was written into a capture's pool (<c>TypedEventHandler&lt;Direct3D11CaptureFramePool, IInspectable&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("51a947f7-79cf-5a3e-a3a5-1289cfa6dfe8")]
internal unsafe partial interface IFrameArrivedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}

/// <summary>A capture's item closed: its window closed, its monitor went (<c>TypedEventHandler&lt;GraphicsCaptureItem, IInspectable&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("e9c610c0-a68c-5bd9-8021-8589346eeee2")]
internal unsafe partial interface IItemClosedHandler
{
    [PreserveSig]
    int Invoke(void* sender, void* args);
}
