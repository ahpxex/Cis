using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>DXGI: the adapters Direct3D draws on, and the swap chains that put its frames in a window.</summary>
internal static unsafe partial class Dxgi
{
    private const string Library = "dxgi.dll";

    /// <summary>Another adapter isn't there: enumerating has come to the end (DXGI_ERROR_NOT_FOUND).</summary>
    public const int ErrorNotFound = unchecked((int)0x887A0002);

    /// <summary>The device went away (DXGI_ERROR_DEVICE_REMOVED): the driver was updated or reset, or the GPU removed.</summary>
    public const int ErrorDeviceRemoved = unchecked((int)0x887A0005);

    /// <summary>The device failed because of a bad command (DXGI_ERROR_DEVICE_RESET).</summary>
    public const int ErrorDeviceReset = unchecked((int)0x887A0007);

    /// <summary>
    /// What was asked can't be done now (DXGI_ERROR_NOT_CURRENTLY_AVAILABLE): a swap chain for a window in a session
    /// without a desktop to compose (a service's, or one over SSH).
    /// </summary>
    public const int ErrorNotCurrentlyAvailable = unchecked((int)0x887A0022);

    /// <summary>
    /// Present succeeded, but nothing of the window is visible (DXGI_STATUS_OCCLUDED): a success code, not an error.
    /// </summary>
    public const int StatusOccluded = 0x087A0001;

    /// <summary>Back buffers that are drawn into (DXGI_USAGE_RENDER_TARGET_OUTPUT).</summary>
    public const uint UsageRenderTargetOutput = 0x20;

    /// <summary>The image is stretched to what shows it (DXGI_SCALING_STRETCH): the only scaling a composition swap chain has.</summary>
    public const uint ScalingStretch = 0;

    /// <summary>The image is shown at its own size, not stretched to the window (DXGI_SCALING_NONE).</summary>
    public const uint ScalingNone = 1;

    /// <summary>The flip model, buffers' contents undefined after they are shown (DXGI_SWAP_EFFECT_FLIP_DISCARD).</summary>
    public const uint SwapEffectFlipDiscard = 4;

    /// <summary>
    /// The pixels' colors are premultiplied by their alpha, which the compositor blends them by (DXGI_ALPHA_MODE_PREMULTIPLIED):
    /// a composition swap chain's, through which what is behind shows.
    /// </summary>
    public const uint AlphaModePremultiplied = 1;

    /// <summary>The alpha channel isn't used: the window is opaque (DXGI_ALPHA_MODE_IGNORE).</summary>
    public const uint AlphaModeIgnore = 3;

    /// <summary>
    /// The swap chain gives an event to wait on until a frame may be queued (DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT).
    /// </summary>
    public const uint SwapChainFlagFrameLatencyWaitableObject = 64;

    /// <summary>DXGI doesn't watch the window's messages (DXGI_MWA_NO_WINDOW_CHANGES), Alt+Enter among them.</summary>
    public const uint MwaNoWindowChanges = 1;

    /// <summary>DXGI doesn't take the window full screen on Alt+Enter (DXGI_MWA_NO_ALT_ENTER).</summary>
    public const uint MwaNoAltEnter = 2;

    [LibraryImport(Library)]
    public static partial int CreateDXGIFactory1(Guid* iid, void** factory);

    /// <summary>Makes a factory; the caller owns it.</summary>
    public static IDXGIFactory1* CreateFactory()
    {
        var iid = IDXGIFactory1.Iid;
        IDXGIFactory1* factory;
        Com.ThrowIfFailed(CreateDXGIFactory1(&iid, (void**)&factory), nameof(CreateDXGIFactory1));
        return factory;
    }
}

/// <summary>Formats of texels (DXGI_FORMAT), those used.</summary>
internal enum DxgiFormat : uint
{
    Unknown = 0,
    R8G8B8A8Unorm = 28,
    R8Unorm = 61,
    B8G8R8A8Unorm = 87,
}

/// <summary>Multisampling of a texture (DXGI_SAMPLE_DESC): one sample at quality 0 is none.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DxgiSampleDesc
{
    public uint Count;
    public uint Quality;
}

/// <summary>An adapter's description (DXGI_ADAPTER_DESC1).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DxgiAdapterDesc1
{
    /// <summary>The adapter is the software one (DXGI_ADAPTER_FLAG_SOFTWARE); not set on every software adapter, see <see cref="IsWarp"/>.</summary>
    public const uint FlagSoftware = 2;

    public fixed char Description[128];
    public uint VendorId;
    public uint DeviceId;
    public uint SubSysId;
    public uint Revision;
    public nuint DedicatedVideoMemory;
    public nuint DedicatedSystemMemory;
    public nuint SharedSystemMemory;
    public Luid AdapterLuid;
    public uint Flags;

    /// <summary>The adapter's name.</summary>
    public readonly string Name
    {
        get
        {
            fixed (char* name = Description) return new ReadOnlySpan<char>(name, 128).TrimEnd('\0').ToString();
        }
    }

    /// <summary>
    /// Whether it is WARP, the system's software rasterizer ("Microsoft Basic Render Driver"), by its vendor and device:
    /// DXGI may list it without <see cref="FlagSoftware"/> (seen on CI's Windows, 10.0.26100, where it is the first adapter).
    /// </summary>
    public readonly bool IsWarp => VendorId == 0x1414 && DeviceId == 0x8C;
}

