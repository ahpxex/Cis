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
    private ID3D11InfoQueue* _messages;
    private ID3D11Debug* _debug;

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

    /// <summary>
    /// Whether the device is on the debug layer, which checks every call and tells what is wrong in its messages
    /// (<see cref="ThrowIfDebugLayerComplained"/>), and what is left alive when the device goes.
    /// </summary>
    public bool OnDebugLayer => _messages is not null;

    /// <summary>Whether the system can make a device for the renderer.</summary>
    public static bool IsSupported
    {
        get
        {
            var device = TryCreateDevice(debugLayer: false, out var context);
            if (device is null) return false;
            Com.Release(ref context);
            Com.Release(ref device);
            return true;
        }
    }

    /// <summary>
    /// Makes a device with the renderer's objects on it, or returns null when the system has none at feature level
    /// 11_0. Throws if the shaders don't compile, which is a bug in <see cref="Shaders.Source"/>. Tests ask for the
    /// <paramref name="debugLayer"/>, which a machine has only with the Graphics Tools installed (CI's have them);
    /// without them the device is made as usual.
    /// </summary>
    public static D3D11Device? TryCreate(bool debugLayer = false)
    {
        var device = TryCreateDevice(debugLayer, out var context);
        if (device is null && debugLayer) device = TryCreateDevice(debugLayer: false, out context);
        if (device is null) return null;
        var made = new D3D11Device(device, context);
        try
        {
            made.FindDebugLayer();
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

    private static ID3D11Device* TryCreateDevice(bool debugLayer, out ID3D11DeviceContext* context)
    {
        var wanted = D3DFeatureLevel.Level11_0;
        ID3D11Device* device;
        ID3D11DeviceContext* immediate;
        D3DFeatureLevel level;
        // Single-threaded: the renderer's thread is the only one that uses the device, so the runtime needn't lock.
        var flags = D3D11CreateDeviceFlags.BgraSupport | D3D11CreateDeviceFlags.SingleThreaded;
        if (debugLayer) flags |= D3D11CreateDeviceFlags.Debug;
        var hr = Direct3D.D3D11CreateDevice(null, D3DDriverType.Hardware, 0, flags, &wanted, 1, Direct3D.SdkVersion, &device, &level, &immediate);
        if (hr < 0)
        {
            context = null;
            return null;
        }
        context = immediate;
        return device;
    }

    /// <summary>The debug layer's interfaces, which a device made with it answers to and one made without doesn't.</summary>
    private void FindDebugLayer()
    {
        var iid = ID3D11InfoQueue.Iid;
        ID3D11InfoQueue* messages;
        if (((IUnknown*)_device)->QueryInterface(&iid, (void**)&messages) < 0) return;
        iid = ID3D11Debug.Iid;
        ID3D11Debug* debug;
        if (((IUnknown*)_device)->QueryInterface(&iid, (void**)&debug) < 0)
        {
            Com.Release(ref messages);
            return;
        }
        _messages = messages;
        _debug = debug;
        _messages->ClearStoredMessages();
    }

    /// <summary>
    /// On the debug layer, throws if it has told of a warning, an error or corruption since it was last asked, naming
    /// what the renderer had just done (<paramref name="after"/>); off it, does nothing.
    /// </summary>
    public void ThrowIfDebugLayerComplained(string after)
    {
        if (_messages is null) return;
        var messages = _messages->Take(D3D11MessageSeverity.Warning);
        if (messages.Count == 0) return;
        throw new InvalidOperationException($"The Direct3D 11 debug layer complained after {after}:\n  {string.Join("\n  ", messages)}");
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

    }

    /// <summary>
    /// Releases the device and its objects. On the debug layer, throws if the layer told of anything wrong, or if an
    /// object of the device other than the device itself is still alive: something the renderer made and never
    /// released.
    /// </summary>
    public void Dispose()
    {
        if (_context is not null)
        {
            _context->ClearState();
            _context->Flush();
        }
        Com.Release(ref _constants);
        Com.Release(ref _rasterizer);
        Com.Release(ref _blend);
        Com.Release(ref _pixelShader);
        Com.Release(ref _vertexShader);
        Com.Release(ref _context);
        IReadOnlyList<DebugLayerMessage>? complaints = null, alive = null;
        if (_messages is not null && _debug is not null)
        {
            complaints = _messages->Take(D3D11MessageSeverity.Warning);
            if (_debug->ReportLiveDeviceObjects(D3D11ReportLiveObjects.Detail | D3D11ReportLiveObjects.IgnoreInternal) >= 0)
                alive = [.. _messages->Take(D3D11MessageSeverity.Message).Where(m => !IsTheDeviceItself(m))];
        }
        Com.Release(ref _debug);
        Com.Release(ref _messages);
        Com.Release(ref _device);
        if (complaints is { Count: > 0 })
            throw new InvalidOperationException($"The Direct3D 11 debug layer complained before the device was released:\n  {string.Join("\n  ", complaints)}");
        if (alive is { Count: > 0 })
            throw new InvalidOperationException($"The renderer left objects of its device alive:\n  {string.Join("\n  ", alive)}");
    }

    /// <summary>
    /// Whether a live object the debug layer tells of is the device or its immediate context, which the report is
    /// asked of and which belongs to it.
    /// </summary>
    private static bool IsTheDeviceItself(DebugLayerMessage message) =>
        message.Text.Contains("ID3D11Device", StringComparison.Ordinal) || message.Text.Contains("ID3D11Context", StringComparison.Ordinal);

    /// <summary>
    /// The shaders got once per process, the first time a device is made, from the disk when the code was kept
    /// (<see cref="ShaderCache"/>): compiling the pixel shader takes about two seconds on CI's machines, which each
    /// window's first frame would otherwise wait for.
    /// </summary>
    internal static class CompiledShaders
    {
        private static readonly Lock s_lock = new();
        private static byte[]? s_vertex;
        private static byte[]? s_pixel;

        /// <summary>The time getting the code took the first device, for the first frame's budget.</summary>
        public static TimeSpan CompileTime { get; private set; }

        /// <summary>
        /// Where compiled code is kept: the user's folder (<see cref="ShaderCache.ForUser"/>) unless set before the
        /// first device is made. The renderer's tests set a folder of their own, so they neither write the user's nor
        /// depend on what it holds.
        /// </summary>
        public static ShaderCache? Cache { get; set; } = ShaderCache.ForUser();

        /// <summary>Whether the first device's code came from the disk (<see cref="ShaderCache"/>) rather than the compiler.</summary>
        public static bool FromDisk { get; private set; }

        public static (byte[] Vertex, byte[] Pixel) Get()
        {
            lock (s_lock)
            {
                if (s_vertex is null || s_pixel is null)
                {
                    var started = System.Diagnostics.Stopwatch.GetTimestamp();
                    var cache = Cache;
                    var compiler = cache is null ? null : Identify(D3DCompiler.Identity);
                    s_vertex = Get(cache, compiler, Shaders.VertexEntry, Shaders.VertexProfile, out var vertexKept);
                    s_pixel = Get(cache, compiler, Shaders.PixelEntry, Shaders.PixelProfile, out var pixelKept);
                    CompileTime = System.Diagnostics.Stopwatch.GetElapsedTime(started);
                    FromDisk = vertexKept && pixelKept;
                }
                return (s_vertex, s_pixel);
            }
        }

        /// <summary>
        /// The code of one entry point, from the cache when it has it, compiled and kept when not; compiled and not kept
        /// without a cache or a <paramref name="compiler"/> identity.
        /// </summary>
        internal static byte[] Get(ShaderCache? cache, string? compiler, string entry, string profile, out bool kept)
        {
            kept = false;
            if (cache is null || compiler is null) return Compile(entry, profile);
            return cache.Get(ShaderCache.FileName(Shaders.Source, entry, profile, D3DCompiler.DefaultFlags, compiler), () => Compile(entry, profile), out kept);
        }

        /// <summary>
        /// The compiler's identity, or null when the system can't tell it: then nothing is read or kept, since code kept
        /// from a compiler that can't be told apart could be used with another. The cache never makes a device fail.
        /// </summary>
        internal static string? Identify(Func<string> identity)
        {
            try
            {
                return identity();
            }
            catch (Exception e) when (e is WindowsException or IOException or UnauthorizedAccessException)
            {
                return null;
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
