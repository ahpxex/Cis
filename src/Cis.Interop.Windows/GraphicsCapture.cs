using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// Capturing what the screens show (<c>Windows.Graphics.Capture</c>, windows.graphics.capture.h and
/// Windows.Graphics.Capture.Interop.h): an item made of a monitor or window, a pool of Direct3D 11 frames the system
/// writes it into, and the session that starts it. The generic interfaces' ids are those of their instances, as the SDK's
/// headers give them.
/// </summary>
internal static unsafe partial class GraphicsCapture
{
    /// <summary>The runtime class whose activation factory makes items of monitors and windows (<see cref="IGraphicsCaptureItemInterop"/>).</summary>
    public const string ItemClass = "Windows.Graphics.Capture.GraphicsCaptureItem";

    /// <summary>The runtime class whose statics make frame pools (<see cref="IDirect3D11CaptureFramePoolStatics2"/>).</summary>
    public const string FramePoolClass = "Windows.Graphics.Capture.Direct3D11CaptureFramePool";

    /// <summary>The runtime class whose statics say whether capture is supported (<see cref="IGraphicsCaptureSessionStatics"/>).</summary>
    public const string SessionClass = "Windows.Graphics.Capture.GraphicsCaptureSession";

    /// <summary>Frames as 8-bit BGRA, premultiplied (<c>DirectXPixelFormat.B8G8R8A8UIntNormalized</c>).</summary>
    public const int PixelFormatBgra8 = 87;

    /// <summary><c>TypedEventHandler&lt;Direct3D11CaptureFramePool, IInspectable&gt;</c>: a frame arrived.</summary>
    public static readonly Guid FrameArrivedHandlerIID = new(0x51a947f7, 0x79cf, 0x5a3e, 0xa3, 0xa5, 0x12, 0x89, 0xcf, 0xa6, 0xdf, 0xe8);

    /// <summary><c>TypedEventHandler&lt;GraphicsCaptureItem, IInspectable&gt;</c>: the item closed.</summary>
    public static readonly Guid ItemClosedHandlerIID = new(0xe9c610c0, 0xa68c, 0x5bd9, 0x80, 0x21, 0x85, 0x89, 0x34, 0x6e, 0xee, 0xe2);

    /// <summary>
    /// The Windows Runtime's device (<c>IDirect3DDevice</c>, an <c>IInspectable</c> the caller owns) over the Direct3D
    /// 11 device <paramref name="device"/> is: what a frame pool is made with.
    /// </summary>
    [LibraryImport("d3d11.dll")]
    public static partial int CreateDirect3D11DeviceFromDXGIDevice(IDXGIDevice* device, void** graphicsDevice);
}

/// <summary>A size in whole pixels (<c>Windows.Graphics.SizeInt32</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SizeInt32
{
    public int Width;
    public int Height;
}

/// <summary>Makes capture items of a monitor or a window (<c>IGraphicsCaptureItemInterop</c>, the item class's activation factory).</summary>
internal unsafe struct IGraphicsCaptureItemInterop
{
    public static readonly Guid IID = new(0x3628E81B, 0x3CAC, 0x4C60, 0xB7, 0xF4, 0x23, 0xCE, 0x0E, 0x0C, 0x33, 0x56);

    /// <summary>An item of window <paramref name="window"/>, as <paramref name="iid"/>, which the caller owns.</summary>
    public int CreateForWindow(nint window, Guid* iid, void** item) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGraphicsCaptureItemInterop*, nint, Guid*, void**, int>)Com.Slot(ref this, 3))(Com.This(ref this), window, iid, item);

    /// <summary>An item of monitor <paramref name="monitor"/>, as <paramref name="iid"/>, which the caller owns.</summary>
    public int CreateForMonitor(nint monitor, Guid* iid, void** item) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGraphicsCaptureItemInterop*, nint, Guid*, void**, int>)Com.Slot(ref this, 4))(Com.This(ref this), monitor, iid, item);
}

/// <summary>What is captured (<c>IGraphicsCaptureItem</c>): a monitor or a window.</summary>
internal unsafe struct IGraphicsCaptureItem
{
    public static readonly Guid IID = new(0x79C3F95B, 0x31F7, 0x4EC2, 0xA4, 0x64, 0x63, 0x2E, 0xF5, 0xD3, 0x07, 0x60);

    /// <summary>Its size in pixels now: the monitor's, or the window's frame without its shadow.</summary>
    public int GetSize(SizeInt32* size) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGraphicsCaptureItem*, SizeInt32*, int>)Com.Slot(ref this, 7))(Com.This(ref this), size);

    /// <summary>Hears it close (the window closed, the monitor went): a <see cref="GraphicsCapture.ItemClosedHandlerIID"/>.</summary>
    public int AddClosed(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGraphicsCaptureItem*, void*, long*, int>)Com.Slot(ref this, 8))(Com.This(ref this), handler, token);

    public int RemoveClosed(long token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGraphicsCaptureItem*, long, int>)Com.Slot(ref this, 9))(Com.This(ref this), token);
}

