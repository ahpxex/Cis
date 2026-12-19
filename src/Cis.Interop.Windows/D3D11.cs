using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>Direct3D 11: making a device. The device's and its context's methods are on <see cref="ID3D11Device"/> and <see cref="ID3D11DeviceContext"/>.</summary>
internal static unsafe partial class D3D11
{
    private const string Library = "d3d11.dll";

    /// <summary>The SDK version a device is asked for with (D3D11_SDK_VERSION).</summary>
    public const uint SdkVersion = 7;

    [LibraryImport(Library)]
    public static partial int D3D11CreateDevice(IDXGIAdapter1* adapter, D3DDriverType driverType, nint software, D3D11CreateDeviceFlags flags,
        D3DFeatureLevel* featureLevels, uint featureLevelCount, uint sdkVersion, ID3D11Device** device, D3DFeatureLevel* featureLevel,
        ID3D11DeviceContext** immediateContext);
}

/// <summary>Which driver a device is made on (D3D_DRIVER_TYPE).</summary>
internal enum D3DDriverType
{
    /// <summary>The adapter given decides; the type to use when one is given.</summary>
    Unknown = 0,
    Hardware = 1,
    Reference = 2,
    Null = 3,
    Software = 4,
    /// <summary>The system's software rasterizer, there on every Windows since 7.</summary>
    Warp = 5,
}

/// <summary>Direct3D feature levels (D3D_FEATURE_LEVEL).</summary>
internal enum D3DFeatureLevel
{
    Level10_0 = 0xA000,
    Level10_1 = 0xA100,
    Level11_0 = 0xB000,
    Level11_1 = 0xB100,
}

/// <summary>How a device is made (D3D11_CREATE_DEVICE_FLAG).</summary>
[Flags]
internal enum D3D11CreateDeviceFlags : uint
{
    None = 0,
    SingleThreaded = 0x1,
    Debug = 0x2,
    /// <summary>Supports BGRA formats, which the system's compositor and Direct2D want.</summary>
    BgraSupport = 0x20,
    /// <summary>Supports video decoding and processing (Media Foundation's), which WARP doesn't.</summary>
    VideoSupport = 0x800,
}

/// <summary>Who reads and writes a resource (D3D11_USAGE).</summary>
internal enum D3D11Usage
{
    /// <summary>The GPU reads and writes; the CPU only through UpdateSubresource.</summary>
    Default = 0,
    Immutable = 1,
    /// <summary>The CPU writes (mapped with discard or no-overwrite), the GPU reads.</summary>
    Dynamic = 2,
    /// <summary>A copy the CPU maps to read or write: what a frame is read back through.</summary>
    Staging = 3,
}

/// <summary>What a resource is bound as (D3D11_BIND_FLAG).</summary>
[Flags]
internal enum D3D11Bind : uint
{
    None = 0,
    VertexBuffer = 0x1,
    IndexBuffer = 0x2,
    ConstantBuffer = 0x4,
    ShaderResource = 0x8,
    RenderTarget = 0x20,
    UnorderedAccess = 0x80,
}

/// <summary>What the CPU may do with a resource (D3D11_CPU_ACCESS_FLAG).</summary>
[Flags]
internal enum D3D11CpuAccess : uint
{
    None = 0,
    Write = 0x10000,
    Read = 0x20000,
}

/// <summary>More of what a resource is (D3D11_RESOURCE_MISC_FLAG), those used.</summary>
[Flags]
internal enum D3D11ResourceMisc : uint
{
    None = 0,
    /// <summary>A buffer of structures, read in a shader as a StructuredBuffer.</summary>
    BufferStructured = 0x40,
}

/// <summary>How a resource is mapped (D3D11_MAP).</summary>
internal enum D3D11Map
{
    Read = 1,
    Write = 2,
    ReadWrite = 3,
    /// <summary>Written anew: the old contents, which the GPU may still be reading, are left to it.</summary>
    WriteDiscard = 4,
    /// <summary>Written where the GPU isn't reading, which the caller promises.</summary>
    WriteNoOverwrite = 5,
}

