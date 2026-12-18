using System.Runtime.InteropServices;
using Microsoft.Win32;
using static Cis.Interop.Windows.Toasts;

namespace Cis.Platform.Windows;

/// <summary>
/// What Windows needs to show an unpackaged app's toasts as the app's and bring the user's responses back to it, written
/// among the user's classes as the app starts (no installer writes them): its user model id's key
/// (<c>AppUserModelId\&lt;id&gt;</c>) with the name and icon toasts show and its activator's class
/// (<c>CustomActivator</c>), and that class's key, whose <c>LocalServer32</c> command starts the executable
/// (<see cref="WinNotificationActivator"/>).
/// </summary>
/// <remarks>
/// <para>
/// A toast's icon is an image file (Windows doesn't read one from an executable's resources): the executable's own
/// icon, its first icon group written out as an <c>.ico</c> file (<see cref="IconOf"/>), in the local application
/// data's <c>Cis\Notifications</c> folder under the activator's class id. Without an icon in the executable, the toast
/// shows the system's.
/// </para>
/// <para>
/// As for the app's schemes and document types (<see cref="WinSystemRun"/>), a key the app wrote before
/// (<see cref="WinSystemRun.OwnerValue"/>) is pointed at the executable as it is now, and one another program holds is
/// left alone.
/// </para>
/// </remarks>
internal static unsafe class WinNotificationRegistration
{
    /// <summary>The switch the activator's command starts the executable with (COM adds <c>-Embedding</c> after it).</summary>
    internal const string ActivatorSwitch = "--cis-notification";

    /// <summary>The command COM runs to start the app for a response: the executable with <see cref="ActivatorSwitch"/>.</summary>
    internal static string Command(string executable) => $"\"{executable}\" {ActivatorSwitch}";

    /// <summary>The folder the toasts' icon files are written in: the local application data's <c>Cis\Notifications</c>.</summary>
    internal static string IconFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cis", "Notifications");

    /// <summary>
    /// Writes the keys of the app <paramref name="appId"/> named <paramref name="owner"/> for <paramref name="executable"/>
    /// under <paramref name="classesKey"/> (the user's classes; the tests give a key of their own), and its icon file in
    /// <paramref name="iconFolder"/>; true if a key changed.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">Windows refused a change.</exception>
    /// <exception cref="IOException">Windows refused a change.</exception>
    internal static bool Register(string appId, string owner, string executable, string? iconFolder = null, string classesKey = WinSystemRun.ClassesKey)
    {
        var classId = WinNotificationActivator.ClassIdOf(appId).ToString("B").ToUpperInvariant();
        var appKey = $@"{classesKey}\AppUserModelId\{appId}";
        var classKey = $@"{classesKey}\CLSID\{classId}";
        if (!WinSystemRun.IsOwnedOrMissing(appKey, owner) || !WinSystemRun.IsOwnedOrMissing(classKey, owner)) return false;
        var icon = WriteIcon(executable, Path.Combine(iconFolder ?? IconFolder, classId + ".ico"));
        var command = Command(executable);
        if (IsSet(appKey, classKey, owner, classId, command, icon)) return false;
        using (var key = Registry.CurrentUser.CreateSubKey(appKey, writable: true))
        {
            key.SetValue("DisplayName", owner, RegistryValueKind.String);
            if (icon is null) key.DeleteValue("IconUri", throwOnMissingValue: false);
            else key.SetValue("IconUri", icon, RegistryValueKind.String);
            key.SetValue("CustomActivator", classId, RegistryValueKind.String);
            key.SetValue(WinSystemRun.OwnerValue, owner, RegistryValueKind.String);
        }
        WinSystemRun.Set(classKey, WinSystemRun.OwnerValue, owner);
        WinSystemRun.Set($@"{classKey}\LocalServer32", "", command);
        return true;
    }

