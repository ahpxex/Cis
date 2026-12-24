using System.Runtime.InteropServices;
using System.Text;

namespace Cis.Interop.Windows;

/// <summary>
/// The system's HLSL compiler, <c>d3dcompiler_47.dll</c>: in every Windows since 8.1, so shaders are compiled from
/// source at run time, as Metal's are, with no tool needed where the app is built.
/// </summary>
internal static unsafe partial class D3DCompiler
{
    private const string Library = "d3dcompiler_47.dll";

    /// <summary>D3DCOMPILE_SKIP_OPTIMIZATION: no optimization at all.</summary>
    public const uint SkipOptimization = 1 << 2;

    /// <summary>D3DCOMPILE_ENABLE_STRICTNESS: deprecated syntax is an error.</summary>
    public const uint EnableStrictness = 1 << 11;

    /// <summary>D3DCOMPILE_OPTIMIZATION_LEVEL0: the least optimization short of none.</summary>
    public const uint OptimizationLevel0 = 1 << 14;

    /// <summary>D3DCOMPILE_OPTIMIZATION_LEVEL1, the compiler's default, is no bit at all.</summary>
    public const uint OptimizationLevel1 = 0;

    /// <summary>D3DCOMPILE_OPTIMIZATION_LEVEL3: the most optimization.</summary>
    public const uint OptimizationLevel3 = 1 << 15;

    /// <summary>D3DCOMPILE_WARNINGS_ARE_ERRORS.</summary>
    public const uint WarningsAreErrors = 1 << 18;

    [LibraryImport(Library)]
    public static partial int D3DCompile(void* source, nuint sourceSize, byte* sourceName, void* defines, void* include, byte* entryPoint,
        byte* target, uint flags1, uint flags2, ID3DBlob** code, ID3DBlob** errors);

    /// <summary>The flags <see cref="Compile"/> compiles with unless told otherwise: strict, fully optimized, warnings as errors.</summary>
    public const uint DefaultFlags = EnableStrictness | OptimizationLevel3 | WarningsAreErrors;

    /// <summary>
    /// Compiles <paramref name="entryPoint"/> of the HLSL <paramref name="source"/> for <paramref name="target"/>
    /// (<c>vs_5_0</c>, <c>ps_5_0</c>), giving the code, which the caller owns. Throws with the compiler's own message
    /// if the source doesn't compile.
    /// </summary>
    public static ID3DBlob* Compile(string source, string entryPoint, string target, uint flags = DefaultFlags)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(entryPoint);
        ArgumentException.ThrowIfNullOrEmpty(target);
        var text = Encoding.UTF8.GetBytes(source);
        var entry = NullTerminated(entryPoint);
        var profile = NullTerminated(target);
        ID3DBlob* code = null;
        ID3DBlob* errors = null;
        int hr;
        fixed (byte* sourceBytes = text)
        fixed (byte* entryBytes = entry)
        fixed (byte* profileBytes = profile)
        {
            hr = D3DCompile(sourceBytes, (nuint)text.Length, null, null, null, entryBytes, profileBytes, flags, 0, &code, &errors);
        }
        try
        {
            if (hr < 0)
            {
                Com.Release(ref code);
                var message = errors is null ? "" : Encoding.UTF8.GetString(errors->Bytes).TrimEnd('\0', '\n', '\r');
                throw new WindowsException($"HLSL {entryPoint} ({target}) didn't compile: 0x{hr:X8}{(message.Length > 0 ? $"\n{message}" : "")}", hr);
            }
            return code;
        }
        finally
        {
            Com.Release(ref errors);
        }
    }

    /// <summary>
    /// What tells this compiler from another: the file it was loaded from, with its version, size and time of last
    /// change. Compiled code kept from one compiler isn't used with another (a Windows update replaces the file).
    /// </summary>
    public static string Identity()
    {
        var handle = NativeLibrary.Load(Library, typeof(D3DCompiler).Assembly, DllImportSearchPath.System32);
        try
        {
            var path = Kernel32.ModulePath(handle);
            var file = new FileInfo(path);
            var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion;
            return $"{path}|{version}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    [LibraryImport(Library)]
    public static partial int D3DReflect(void* code, nuint codeSize, Guid* iid, void** reflector);

    /// <summary>The ID3D11ShaderReflection that d3dcompiler_47 implements (its <c>_v46</c> IID).</summary>
    public static readonly Guid IidShaderReflection = new(0x8d536ca1, 0x0cca, 0x4956, 0xa8, 0x37, 0x78, 0x69, 0x63, 0x75, 0x55, 0x84);

    /// <summary>What the compiler knows of compiled <paramref name="code"/>: its buffers, their layouts and bindings. The caller owns it.</summary>
    public static ID3D11ShaderReflection* Reflect(ID3DBlob* code)
    {
        ArgumentNullException.ThrowIfNull(code);
        ID3D11ShaderReflection* reflection = null;
        var iid = IidShaderReflection;
        Com.ThrowIfFailed(D3DReflect(code->GetBufferPointer(), code->GetBufferSize(), &iid, (void**)&reflection), "D3DReflect");
        return reflection;
    }

    /// <summary>An ASCII name as the C string the compiler's functions take.</summary>
    internal static byte[] NullTerminated(string ascii)
    {
        ArgumentException.ThrowIfNullOrEmpty(ascii);
        var bytes = new byte[ascii.Length + 1];
        Encoding.ASCII.GetBytes(ascii, bytes);
        return bytes;
    }
}