/// <summary>How vertices make primitives (D3D11_PRIMITIVE_TOPOLOGY), those used.</summary>
internal enum D3D11PrimitiveTopology
{
    TriangleList = 4,
    TriangleStrip = 5,
}

/// <summary>Which faces are dropped (D3D11_CULL_MODE).</summary>
internal enum D3D11CullMode
{
    None = 1,
    Front = 2,
    Back = 3,
}

/// <summary>How triangles are filled (D3D11_FILL_MODE).</summary>
internal enum D3D11FillMode
{
    Wireframe = 2,
    Solid = 3,
}

/// <summary>What a shader resource view sees of its resource (D3D_SRV_DIMENSION), those used.</summary>
internal enum D3DSrvDimension
{
    Buffer = 1,
    Texture2D = 4,
}

/// <summary>A factor of a blend (D3D11_BLEND), those used.</summary>
internal enum D3D11Blend
{
    Zero = 1,
    One = 2,
    InverseSourceAlpha = 6,
}

/// <summary>How a blend's two terms are combined (D3D11_BLEND_OP), those used.</summary>
internal enum D3D11BlendOp
{
    Add = 1,
}

/// <summary>Which channels a draw writes (D3D11_COLOR_WRITE_ENABLE).</summary>
[Flags]
internal enum D3D11ColorWrite : byte
{
    None = 0,
    Red = 1,
    Green = 2,
    Blue = 4,
    Alpha = 8,
    All = Red | Green | Blue | Alpha,
}

/// <summary>What a query asks of the GPU (D3D11_QUERY), those used.</summary>
internal enum D3D11QueryType
{
    /// <summary>Done when the GPU has finished every command before it was ended.</summary>
    Event = 0,
    /// <summary>The GPU's clock when the commands before it are done, in ticks.</summary>
    Timestamp = 2,
    /// <summary>The clock's ticks a second between its begin and end, and whether they can be trusted.</summary>
    TimestampDisjoint = 3,
}

/// <summary>A buffer's description (D3D11_BUFFER_DESC).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D3D11BufferDesc
{
    public uint ByteWidth;
    public D3D11Usage Usage;
    public D3D11Bind BindFlags;
    public D3D11CpuAccess CpuAccessFlags;
    public D3D11ResourceMisc MiscFlags;
    public uint StructureByteStride;
}

/// <summary>A 2D texture's description (D3D11_TEXTURE2D_DESC).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D3D11Texture2DDesc
{
    public uint Width;
    public uint Height;
    public uint MipLevels;
    public uint ArraySize;
    public DxgiFormat Format;
    public DxgiSampleDesc SampleDesc;
    public D3D11Usage Usage;
    public D3D11Bind BindFlags;
    public D3D11CpuAccess CpuAccessFlags;
    public D3D11ResourceMisc MiscFlags;
}

/// <summary>A resource's first contents (D3D11_SUBRESOURCE_DATA).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct D3D11SubresourceData
{
    public void* SysMem;
    public uint SysMemPitch;
    public uint SysMemSlicePitch;
}

/// <summary>Where a mapped resource is in memory (D3D11_MAPPED_SUBRESOURCE).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct D3D11MappedSubresource
{
    public void* Data;
    public uint RowPitch;
    public uint DepthPitch;
}

/// <summary>The part of the render target drawn into (D3D11_VIEWPORT).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D3D11Viewport
{
    public float TopLeftX;
    public float TopLeftY;
    public float Width;
    public float Height;
    public float MinDepth;
    public float MaxDepth;
}

/// <summary>A rectangle in pixels (D3D11_RECT, the Win32 RECT): what scissoring keeps.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D3D11Rect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

/// <summary>How triangles are rasterized (D3D11_RASTERIZER_DESC). Booleans are 32-bit BOOLs.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D3D11RasterizerDesc
{
    public D3D11FillMode FillMode;
    public D3D11CullMode CullMode;
    public int FrontCounterClockwise;
    public int DepthBias;
    public float DepthBiasClamp;
    public float SlopeScaledDepthBias;
    public int DepthClipEnable;
    public int ScissorEnable;
    public int MultisampleEnable;
    public int AntialiasedLineEnable;
}