    private static bool IsSet(string appKey, string classKey, string owner, string classId, string command, string? icon)
    {
        using var key = Registry.CurrentUser.OpenSubKey(appKey);
        return key is not null && key.GetValue("DisplayName") as string == owner && key.GetValue("CustomActivator") as string == classId
            && key.GetValue("IconUri") as string == icon && key.GetValue(WinSystemRun.OwnerValue) as string == owner
            && WinSystemRun.Has(classKey, WinSystemRun.OwnerValue, owner) && WinSystemRun.Has($@"{classKey}\LocalServer32", "", command);
    }

    /// <summary>Writes <paramref name="executable"/>'s icon to <paramref name="path"/> unless it holds it already; the path, or null if the executable has none.</summary>
    private static string? WriteIcon(string executable, string path)
    {
        if (IconOf(executable) is not { } icon) return null;
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(icon)) return path;
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, icon);
        File.Move(temporary, path, overwrite: true);
        return path;
    }

    /// <summary>
    /// <paramref name="executable"/>'s first icon group (the icon Explorer shows for it) as the bytes of an <c>.ico</c>
    /// file: its directory, each entry pointing at its image instead of naming a resource, then the images as they are;
    /// null if it has no icon or can't be read.
    /// </summary>
    internal static byte[]? IconOf(string executable)
    {
        var module = LoadLibraryExW(executable, 0, LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE);
        if (module == 0) return null;
        try
        {
            var found = new FirstGroup();
            var handle = GCHandle.Alloc(found);
            try
            {
                _ = EnumResourceNamesW(module, RT_GROUP_ICON, &OnName, GCHandle.ToIntPtr(handle));
            }
            finally
            {
                handle.Free();
            }
            var group = found.Bytes;
            return group is null ? null : IcoOf(group, id => Resource(module, id, RT_ICON));
        }
        finally
        {
            _ = FreeLibrary(module);
        }
    }

    /// <summary>
    /// The <c>.ico</c> file of an icon group resource (<c>GRPICONDIR</c>: six bytes, then 14 for each entry, its last
    /// two the image's resource id), the images given by <paramref name="image"/>; null if the group is malformed or an
    /// image is missing.
    /// </summary>
    internal static byte[]? IcoOf(ReadOnlySpan<byte> group, Func<ushort, byte[]?> image)
    {
        if (group.Length < 6) return null;
        var count = BitConverter.ToUInt16(group[4..6]);
        if (count == 0 || group.Length < 6 + (14 * count)) return null;
        var images = new byte[count][];
        for (var i = 0; i < count; i++)
        {
            if (image(BitConverter.ToUInt16(group.Slice(6 + (14 * i) + 12, 2))) is not { } bytes) return null;
            images[i] = bytes;
        }
        var file = new byte[6 + (16 * count) + images.Sum(b => b.Length)];
        group[..6].CopyTo(file);
        var offset = 6 + (16 * count);
        for (var i = 0; i < count; i++)
        {
            var entry = file.AsSpan(6 + (16 * i), 16);
            // Width, height, colors, reserved, planes, bit count: as the group has them.
            group.Slice(6 + (14 * i), 8).CopyTo(entry);
            _ = BitConverter.TryWriteBytes(entry[8..12], (uint)images[i].Length);
            _ = BitConverter.TryWriteBytes(entry[12..16], (uint)offset);
            images[i].CopyTo(file, offset);
            offset += images[i].Length;
        }
        return file;
    }

    private static byte[]? Resource(nint module, nint name, nint type)
    {
        var resource = FindResourceW(module, name, type);
        if (resource == 0) return null;
        var size = SizeofResource(module, resource);
        var loaded = LoadResource(module, resource);
        var data = loaded == 0 ? null : LockResource(loaded);
        return data is null || size == 0 ? null : new ReadOnlySpan<byte>(data, (int)size).ToArray();
    }

    private static byte[]? Resource(nint module, ushort id, nint type) => Resource(module, (nint)id, type);

    /// <summary>The first icon group an enumeration of the module's names gives, read while its name is valid.</summary>
    private sealed class FirstGroup
    {
        public byte[]? Bytes;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static int OnName(nint module, nint type, nint name, nint param)
    {
        try
        {
            ((FirstGroup)GCHandle.FromIntPtr(param).Target!).Bytes = Resource(module, name, type);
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