/// <summary>A locally unique identifier (LUID): two 32-bit halves, so aligned to 4 bytes, not 8.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct Luid
{
    public uint LowPart;
    public int HighPart;
}

/// <summary>An adapter: a GPU, or a software one (IDXGIAdapter1).</summary>
internal unsafe struct IDXGIAdapter1
{
    /// <summary>The factory that made the adapter (IDXGIObject::GetParent), as <paramref name="iid"/>; the caller owns it.</summary>
    public int GetParent(Guid* iid, void** parent) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDXGIAdapter1*, Guid*, void**, int>)Com.Slot(ref this, 6))(Com.This(ref this), iid, parent);

    public int GetDesc1(DxgiAdapterDesc1* desc) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDXGIAdapter1*, DxgiAdapterDesc1*, int>)Com.Slot(ref this, 10))(Com.This(ref this), desc);
}

/// <summary>Lists the adapters (IDXGIFactory1).</summary>
internal unsafe struct IDXGIFactory1
{
    public static Guid Iid => new(0x770aae78, 0xf26f, 0x4dba, 0xa8, 0x29, 0x25, 0x3c, 0x83, 0xd1, 0xb3, 0x87);

    /// <summary>The adapter at <paramref name="index"/>, which the caller owns; <see cref="Dxgi.ErrorNotFound"/> past the last.</summary>
    public int EnumAdapters1(uint index, IDXGIAdapter1** adapter) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDXGIFactory1*, uint, IDXGIAdapter1**, int>)Com.Slot(ref this, 12))(Com.This(ref this), index, adapter);
}

/// <summary>
/// Makes swap chains (IDXGIFactory2, Windows 8 and later). The slots follow mingw-w64's <c>dxgi1_2.h</c> vtables:
/// IDXGIObject's 3 to 6, IDXGIFactory's 7 to 11, IDXGIFactory1's 12 and 13, then its own.
/// </summary>
internal unsafe struct IDXGIFactory2
{
    public static Guid Iid => new(0x50c83a1c, 0xe072, 0x4c48, 0x87, 0xb0, 0x36, 0x30, 0xfa, 0x36, 0xa6, 0xd0);

    /// <summary>Tells DXGI which of the window's messages to leave alone (<see cref="Dxgi.MwaNoWindowChanges"/>).</summary>
    public int MakeWindowAssociation(nint window, uint flags) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDXGIFactory2*, nint, uint, int>)Com.Slot(ref this, 8))(Com.This(ref this), window, flags);

    /// <summary>
    /// Makes a swap chain that shows <paramref name="device"/>'s frames in <paramref name="window"/>; the caller owns
    /// it. A window has one flip-model swap chain at a time.
    /// </summary>
    public int CreateSwapChainForHwnd(IUnknown* device, nint window, DxgiSwapChainDesc1* desc, void* fullscreenDesc, void* restrictToOutput, IDXGISwapChain1** swapChain) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDXGIFactory2*, IUnknown*, nint, DxgiSwapChainDesc1*, void*, void*, IDXGISwapChain1**, int>)Com.Slot(ref this, 15))(
            Com.This(ref this), device, window, desc, fullscreenDesc, restrictToOutput, swapChain);

    /// <summary>
    /// Makes a swap chain shown by a DirectComposition visual rather than a window (<see cref="IDCompositionVisual.SetContent"/>),
    /// which may be transparent (<see cref="Dxgi.AlphaModePremultiplied"/>); the caller owns it. Its scaling is
    /// <see cref="Dxgi.ScalingStretch"/>.
    /// </summary>
    public int CreateSwapChainForComposition(IUnknown* device, DxgiSwapChainDesc1* desc, void* restrictToOutput, IDXGISwapChain1** swapChain) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDXGIFactory2*, IUnknown*, DxgiSwapChainDesc1*, void*, IDXGISwapChain1**, int>)Com.Slot(ref this, 24))(
            Com.This(ref this), device, desc, restrictToOutput, swapChain);
}

