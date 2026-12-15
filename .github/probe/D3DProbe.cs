#:property AllowUnsafeBlocks=true
#:property TreatWarningsAsErrors=false
#:property EnforceCodeStyleInBuild=false

// Scratch probe for roadmap 2.1 (deleted before the branch merges): on the CI runner, which adapters DXGI lists, whether
// Direct3D 11 makes a device with the hardware and the WARP driver types, and whether the system's d3dcompiler_47.dll
// compiles Shader Model 5 source.

using System.Diagnostics;
using System.Runtime.InteropServices;

unsafe
{
    Console.WriteLine($"OS: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");

    // Adapters.
    var factoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
    nint factory;
    Check(Native.CreateDXGIFactory1(&factoryId, &factory), "CreateDXGIFactory1");
    for (uint i = 0; ; i++)
    {
        nint adapter;
        var hr = ((delegate* unmanaged<nint, uint, nint*, int>)Vtbl(factory, 12))(factory, i, &adapter);
        if (hr == unchecked((int)0x887A0002)) break; // DXGI_ERROR_NOT_FOUND
        Check(hr, "EnumAdapters1");
        var desc = stackalloc byte[512];
        Check(((delegate* unmanaged<nint, byte*, int>)Vtbl(adapter, 10))(adapter, desc), "GetDesc1");
        var name = new string((char*)desc);
        var vendor = *(uint*)(desc + 256);
        var device = *(uint*)(desc + 260);
        var flags = *(uint*)(desc + 256 + 16 + (3 * sizeof(nint)) + 8);
        Console.WriteLine($"Adapter {i}: {name} vendor 0x{vendor:X} device 0x{device:X} flags 0x{flags:X}");
        Release(adapter);
    }
    Release(factory);

    // Devices.
    foreach (var (type, label) in new[] { (1, "hardware"), (5, "WARP") })
    {
        nint device, context;
        int level;
        var hr = Native.D3D11CreateDevice(0, type, 0, 0x20, null, 0, 7, &device, &level, &context);
        Console.WriteLine(hr == 0
            ? $"D3D11CreateDevice({label}): feature level 0x{level:X}"
            : $"D3D11CreateDevice({label}) failed: 0x{hr:X8}");
        if (hr == 0)
        {
            Release(context);
            Release(device);
        }
    }

    // The shader compiler.
    const string Source = """
        struct Instance { float4 bounds; float4 color; };
        StructuredBuffer<Instance> instances : register(t0);
        cbuffer Draw : register(b0) { uint baseInstance; };
        struct V { float4 position : SV_Position; nointerpolation uint index : INDEX; };
        V vs(uint vertex : SV_VertexID, uint instance : SV_InstanceID)
        {
            V v;
            Instance i = instances[instance + baseInstance];
            float2 corner = float2(vertex & 1, vertex >> 1);
            v.position = float4(lerp(i.bounds.xy, i.bounds.zw, corner), 0, 1);
            v.index = instance + baseInstance;
            return v;
        }
        float4 ps(V v) : SV_Target { return instances[v.index].color; }
        """;
    var bytes = System.Text.Encoding.ASCII.GetBytes(Source);
    foreach (var (entry, target) in new[] { ("vs", "vs_5_0"), ("ps", "ps_5_0") })
    {
        var watch = Stopwatch.StartNew();
        nint code = 0, errors = 0;
        int hr;
        fixed (byte* source = bytes)
        {
            var e = Marshal.StringToHGlobalAnsi(entry);
            var t = Marshal.StringToHGlobalAnsi(target);
            hr = Native.D3DCompile(source, bytes.Length, 0, 0, 0, e, t, 1 << 15, 0, &code, &errors);
        }
        watch.Stop();
        if (hr == 0)
        {
            var size = ((delegate* unmanaged<nint, nint>)Vtbl(code, 4))(code);
            Console.WriteLine($"D3DCompile({target}): {size} bytes in {watch.Elapsed.TotalMilliseconds:F1} ms");
        }
        else
        {
            var message = errors != 0 ? Marshal.PtrToStringAnsi(((delegate* unmanaged<nint, nint>)Vtbl(errors, 3))(errors)) : "";
            Console.WriteLine($"D3DCompile({target}) failed: 0x{hr:X8} {message}");
        }
        if (code != 0) Release(code);
        if (errors != 0) Release(errors);
    }
    var module = Native.GetModuleHandleW("d3dcompiler_47.dll");
    var path = stackalloc char[520];
    var length = Native.GetModuleFileNameW(module, path, 520);
    Console.WriteLine($"d3dcompiler_47.dll loaded from: {new string(path, 0, (int)length)}");
    Console.WriteLine($"File version: {FileVersionInfo.GetVersionInfo(new string(path, 0, (int)length)).FileVersion}");
}

static unsafe nint Vtbl(nint obj, int slot) => (*(nint**)obj)[slot];

static unsafe void Release(nint obj) => ((delegate* unmanaged<nint, uint>)Vtbl(obj, 2))(obj);

static void Check(int hr, string what)
{
    if (hr != 0) throw new InvalidOperationException($"{what} failed: 0x{hr:X8}");
}

internal static unsafe partial class Native
{
    [LibraryImport("dxgi.dll")]
    public static partial int CreateDXGIFactory1(Guid* riid, nint* factory);

    [LibraryImport("d3d11.dll")]
    public static partial int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags, int* levels, uint count, uint sdk, nint* device, int* level, nint* context);

    [LibraryImport("d3dcompiler_47.dll")]
    public static partial int D3DCompile(byte* source, nint size, nint name, nint defines, nint include, nint entry, nint target, uint flags1, uint flags2, nint* code, nint* errors);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint GetModuleHandleW(string name);

    [LibraryImport("kernel32.dll")]
    public static partial uint GetModuleFileNameW(nint module, char* path, uint size);
}
