using Cis.Interop.Windows;
using Direct3D = Cis.Interop.Windows.D3D11;

namespace Cis.Rendering.D3D11;

/// <summary>
/// One renderer's Direct3D 11 device and the objects made on it once: the shaders, the blend and rasterizer states,
/// the constant buffer and the empty texture.
/// </summary>
/// <remarks>
/// <para>
/// Each renderer has a device of its own. A device's immediate context, through which everything is drawn, may be
/// used by one thread at a time, and each window renders on its own thread; a device per renderer needs no lock on
/// the frame's path, where sharing one would serialize the windows' frames. What sharing would save is the shaders'
/// compilation, so that happens once per process (<see cref="CompiledShaders"/>): another window's device only
/// creates its shader objects from the compiled code.
/// </para>
/// <para>
/// Feature level 11_0 is required (Shader Model 5.0, structured buffers). Without it there is no device and the
/// platform falls back to the CPU renderer, as it does without Metal on macOS. On a machine with no GPU (a virtual
/// machine, CI) the hardware driver type gives the system's software rasterizer, WARP, at 11_0.
/// </para>
/// </remarks>
internal sealed unsafe class D3D11Device : IDisposable
{
    private ID3D11Device* _device;
    private ID3D11DeviceContext* _context;
    private ID3D11VertexShader* _vertexShader;
    private ID3D11PixelShader* _pixelShader;
    private ID3D11BlendState* _blend;
    private ID3D11RasterizerState* _rasterizer;
    private ID3D11Buffer* _constants;
    private IDXGIAdapter3* _adapter;

    private D3D11Device(ID3D11Device* device, ID3D11DeviceContext* context)
    {
        _device = device;
        _context = context;
    }

    public ID3D11Device* Device => _device;

    public ID3D11DeviceContext* Context => _context;

    public ID3D11VertexShader* VertexShader => _vertexShader;

    public ID3D11PixelShader* PixelShader => _pixelShader;

    /// <summary>Source-over blending of premultiplied colors; drawing without it replaces what is there.</summary>
    public ID3D11BlendState* Blend => _blend;

    /// <summary>Solid triangles, none culled, no scissor.</summary>
    public ID3D11RasterizerState* Rasterizer => _rasterizer;

    /// <summary>The constant buffer <c>Frame</c> (<see cref="Shaders.Constants"/>), written before each draw.</summary>
    public ID3D11Buffer* Constants => _constants;

    /// <summary>The adapter, for its report of the memory the process uses; null before Windows 10.</summary>
    public IDXGIAdapter3* Adapter => _adapter;

    /// <summary>Whether the system can make a device for the renderer.</summary>
    public static bool IsSupported
    {
        get
        {
            var device = TryCreateDevice(out var context);
            if (device is null) return false;
            Com.Release(ref context);
            Com.Release(ref device);
            return true;
        }
    }

    /// <summary>
    /// Makes a device with the renderer's objects on it, or returns null when the system has none at feature level
    /// 11_0. Throws if the shaders don't compile, which is a bug in <see cref="Shaders.Source"/>.
    /// </summary>
    public static D3D11Device? TryCreate()
    {
        var device = TryCreateDevice(out var context);
        if (device is null) return null;
        var made = new D3D11Device(device, context);
        try
        {
            made.CreateObjects();
            return made;
        }
        catch
        {
            made.Dispose();
            throw;
        }
    }

    /// <summary>Why the device was removed, or 0 (S_OK) while it works.</summary>
    public int RemovedReason => _device->GetDeviceRemovedReason();

    private static ID3D11Device* TryCreateDevice(out ID3D11DeviceContext* context)
    {
        var wanted = D3DFeatureLevel.Level11_0;
        ID3D11Device* device;
        ID3D11DeviceContext* immediate;
        D3DFeatureLevel level;
        // Single-threaded: the renderer's thread is the only one that uses the device, so the runtime needn't lock.
        var hr = Direct3D.D3D11CreateDevice(null, D3DDriverType.Hardware, 0, D3D11CreateDeviceFlags.BgraSupport | D3D11CreateDeviceFlags.SingleThreaded,
            &wanted, 1, Direct3D.SdkVersion, &device, &level, &immediate);
        if (hr < 0)
        {
            context = null;
            return null;
        }
        context = immediate;
        return device;
    }

