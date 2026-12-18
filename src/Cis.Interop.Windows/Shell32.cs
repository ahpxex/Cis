using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>The shell (<c>shell32.dll</c>): its data objects, which hold formats set on them and draw a drag's image.</summary>
internal static unsafe partial class Shell32
{
    /// <summary>
    /// A new data object of the shell's, empty but for what <see cref="IDataObject.SetData"/> puts in it, queried for
    /// <paramref name="iid"/>; the caller owns it. With no folder and items it holds no shell items of its own.
    /// </summary>
    [LibraryImport("shell32.dll")]
    public static partial int SHCreateDataObject(void* folder, uint count, void* items, void* inner, Guid* iid, void** dataObject);
}