/// <summary>Makes frame pools whose frames arrive on a thread of the system's (<c>IDirect3D11CaptureFramePoolStatics2</c>, Windows 10 1903 and later).</summary>
internal unsafe struct IDirect3D11CaptureFramePoolStatics2
{
    public static readonly Guid IID = new(0x589B103F, 0x6BBC, 0x5DF5, 0xA9, 0x91, 0x02, 0xE2, 0x8B, 0x3B, 0x66, 0xD5);

    /// <summary>
    /// A pool of <paramref name="buffers"/> frames of <paramref name="size"/> in <paramref name="format"/>, on
    /// <paramref name="device"/> (an <c>IDirect3DDevice</c>), which the caller owns; its frames arrive on the system's
    /// threads, with no dispatcher queue.
    /// </summary>
    public int CreateFreeThreaded(void* device, int format, int buffers, SizeInt32 size, IDirect3D11CaptureFramePool** pool) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDirect3D11CaptureFramePoolStatics2*, void*, int, int, SizeInt32, IDirect3D11CaptureFramePool**, int>)Com.Slot(ref this, 6))(Com.This(ref this), device, format, buffers, size, pool);
}

/// <summary>The frames the system writes a capture into (<c>IDirect3D11CaptureFramePool</c>).</summary>
internal unsafe struct IDirect3D11CaptureFramePool
{
    /// <summary>Makes its frames anew, of <paramref name="size"/>: after the item's size changed.</summary>
    public int Recreate(void* device, int format, int buffers, SizeInt32 size) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDirect3D11CaptureFramePool*, void*, int, int, SizeInt32, int>)Com.Slot(ref this, 6))(Com.This(ref this), device, format, buffers, size);

    /// <summary>The oldest frame written and not yet taken, which the caller owns (and closes); null if none.</summary>
    public int TryGetNextFrame(IDirect3D11CaptureFrame** frame) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDirect3D11CaptureFramePool*, IDirect3D11CaptureFrame**, int>)Com.Slot(ref this, 7))(Com.This(ref this), frame);

    /// <summary>Hears each frame written: a <see cref="GraphicsCapture.FrameArrivedHandlerIID"/>.</summary>
    public int AddFrameArrived(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDirect3D11CaptureFramePool*, void*, long*, int>)Com.Slot(ref this, 8))(Com.This(ref this), handler, token);

    public int RemoveFrameArrived(long token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDirect3D11CaptureFramePool*, long, int>)Com.Slot(ref this, 9))(Com.This(ref this), token);

    /// <summary>The session capturing <paramref name="item"/> into the pool, which the caller owns.</summary>
    public int CreateCaptureSession(IGraphicsCaptureItem* item, IGraphicsCaptureSession** session) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDirect3D11CaptureFramePool*, IGraphicsCaptureItem*, IGraphicsCaptureSession**, int>)Com.Slot(ref this, 10))(Com.This(ref this), item, session);
}

/// <summary>A frame of a capture (<c>IDirect3D11CaptureFrame</c>).</summary>
internal unsafe struct IDirect3D11CaptureFrame
{
    /// <summary>Its surface (an <c>IDirect3DSurface</c>, which the caller owns), read through <see cref="IDirect3DDxgiInterfaceAccess"/>.</summary>
    public int GetSurface(void** surface) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDirect3D11CaptureFrame*, void**, int>)Com.Slot(ref this, 6))(Com.This(ref this), surface);

    /// <summary>When the system took it, in 100-nanosecond units of the performance counter's clock.</summary>
    public int GetSystemRelativeTime(long* time) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDirect3D11CaptureFrame*, long*, int>)Com.Slot(ref this, 7))(Com.This(ref this), time);

    /// <summary>The size of what it shows, from its top-left corner: the item's, which may differ from the pool's.</summary>
    public int GetContentSize(SizeInt32* size) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDirect3D11CaptureFrame*, SizeInt32*, int>)Com.Slot(ref this, 8))(Com.This(ref this), size);
}

/// <summary>Whether capture is supported here (<c>IGraphicsCaptureSessionStatics</c>).</summary>
internal unsafe struct IGraphicsCaptureSessionStatics
{
    public static readonly Guid IID = new(0x2224A540, 0x5974, 0x49AA, 0xB2, 0x32, 0x08, 0x82, 0x53, 0x6F, 0x4C, 0xB5);

