using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>DXGI: the adapters Direct3D draws on (and, later, the swap chains that put frames on screen).</summary>
internal static unsafe partial class Dxgi
{
    private const string Library = "dxgi.dll";

    /// <summary>Another adapter isn't there: enumerating has come to the end (DXGI_ERROR_NOT_FOUND).</summary>
    public const int ErrorNotFound = unchecked((int)0x887A0002);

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