/// <summary>
/// What a shader resource view sees (D3D11_SHADER_RESOURCE_VIEW_DESC): a format and dimension, then a union whose
/// largest member is four 32-bit values. For a buffer the first two are the first element and the number of them; for
/// a 2D texture, the most detailed mip and the number of mips.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D3D11ShaderResourceViewDesc
{
    public DxgiFormat Format;
    public D3DSrvDimension ViewDimension;
    public uint First;
    public uint Count;
    public uint Reserved0;
    public uint Reserved1;
}

/// <summary>How one render target is blended (D3D11_RENDER_TARGET_BLEND_DESC).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D3D11RenderTargetBlendDesc
{
    public int BlendEnable;
    public D3D11Blend SourceBlend;
    public D3D11Blend DestinationBlend;
    public D3D11BlendOp BlendOp;
    public D3D11Blend SourceBlendAlpha;
    public D3D11Blend DestinationBlendAlpha;
    public D3D11BlendOp BlendOpAlpha;

    /// <summary>Which channels are written: <see cref="D3D11ColorWrite.All"/>, as none (the zero default) draws nothing.</summary>
    public D3D11ColorWrite RenderTargetWriteMask;
}

/// <summary>A blend state's description (D3D11_BLEND_DESC): eight render targets', of which the first is used unless <see cref="IndependentBlendEnable"/>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D3D11BlendDesc
{
    public int AlphaToCoverageEnable;
    public int IndependentBlendEnable;
    public RenderTargets RenderTarget;

    [System.Runtime.CompilerServices.InlineArray(8)]
    public struct RenderTargets
    {
        private D3D11RenderTargetBlendDesc _element;
    }
}

/// <summary>
/// A box of texels (D3D11_BOX), right, bottom and back exclusive: a 2D region is <c>front = 0, back = 1</c>, as a
/// back of 0 is empty and copies nothing.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D3D11Box
{
    public uint Left;
    public uint Top;
    public uint Front;
    public uint Right;
    public uint Bottom;
    public uint Back;

    /// <summary>The 2D region <paramref name="width"/> x <paramref name="height"/> at <paramref name="x"/>, <paramref name="y"/>.</summary>
    public static D3D11Box Region(int x, int y, int width, int height) =>
        new() { Left = (uint)x, Top = (uint)y, Front = 0, Right = (uint)(x + width), Bottom = (uint)(y + height), Back = 1 };
}

/// <summary>A query's description (D3D11_QUERY_DESC).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D3D11QueryDesc
{
    public D3D11QueryType Query;
    public uint MiscFlags;
}

/// <summary>What a <see cref="D3D11QueryType.TimestampDisjoint"/> query gives (D3D11_QUERY_DATA_TIMESTAMP_DISJOINT).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D3D11QueryDataTimestampDisjoint
{
    /// <summary>Timestamp ticks a second.</summary>
    public ulong Frequency;

    /// <summary>Nonzero when the clock changed between begin and end (the GPU was throttled, say): the timestamps mean nothing.</summary>
    public int Disjoint;
}

/// <summary>Any resource: a buffer or a texture (ID3D11Resource), as the methods that take either take it.</summary>
internal struct ID3D11Resource { }

/// <summary>A buffer (ID3D11Buffer).</summary>
internal struct ID3D11Buffer { }

/// <summary>A 2D texture (ID3D11Texture2D).</summary>
internal unsafe struct ID3D11Texture2D
{
    public static Guid Iid => new(0x6f15aaf2, 0xd208, 0x4e89, 0x9a, 0xb4, 0x48, 0x95, 0x35, 0xd3, 0x4f, 0x9c);

    /// <summary>What it is: its size, format and use (slot 10, after ID3D11DeviceChild's and ID3D11Resource's).</summary>
    public void GetDesc(D3D11Texture2DDesc* desc) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11Texture2D*, D3D11Texture2DDesc*, void>)Com.Slot(ref this, 10))(Com.This(ref this), desc);
}

/// <summary>A view of a resource that a shader reads (ID3D11ShaderResourceView).</summary>
internal struct ID3D11ShaderResourceView { }

