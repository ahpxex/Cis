using System.Runtime.InteropServices;
using static Cis.Interop.Windows.Toasts;

namespace Cis.Platform.Windows;

/// <summary>
/// A module's icon resources: its first icon group (the icon Explorer shows for an executable), a directory of images
/// at several sizes (<c>GRPICONDIR</c>), and the images it names (<c>RT_ICON</c>).
/// </summary>
internal static unsafe class WinIconResources
{
    /// <summary>The bytes of <paramref name="module"/>'s first icon group; null if it has none or it can't be read.</summary>
    public static byte[]? FirstGroup(nint module)
    {
        var found = new Found();
        var handle = GCHandle.Alloc(found);
        try
        {
            _ = EnumResourceNamesW(module, RT_GROUP_ICON, &OnName, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        return found.Bytes;
    }

    /// <summary>The bytes of <paramref name="module"/>'s resource <paramref name="id"/> of <paramref name="type"/>; null if there is none.</summary>
    public static byte[]? Resource(nint module, ushort id, nint type) => Resource(module, (nint)id, type);

    private static byte[]? Resource(nint module, nint name, nint type)
    {
        var resource = FindResourceW(module, name, type);
        if (resource == 0) return null;
        var size = SizeofResource(module, resource);
        var loaded = LoadResource(module, resource);
        var data = loaded == 0 ? null : LockResource(loaded);
        return data is null || size == 0 ? null : new ReadOnlySpan<byte>(data, (int)size).ToArray();
    }

    /// <summary>The first icon group an enumeration of the module's names gives, read while its name is valid.</summary>
    private sealed class Found
    {
        public byte[]? Bytes;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static int OnName(nint module, nint type, nint name, nint param)
    {
        try
        {
            ((Found)GCHandle.FromIntPtr(param).Target!).Bytes = Resource(module, name, type);
        }
        catch (Exception e)
        {
            // Nothing crosses into the system: an icon that can't be read is none.
            Console.Error.WriteLine($"cis: the executable's icon couldn't be read: {e.Message}");
        }
        // The first is the one: stop.
        return 0;
    }
}
