using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// The documents the user opened with an app lately, which Windows keeps by the app's user model id and shows in its
/// jump list's Recent category (<c>SHAddToRecentDocs</c>, <c>IApplicationDocumentLists</c>, <c>IApplicationDestinations</c>;
/// ShlObj_core.h, ShObjIdl_core.h). Called on a thread in a single-threaded apartment.
/// </summary>
internal static unsafe partial class RecentDocuments
{
    public static readonly Guid CLSID_ApplicationDocumentLists = new(0x86BEC222, 0x30F2, 0x47E0, 0x9F, 0x25, 0x60, 0xD1, 0x1C, 0xD7, 0x5C, 0x28);
    public static readonly Guid CLSID_ApplicationDestinations = new(0x86C14003, 0x4D6B, 0x4EF3, 0xA7, 0xB4, 0x05, 0x06, 0x66, 0x3B, 0x2E, 0x68);

    /// <summary><c>SHAddToRecentDocs</c>' data is a <see cref="SHARDAPPIDINFO"/> (<c>SHARD_APPIDINFO</c>).</summary>
    public const uint SHARD_APPIDINFO = 4;

    /// <summary>The list of the documents opened lately (<c>ADLT_RECENT</c>).</summary>
    public const int ADLT_RECENT = 0;

    /// <summary>The jump list's category of the documents opened lately (<c>KDC_RECENT</c>).</summary>
    public const int KDC_RECENT = 2;

    /// <summary>An item opened, and the app it was opened with (<c>SHARDAPPIDINFO</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SHARDAPPIDINFO
    {
        public IShellItem* psi;
        public char* pszAppID;
    }

    /// <summary>
    /// Tells the shell the user opened an item, with <paramref name="flags"/> saying what <paramref name="data"/> is. Never
    /// called with null data: that empties the user's whole list of recent items.
    /// </summary>
    [LibraryImport("shell32.dll")]
    public static partial void SHAddToRecentDocs(uint flags, void* data);
}

/// <summary>An app's lists of the documents opened with it (<c>IApplicationDocumentLists</c>).</summary>
internal unsafe struct IApplicationDocumentLists
{
    public static readonly Guid IID = new(0x3C594F9F, 0x9F30, 0x47A1, 0x97, 0x9A, 0xC9, 0xE8, 0x3D, 0x3D, 0x0A, 0x06);

    /// <summary>The app whose lists these are, by its user model id.</summary>
    public int SetAppID(char* appId) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IApplicationDocumentLists*, char*, int>)Com.Slot(ref this, 3))(Com.This(ref this), appId);

    /// <summary>The list <paramref name="type"/>, at most <paramref name="count"/> items (0: all), as <paramref name="iid"/>.</summary>
    public int GetList(int type, uint count, Guid* iid, void** list) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IApplicationDocumentLists*, int, uint, Guid*, void**, int>)Com.Slot(ref this, 4))(Com.This(ref this), type, count, iid, list);
}

/// <summary>What an app's jump list keeps of the documents opened with it (<c>IApplicationDestinations</c>).</summary>
internal unsafe struct IApplicationDestinations
{
    public static readonly Guid IID = new(0x12337D35, 0x94C6, 0x48A0, 0xBC, 0xE7, 0x6A, 0x9C, 0x69, 0xD4, 0xD6, 0x00);

    /// <summary>The app whose documents these are, by its user model id.</summary>
    public int SetAppID(char* appId) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IApplicationDestinations*, char*, int>)Com.Slot(ref this, 3))(Com.This(ref this), appId);

    /// <summary>Forgets every document the app opened, recent and frequent.</summary>
    public int RemoveAllDestinations() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IApplicationDestinations*, int>)Com.Slot(ref this, 5))(Com.This(ref this));
}