/// <summary>A view of a texture drawn into (ID3D11RenderTargetView).</summary>
internal struct ID3D11RenderTargetView { }

/// <summary>A compiled vertex shader (ID3D11VertexShader).</summary>
internal struct ID3D11VertexShader { }

/// <summary>A compiled pixel shader (ID3D11PixelShader).</summary>
internal struct ID3D11PixelShader { }

/// <summary>Rasterizer state (ID3D11RasterizerState).</summary>
internal struct ID3D11RasterizerState { }

/// <summary>How draws blend with the target (ID3D11BlendState).</summary>
internal struct ID3D11BlendState { }

/// <summary>A question asked of the GPU, answered once it has done the work before it (ID3D11Query, an ID3D11Asynchronous).</summary>
internal struct ID3D11Query { }

/// <summary>A device: makes the resources, shaders and states (ID3D11Device).</summary>
internal unsafe struct ID3D11Device
{
    public int CreateBuffer(D3D11BufferDesc* desc, D3D11SubresourceData* initial, ID3D11Buffer** buffer) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11Device*, D3D11BufferDesc*, D3D11SubresourceData*, ID3D11Buffer**, int>)Com.Slot(ref this, 3))(
            Com.This(ref this), desc, initial, buffer);

    public int CreateTexture2D(D3D11Texture2DDesc* desc, D3D11SubresourceData* initial, ID3D11Texture2D** texture) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11Device*, D3D11Texture2DDesc*, D3D11SubresourceData*, ID3D11Texture2D**, int>)Com.Slot(ref this, 5))(
            Com.This(ref this), desc, initial, texture);

    public int CreateShaderResourceView(ID3D11Resource* resource, D3D11ShaderResourceViewDesc* desc, ID3D11ShaderResourceView** view) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11Device*, ID3D11Resource*, D3D11ShaderResourceViewDesc*, ID3D11ShaderResourceView**, int>)Com.Slot(ref this, 7))(
            Com.This(ref this), resource, desc, view);

    /// <summary>A view of all of <paramref name="resource"/> as it is if <paramref name="desc"/> is null.</summary>
    public int CreateRenderTargetView(ID3D11Resource* resource, void* desc, ID3D11RenderTargetView** view) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11Device*, ID3D11Resource*, void*, ID3D11RenderTargetView**, int>)Com.Slot(ref this, 9))(
            Com.This(ref this), resource, desc, view);

    public int CreateVertexShader(void* bytecode, nuint length, void* classLinkage, ID3D11VertexShader** shader) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11Device*, void*, nuint, void*, ID3D11VertexShader**, int>)Com.Slot(ref this, 12))(
            Com.This(ref this), bytecode, length, classLinkage, shader);

    public int CreatePixelShader(void* bytecode, nuint length, void* classLinkage, ID3D11PixelShader** shader) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11Device*, void*, nuint, void*, ID3D11PixelShader**, int>)Com.Slot(ref this, 15))(
            Com.This(ref this), bytecode, length, classLinkage, shader);

    public int CreateRasterizerState(D3D11RasterizerDesc* desc, ID3D11RasterizerState** state) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11Device*, D3D11RasterizerDesc*, ID3D11RasterizerState**, int>)Com.Slot(ref this, 22))(
            Com.This(ref this), desc, state);

    public int CreateBlendState(D3D11BlendDesc* desc, ID3D11BlendState** state) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11Device*, D3D11BlendDesc*, ID3D11BlendState**, int>)Com.Slot(ref this, 20))(
            Com.This(ref this), desc, state);

    public int CreateQuery(D3D11QueryDesc* desc, ID3D11Query** query) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11Device*, D3D11QueryDesc*, ID3D11Query**, int>)Com.Slot(ref this, 24))(
            Com.This(ref this), desc, query);

    public D3DFeatureLevel GetFeatureLevel() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11Device*, D3DFeatureLevel>)Com.Slot(ref this, 37))(Com.This(ref this));

    /// <summary>Why the device was lost (driver update, removal, hang), or 0 while it is fine.</summary>
    public int GetDeviceRemovedReason() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11Device*, int>)Com.Slot(ref this, 39))(Com.This(ref this));

    /// <summary>The device's immediate context, which the caller owns a reference to.</summary>
    public void GetImmediateContext(ID3D11DeviceContext** context) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11Device*, ID3D11DeviceContext**, void>)Com.Slot(ref this, 40))(Com.This(ref this), context);
}

