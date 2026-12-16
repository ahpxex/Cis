using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>The few kernel32 functions the Windows code needs that .NET doesn't offer.</summary>
internal static unsafe partial class Kernel32
{
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetModuleFileNameW(nint module, char* fileName, uint size);

    /// <summary>The full path of the file a loaded module (a DLL's handle) was loaded from.</summary>
    public static string ModulePath(nint module)
    {
        var buffer = new char[260];
        while (true)
        {
            uint length;
            fixed (char* chars = buffer) length = GetModuleFileNameW(module, chars, (uint)buffer.Length);
            if (length == 0) throw new WindowsException($"GetModuleFileNameW failed: {Marshal.GetLastPInvokeError()}.", Marshal.GetLastPInvokeError());
            // A path that filled the buffer may have been cut short.
            if (length < buffer.Length) return new string(buffer, 0, (int)length);
            buffer = new char[buffer.Length * 2];
        }
    }
}