    private void CreateObjects()
    {
        var (vertex, pixel) = CompiledShaders.Get();
        fixed (byte* code = vertex)
        {
            ID3D11VertexShader* shader;
            Com.ThrowIfFailed(_device->CreateVertexShader(code, (nuint)vertex.Length, null, &shader), "ID3D11Device::CreateVertexShader");
            _vertexShader = shader;
        }
        fixed (byte* code = pixel)
        {
            ID3D11PixelShader* shader;
            Com.ThrowIfFailed(_device->CreatePixelShader(code, (nuint)pixel.Length, null, &shader), "ID3D11Device::CreatePixelShader");
            _pixelShader = shader;
        }

        var blend = new D3D11BlendDesc();
        blend.RenderTarget[0] = new D3D11RenderTargetBlendDesc
        {
            BlendEnable = 1,
            SourceBlend = D3D11Blend.One,
            DestinationBlend = D3D11Blend.InverseSourceAlpha,
            BlendOp = D3D11BlendOp.Add,
            SourceBlendAlpha = D3D11Blend.One,
            DestinationBlendAlpha = D3D11Blend.InverseSourceAlpha,
            BlendOpAlpha = D3D11BlendOp.Add,
            RenderTargetWriteMask = D3D11ColorWrite.All,
        };
        ID3D11BlendState* blendState;
        Com.ThrowIfFailed(_device->CreateBlendState(&blend, &blendState), "ID3D11Device::CreateBlendState");
        _blend = blendState;

        var rasterizer = new D3D11RasterizerDesc { FillMode = D3D11FillMode.Solid, CullMode = D3D11CullMode.None, DepthClipEnable = 1 };
        ID3D11RasterizerState* rasterizerState;
        Com.ThrowIfFailed(_device->CreateRasterizerState(&rasterizer, &rasterizerState), "ID3D11Device::CreateRasterizerState");
        _rasterizer = rasterizerState;

        var constants = new D3D11BufferDesc
        {
            ByteWidth = Shaders.Constants.Size,
            Usage = D3D11Usage.Dynamic,
            BindFlags = D3D11Bind.ConstantBuffer,
            CpuAccessFlags = D3D11CpuAccess.Write,
        };
        ID3D11Buffer* buffer;
        Com.ThrowIfFailed(_device->CreateBuffer(&constants, null, &buffer), "ID3D11Device::CreateBuffer (constants)");
        _constants = buffer;

        _adapter = TryGetAdapter();
    }

    private IDXGIAdapter3* TryGetAdapter()
    {
        IDXGIDevice* dxgi = null;
        IDXGIAdapter1* adapter = null;
        try
        {
            var iid = IDXGIDevice.Iid;
            if (((IUnknown*)_device)->QueryInterface(&iid, (void**)&dxgi) < 0) return null;
            if (dxgi->GetAdapter(&adapter) < 0) return null;
            iid = IDXGIAdapter3.Iid;
            IDXGIAdapter3* adapter3;
            return ((IUnknown*)adapter)->QueryInterface(&iid, (void**)&adapter3) < 0 ? null : adapter3;
        }
        finally
        {
            Com.Release(ref adapter);
            Com.Release(ref dxgi);
        }
    }

    public void Dispose()
    {
        if (_context is not null) _context->ClearState();
        Com.Release(ref _adapter);
        Com.Release(ref _constants);
        Com.Release(ref _rasterizer);
        Com.Release(ref _blend);
        Com.Release(ref _pixelShader);
        Com.Release(ref _vertexShader);
        Com.Release(ref _context);
        Com.Release(ref _device);
    }

    /// <summary>
    /// The shaders compiled once per process, the first time a device is made: compiling the pixel shader takes tens
    /// of milliseconds, which each window's first frame would otherwise wait for.
    /// </summary>
    internal static class CompiledShaders
    {
        private static readonly Lock s_lock = new();
        private static byte[]? s_vertex;
        private static byte[]? s_pixel;

        /// <summary>The time compiling took, for the first frame's budget.</summary>
        public static TimeSpan CompileTime { get; private set; }

        public static (byte[] Vertex, byte[] Pixel) Get()
        {
            lock (s_lock)
            {
                if (s_vertex is null || s_pixel is null)
                {
                    var started = System.Diagnostics.Stopwatch.GetTimestamp();
                    s_vertex = Compile(Shaders.VertexEntry, Shaders.VertexProfile);
                    s_pixel = Compile(Shaders.PixelEntry, Shaders.PixelProfile);
                    CompileTime = System.Diagnostics.Stopwatch.GetElapsedTime(started);
                }
                return (s_vertex, s_pixel);
            }
        }

        private static byte[] Compile(string entry, string profile)
        {
            var code = D3DCompiler.Compile(Shaders.Source, entry, profile);
            try
            {
                return code->Bytes.ToArray();
            }
            finally
            {
                Com.Release(ref code);
            }
        }
    }
}