    public int IsSupported(byte* supported) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGraphicsCaptureSessionStatics*, byte*, int>)Com.Slot(ref this, 6))(Com.This(ref this), supported);
}

/// <summary>A capture of an item into a pool (<c>IGraphicsCaptureSession</c>).</summary>
internal unsafe struct IGraphicsCaptureSession
{
    public int StartCapture() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGraphicsCaptureSession*, int>)Com.Slot(ref this, 6))(Com.This(ref this));
}

/// <summary>Whether a capture shows the pointer (<c>IGraphicsCaptureSession2</c>, Windows 10 2004 and later).</summary>
internal unsafe struct IGraphicsCaptureSession2
{
    public static readonly Guid IID = new(0x2C39AE40, 0x7D2E, 0x5044, 0x80, 0x4E, 0x8B, 0x67, 0x99, 0xD4, 0xCF, 0x9E);

    public int PutIsCursorCaptureEnabled(byte enabled) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGraphicsCaptureSession2*, byte, int>)Com.Slot(ref this, 7))(Com.This(ref this), enabled);
}

/// <summary>
/// Whether a capture asks for the colored border around what is captured (<c>IGraphicsCaptureSession3</c>, Windows 10
/// 2104 and later): false is taken only where the user let the app capture without it, and ignored otherwise.
/// </summary>
internal unsafe struct IGraphicsCaptureSession3
{
    public static readonly Guid IID = new(0xF2CDD966, 0x22AE, 0x5EA1, 0x95, 0x96, 0x3A, 0x28, 0x93, 0x44, 0xC3, 0xBE);

    public int PutIsBorderRequired(byte required) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGraphicsCaptureSession3*, byte, int>)Com.Slot(ref this, 7))(Com.This(ref this), required);
}

/// <summary>The least time between frames (<c>IGraphicsCaptureSession5</c>, Windows 11 24H2 and later).</summary>
internal unsafe struct IGraphicsCaptureSession5
{
    public static readonly Guid IID = new(0x67C0EA62, 0x1F85, 0x5061, 0x92, 0x5A, 0x23, 0x9B, 0xE0, 0xAC, 0x09, 0xCB);

    /// <summary>Sets it, in 100-nanosecond units (a <c>TimeSpan</c>).</summary>
    public int PutMinUpdateInterval(long interval) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IGraphicsCaptureSession5*, long, int>)Com.Slot(ref this, 7))(Com.This(ref this), interval);
}

/// <summary>The Direct3D object under a Windows Runtime surface or device (<c>IDirect3DDxgiInterfaceAccess</c>).</summary>
internal unsafe struct IDirect3DDxgiInterfaceAccess
{
    public static readonly Guid IID = new(0xA9B3D012, 0x3DF2, 0x4EE3, 0xB8, 0xD1, 0x86, 0x95, 0xF4, 0x57, 0xD3, 0xC1);

    /// <summary>The object as <paramref name="iid"/> (a frame's <c>ID3D11Texture2D</c>), which the caller owns.</summary>
    public int GetInterface(Guid* iid, void** obj) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDirect3DDxgiInterfaceAccess*, Guid*, void**, int>)Com.Slot(ref this, 3))(Com.This(ref this), iid, obj);
}

/// <summary>A Windows Runtime object that is let go of before its last reference is (<c>IClosable</c>).</summary>
internal unsafe struct IClosable
{
    public static readonly Guid IID = new(0x30D5A829, 0x7FA4, 0x4026, 0x83, 0xBB, 0xD7, 0x5B, 0xAE, 0x4E, 0xA9, 0x9E);

    public int Close() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IClosable*, int>)Com.Slot(ref this, 6))(Com.This(ref this));

    /// <summary>Closes <paramref name="obj"/> if it is closable; what it fails with is the object's own end, not the caller's.</summary>
    public static void CloseIfClosable<T>(T* obj)
        where T : unmanaged
    {
        if (obj is null) return;
        var closable = Com.Query<T, IClosable>(obj, IID);
        if (closable is null) return;
        _ = closable->Close();
        Com.Release(ref closable);
    }
}

/// <summary>
/// Serializes calls into a Direct3D device's immediate context from several threads (<c>ID3D10Multithread</c>, which
/// an <c>ID3D11Device</c> has): the capture's frames arrive on the system's threads, which use the device too.
/// </summary>
internal unsafe struct ID3D10Multithread
{
    public static readonly Guid IID = new(0x9B7E4E00, 0x342C, 0x4106, 0xA1, 0x9F, 0x4F, 0x27, 0x04, 0xF6, 0x89, 0xF0);

    /// <summary>Turns the protection on (nonzero) or off; answers whether it was on.</summary>
    public int SetMultithreadProtected(int on) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D10Multithread*, int, int>)Com.Slot(ref this, 5))(Com.This(ref this), on);
}