/// <summary>
/// A swap chain (IDXGISwapChain1): the buffers a window shows, drawn into in turn. Slots from mingw-w64's
/// <c>dxgi1_2.h</c>: IDXGIDeviceSubObject's 3 to 7, IDXGISwapChain's 8 to 17, then its own.
/// </summary>
internal unsafe struct IDXGISwapChain1
{
    /// <summary>
    /// Queues the back buffer to be shown, after <paramref name="syncInterval"/> vertical blanks. Success may be
    /// <see cref="Dxgi.StatusOccluded"/>.
    /// </summary>
    public int Present(uint syncInterval, uint flags) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDXGISwapChain1*, uint, uint, int>)Com.Slot(ref this, 8))(Com.This(ref this), syncInterval, flags);

    /// <summary>
    /// The buffer to draw into, as <paramref name="iid"/>; the caller owns it. With Direct3D 11 and the flip model,
    /// buffer 0 is always the one to draw into next: the runtime turns the buffers behind it.
    /// </summary>
    public int GetBuffer(uint buffer, Guid* iid, void** surface) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDXGISwapChain1*, uint, Guid*, void**, int>)Com.Slot(ref this, 9))(Com.This(ref this), buffer, iid, surface);

    /// <summary>
    /// Gives the buffers a new size; 0 buffers and <see cref="DxgiFormat.Unknown"/> keep the count and format. Every
    /// reference to the old buffers, views included, must be released first, and none of them bound.
    /// </summary>
    public int ResizeBuffers(uint bufferCount, uint width, uint height, DxgiFormat format, uint flags) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDXGISwapChain1*, uint, uint, uint, DxgiFormat, uint, int>)Com.Slot(ref this, 13))(
            Com.This(ref this), bufferCount, width, height, format, flags);
}

/// <summary>
/// A swap chain that keeps its queue short (IDXGISwapChain2, Windows 8.1 and later). Slots from mingw-w64's
/// <c>dxgi1_3.h</c>: IDXGISwapChain1's end at 28, then <c>SetSourceSize</c>, <c>GetSourceSize</c>, and these.
/// </summary>
internal unsafe struct IDXGISwapChain2
{
    public static Guid Iid => new(0xa8be2ac4, 0x199f, 0x4946, 0xb3, 0x31, 0x79, 0x59, 0x9f, 0xb9, 0x8d, 0xe7);

    /// <summary>How many frames may wait in the queue before the waitable object stays unsignaled.</summary>
    public int SetMaximumFrameLatency(uint maxLatency) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDXGISwapChain2*, uint, int>)Com.Slot(ref this, 31))(Com.This(ref this), maxLatency);

    /// <summary>
    /// An event signaled while a frame may be queued; the caller owns the handle (<see cref="Kernel32.CloseHandle"/>).
    /// </summary>
    public nint GetFrameLatencyWaitableObject() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDXGISwapChain2*, nint>)Com.Slot(ref this, 33))(Com.This(ref this));
}

/// <summary>A swap chain's description (DXGI_SWAP_CHAIN_DESC1).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DxgiSwapChainDesc1
{
    public uint Width;
    public uint Height;
    public DxgiFormat Format;
    public int Stereo;
    public DxgiSampleDesc SampleDesc;
    public uint BufferUsage;
    public uint BufferCount;
    public uint Scaling;
    public uint SwapEffect;
    public uint AlphaMode;
    public uint Flags;
}

/// <summary>The DXGI side of a Direct3D device (IDXGIDevice), which every ID3D11Device is: its adapter.</summary>
internal unsafe struct IDXGIDevice
{
    public static Guid Iid => new(0x54ec77fa, 0x1377, 0x44e6, 0x8c, 0x32, 0x88, 0xfd, 0x5f, 0x44, 0xc8, 0x4c);

    /// <summary>The adapter the device was made on, which the caller owns.</summary>
    public int GetAdapter(IDXGIAdapter1** adapter) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDXGIDevice*, IDXGIAdapter1**, int>)Com.Slot(ref this, 7))(Com.This(ref this), adapter);
}

/// <summary>An adapter that reports its memory (IDXGIAdapter3, Windows 10 and later).</summary>
internal unsafe struct IDXGIAdapter3
{
    public static Guid Iid => new(0x645967a4, 0x1392, 0x4310, 0xa7, 0x98, 0x80, 0x53, 0xce, 0x3e, 0x93, 0xfd);

    /// <summary>The adapter's own memory (DXGI_MEMORY_SEGMENT_GROUP_LOCAL), as opposed to system memory it can reach.</summary>
    public const uint SegmentGroupLocal = 0;

    /// <summary>System memory the adapter reaches (DXGI_MEMORY_SEGMENT_GROUP_NON_LOCAL); on WARP and integrated GPUs, the memory there is.</summary>
    public const uint SegmentGroupNonLocal = 1;

    /// <summary>How much of a segment group of <paramref name="nodeIndex"/> this process uses and may use.</summary>
    public int QueryVideoMemoryInfo(uint nodeIndex, uint segmentGroup, DxgiQueryVideoMemoryInfo* info) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDXGIAdapter3*, uint, uint, DxgiQueryVideoMemoryInfo*, int>)Com.Slot(ref this, 14))(
            Com.This(ref this), nodeIndex, segmentGroup, info);
}

/// <summary>A process's use of an adapter's memory (DXGI_QUERY_VIDEO_MEMORY_INFO), in bytes.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DxgiQueryVideoMemoryInfo
{
    public ulong Budget;
    public ulong CurrentUsage;
    public ulong AvailableForReservation;
    public ulong CurrentReservation;
}
