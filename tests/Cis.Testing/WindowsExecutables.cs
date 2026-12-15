using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Cis.Testing;

/// <summary>Windows's own reading of the resources of an executable file, loaded as data, never run.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class WindowsExecutables
{
    private const uint LoadAsDataFile = 0x2;
    private const uint LoadAsImageResource = 0x20;
    private const nint ManifestType = 24;
    private const nint ProcessManifest = 1;

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadLibraryExW(string file, nint reserved, uint flags);

    [LibraryImport("kernel32.dll")]
    private static partial int FreeLibrary(nint module);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint FindResourceW(nint module, nint name, nint type);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint SizeofResource(nint module, nint resource);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint LoadResource(nint module, nint resource);

    [LibraryImport("kernel32.dll")]
    private static partial void* LockResource(nint data);

    /// <summary>
    /// The application manifest of the executable at <paramref name="path"/> (its RT_MANIFEST resource 1, which the
    /// loader reads when the process starts), or null when it has none.
    /// </summary>
    public static string? Manifest(string path)
    {
        var module = LoadLibraryExW(path, 0, LoadAsDataFile | LoadAsImageResource);
        if (module == 0) throw new InvalidOperationException($"LoadLibraryExW couldn't load {path} as data: error {Marshal.GetLastPInvokeError()}.");
        try
        {
            var resource = FindResourceW(module, ProcessManifest, ManifestType);
            if (resource == 0) return null;
            var size = SizeofResource(module, resource);
            var data = LockResource(LoadResource(module, resource));
            if (data is null) throw new InvalidOperationException($"The manifest of {path} couldn't be loaded: error {Marshal.GetLastPInvokeError()}.");
            return Encoding.UTF8.GetString(new ReadOnlySpan<byte>(data, (int)size));
        }
        finally
        {
            _ = FreeLibrary(module);
        }
    }
}
