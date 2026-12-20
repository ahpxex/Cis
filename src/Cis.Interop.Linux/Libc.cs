namespace Cis.Interop.Linux;

/// <summary>
/// The C library's functions, each area's in its own file (<c>Libc.&lt;area&gt;.cs</c>). All of them take and return
/// unmanaged types only; those that set <c>errno</c> are imported with <c>SetLastError</c>, read with
/// <see cref="System.Runtime.InteropServices.Marshal.GetLastPInvokeError"/>.
/// </summary>
internal static unsafe partial class Libc
{
    private const string Library = "libc";
}