/// <summary>A device's immediate context: binds, draws, copies and maps (ID3D11DeviceContext).</summary>
internal unsafe struct ID3D11DeviceContext
{
    public void VSSetConstantBuffers(uint startSlot, uint count, ID3D11Buffer** buffers) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, uint, uint, ID3D11Buffer**, void>)Com.Slot(ref this, 7))(
            Com.This(ref this), startSlot, count, buffers);

    public void PSSetShaderResources(uint startSlot, uint count, ID3D11ShaderResourceView** views) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, uint, uint, ID3D11ShaderResourceView**, void>)Com.Slot(ref this, 8))(
            Com.This(ref this), startSlot, count, views);

    public void PSSetShader(ID3D11PixelShader* shader, void** classInstances, uint classInstanceCount) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, ID3D11PixelShader*, void**, uint, void>)Com.Slot(ref this, 9))(
            Com.This(ref this), shader, classInstances, classInstanceCount);

    public void VSSetShader(ID3D11VertexShader* shader, void** classInstances, uint classInstanceCount) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, ID3D11VertexShader*, void**, uint, void>)Com.Slot(ref this, 11))(
            Com.This(ref this), shader, classInstances, classInstanceCount);

    public void Draw(uint vertexCount, uint startVertex) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, uint, uint, void>)Com.Slot(ref this, 13))(Com.This(ref this), vertexCount, startVertex);

    public int Map(ID3D11Resource* resource, uint subresource, D3D11Map type, uint flags, D3D11MappedSubresource* mapped) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, ID3D11Resource*, uint, D3D11Map, uint, D3D11MappedSubresource*, int>)Com.Slot(ref this, 14))(
            Com.This(ref this), resource, subresource, type, flags, mapped);

    public void Unmap(ID3D11Resource* resource, uint subresource) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, ID3D11Resource*, uint, void>)Com.Slot(ref this, 15))(Com.This(ref this), resource, subresource);

    public void PSSetConstantBuffers(uint startSlot, uint count, ID3D11Buffer** buffers) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, uint, uint, ID3D11Buffer**, void>)Com.Slot(ref this, 16))(
            Com.This(ref this), startSlot, count, buffers);

    /// <summary>
    /// Draws <paramref name="instanceCount"/> instances of <paramref name="vertexCountPerInstance"/> vertices. A
    /// shader's SV_InstanceID counts from 0 whatever <paramref name="startInstance"/> is (it offsets only per-instance
    /// vertex buffers), so a batch's first instance in a structured buffer is given to the shader in a constant buffer.
    /// </summary>
    public void DrawInstanced(uint vertexCountPerInstance, uint instanceCount, uint startVertex, uint startInstance) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, uint, uint, uint, uint, void>)Com.Slot(ref this, 21))(
            Com.This(ref this), vertexCountPerInstance, instanceCount, startVertex, startInstance);

    public void IASetPrimitiveTopology(D3D11PrimitiveTopology topology) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, D3D11PrimitiveTopology, void>)Com.Slot(ref this, 24))(Com.This(ref this), topology);

    public void VSSetShaderResources(uint startSlot, uint count, ID3D11ShaderResourceView** views) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, uint, uint, ID3D11ShaderResourceView**, void>)Com.Slot(ref this, 25))(
            Com.This(ref this), startSlot, count, views);

    /// <summary>Starts a query that has a beginning (<see cref="D3D11QueryType.TimestampDisjoint"/>).</summary>
    public void Begin(ID3D11Query* query) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, ID3D11Query*, void>)Com.Slot(ref this, 27))(Com.This(ref this), query);

    /// <summary>Ends a query: it is answered once the GPU has done the commands before this.</summary>
    public void End(ID3D11Query* query) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, ID3D11Query*, void>)Com.Slot(ref this, 28))(Com.This(ref this), query);

    /// <summary>
    /// A query's answer, <paramref name="size"/> bytes into <paramref name="data"/>: 0 (S_OK) when answered, 1 (S_FALSE)
    /// when not yet. Without <see cref="GetDataDoNotFlush"/> it sends queued commands to the GPU, so polling ends.
    /// </summary>
    public int GetData(ID3D11Query* query, void* data, uint size, uint flags) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, ID3D11Query*, void*, uint, uint, int>)Com.Slot(ref this, 29))(
            Com.This(ref this), query, data, size, flags);

    /// <summary>D3D11_ASYNC_GETDATA_DONOTFLUSH.</summary>
    public const uint GetDataDoNotFlush = 1;

    public void OMSetRenderTargets(uint count, ID3D11RenderTargetView** views, void* depthStencil) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, uint, ID3D11RenderTargetView**, void*, void>)Com.Slot(ref this, 33))(
            Com.This(ref this), count, views, depthStencil);

    /// <summary>
    /// Sets how draws blend: null for writing the pixel shader's color as it is. <paramref name="sampleMask"/> is
    /// 0xFFFFFFFF, as 0 draws nothing.
    /// </summary>
    public void OMSetBlendState(ID3D11BlendState* state, float* blendFactor, uint sampleMask) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, ID3D11BlendState*, float*, uint, void>)Com.Slot(ref this, 35))(
            Com.This(ref this), state, blendFactor, sampleMask);

    public void RSSetState(ID3D11RasterizerState* state) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, ID3D11RasterizerState*, void>)Com.Slot(ref this, 43))(Com.This(ref this), state);

    public void RSSetViewports(uint count, D3D11Viewport* viewports) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, uint, D3D11Viewport*, void>)Com.Slot(ref this, 44))(Com.This(ref this), count, viewports);

    public void RSSetScissorRects(uint count, D3D11Rect* rects) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, uint, D3D11Rect*, void>)Com.Slot(ref this, 45))(Com.This(ref this), count, rects);

    /// <summary>Copies the <paramref name="box"/> of <paramref name="source"/> (all of it when null) to <paramref name="x"/>, <paramref name="y"/> in <paramref name="destination"/>.</summary>
    public void CopySubresourceRegion(ID3D11Resource* destination, uint destinationSubresource, uint x, uint y, uint z, ID3D11Resource* source,
        uint sourceSubresource, D3D11Box* box) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, ID3D11Resource*, uint, uint, uint, uint, ID3D11Resource*, uint, D3D11Box*, void>)Com.Slot(ref this, 46))(
            Com.This(ref this), destination, destinationSubresource, x, y, z, source, sourceSubresource, box);

    public void CopyResource(ID3D11Resource* destination, ID3D11Resource* source) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, ID3D11Resource*, ID3D11Resource*, void>)Com.Slot(ref this, 47))(
            Com.This(ref this), destination, source);

    /// <summary>
    /// Writes <paramref name="data"/> into a default-usage resource, copying it before returning; a null
    /// <paramref name="box"/> is all of it.
    /// </summary>
    public void UpdateSubresource(ID3D11Resource* resource, uint subresource, D3D11Box* box, void* data, uint rowPitch, uint depthPitch) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, ID3D11Resource*, uint, D3D11Box*, void*, uint, uint, void>)Com.Slot(ref this, 48))(
            Com.This(ref this), resource, subresource, box, data, rowPitch, depthPitch);

    /// <summary>Fills the target with <paramref name="color"/> (red, green, blue, alpha, 0 to 1).</summary>
    public void ClearRenderTargetView(ID3D11RenderTargetView* view, float* color) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, ID3D11RenderTargetView*, float*, void>)Com.Slot(ref this, 50))(
            Com.This(ref this), view, color);

    public void ClearState() => ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, void>)Com.Slot(ref this, 110))(Com.This(ref this));

    public void Flush() => ((delegate* unmanaged[Stdcall, MemberFunction]<ID3D11DeviceContext*, void>)Com.Slot(ref this, 111))(Com.This(ref this));
}
