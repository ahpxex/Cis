namespace Cis.Interop.Linux;

/// <summary>
/// The C library's functions the Linux code needs that .NET doesn't offer (the runtime loads the C library, glibc's
/// <c>libc.so.6</c>, for the name <c>libc</c>). Each area adds its own in a file of its own, <c>Libc.&lt;Area&gt;.cs</c>.
/// All of them take and return unmanaged types only; those that set <c>errno</c> are imported with
/// <c>SetLastError</c>, read with <see cref="System.Runtime.InteropServices.Marshal.GetLastPInvokeError"/>.
/// </summary>
internal static unsafe partial class Libc
{
    private const string Library = "libc";
}
