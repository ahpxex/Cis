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

    /// <summary>D3DCOMPILE_ENABLE_STRICTNESS: deprecated syntax is an error.</summary>
    public const uint EnableStrictness = 1 << 11;

    /// <summary>D3DCOMPILE_OPTIMIZATION_LEVEL3: the most optimization.</summary>
    public const uint OptimizationLevel3 = 1 << 15;

    /// <summary>D3DCOMPILE_WARNINGS_ARE_ERRORS.</summary>
    public const uint WarningsAreErrors = 1 << 18;

    [LibraryImport(Library)]
    public static partial int D3DCompile(void* source, nuint sourceSize, byte* sourceName, void* defines, void* include, byte* entryPoint,
        byte* target, uint flags1, uint flags2, ID3DBlob** code, ID3DBlob** errors);

    /// <summary>
    /// Compiles <paramref name="entryPoint"/> of the HLSL <paramref name="source"/> for <paramref name="target"/>
    /// (<c>vs_5_0</c>, <c>ps_5_0</c>), giving the code, which the caller owns. Throws with the compiler's own message
    /// if the source doesn't compile.
    /// </summary>
    public static ID3DBlob* Compile(string source, string entryPoint, string target, uint flags = EnableStrictness | OptimizationLevel3 | WarningsAreErrors)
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

    private static byte[] NullTerminated(string ascii)
    {
        var bytes = new byte[ascii.Length + 1];
        Encoding.ASCII.GetBytes(ascii, bytes);
        return bytes;
    }
}
