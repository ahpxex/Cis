namespace Cis.Interop.Linux;

/// <summary>
/// The C library's functions the Linux code needs that .NET doesn't offer (the runtime loads the C library, glibc's
/// <c>libc.so.6</c>, for the name <c>libc</c>). Each area adds its own in a file of its own, <c>Libc.&lt;Area&gt;.cs</c>.
/// </summary>
internal static unsafe partial class Libc
{
    private const string Library = "libc";
}
