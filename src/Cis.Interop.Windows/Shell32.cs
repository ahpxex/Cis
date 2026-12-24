using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// The shell (<c>shell32.dll</c>): its data objects, which hold formats set on them, and its drag image helper, which
/// shows a drag's image as it moves over windows that ask it to (Explorer's, and Cis's); Explorer showing an item, a
/// file opened as Explorer opens it, and the file operations that move one to the Recycle Bin.
/// </summary>
internal static unsafe partial class Shell32
{
    /// <summary>
    /// A new data object of the shell's, empty but for what <see cref="IDataObject.SetData"/> puts in it, queried for
    /// <paramref name="iid"/>; the caller owns it. With no folder and items it holds no shell items of its own.
    /// </summary>
    [LibraryImport("shell32.dll")]
    public static partial int SHCreateDataObject(void* folder, uint count, void* items, void* inner, Guid* iid, void** dataObject);

    /// <summary>The shell's drag image helper (<c>CLSID_DragDropHelper</c>): a source's <see cref="IDragSourceHelper"/> and a target's <see cref="IDropTargetHelper"/>.</summary>
    public static readonly Guid CLSID_DragDropHelper = new(0x4657278A, 0x411B, 0x11D2, 0x83, 0x9A, 0x00, 0xC0, 0x4F, 0xD9, 0x18, 0xD0);

    /// <summary>A drag's image as a source gives it: a 32-bit premultiplied bitmap the helper then owns, and where the pointer is in it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SHDRAGIMAGE
    {
        public int cx;
        public int cy;
        public int offsetX;
        public int offsetY;
        public nint hbmpDragImage;
        public uint crColorKey;
    }

    /// <summary>No color is transparent: the bitmap's alpha says what is.</summary>
    public const uint CLR_NONE = 0xFFFFFFFF;

    /// <summary>What the helper's drag window takes to show the image set on the data object anew (<c>DDWM_UPDATEWINDOW</c>).</summary>
    public const uint DDWM_UPDATEWINDOW = 0x0400 + 3;

    /// <summary>
    /// The item at <paramref name="name"/> (a full path) as an ID list, which the caller frees with
    /// <see cref="Ole32.CoTaskMemFree"/>; fails where nothing is there.
    /// </summary>
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHParseDisplayName(string name, nint bindContext, void** idList, uint attributesAsked, uint* attributes);

    /// <summary>
    /// An ID list for a file of the full path <paramref name="path"/>, there or not, made without looking at the disk; the
    /// caller frees it with <see cref="Ole32.CoTaskMemFree"/>. Null where it can't be made.
    /// </summary>
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial void* SHSimpleIDListFromPath(string path);

    /// <summary>The shell item of the full ID list <paramref name="idList"/>, as <paramref name="iid"/>.</summary>
    [LibraryImport("shell32.dll")]
    public static partial int SHCreateItemFromIDList(void* idList, Guid* iid, void** item);

    /// <summary>Tells the shell something changed that it shows: here, that file types' and schemes' associations did (<see cref="SHCNE_ASSOCCHANGED"/>).</summary>
    [LibraryImport("shell32.dll")]
    public static partial void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);

    /// <summary>The associations of file types or schemes changed (<c>SHCNE_ASSOCCHANGED</c>).</summary>
    public const int SHCNE_ASSOCCHANGED = 0x08000000;

    /// <summary>The items <see cref="SHChangeNotify"/> is given are item id lists (<c>SHCNF_IDLIST</c>), here none.</summary>
    public const uint SHCNF_IDLIST = 0;

    /// <summary>A file or folder changed (<c>SHCNE_UPDATEITEM</c>): Explorer reads its icon again.</summary>
    public const int SHCNE_UPDATEITEM = 0x00002000;

    /// <summary>A folder's contents changed (<c>SHCNE_UPDATEDIR</c>).</summary>
    public const int SHCNE_UPDATEDIR = 0x00001000;

    /// <summary>The items <see cref="SHChangeNotify"/> is given are full paths (<c>SHCNF_PATHW</c>).</summary>
    public const uint SHCNF_PATHW = 0x0005;

    /// <summary>
    /// Has Explorer show the folder <paramref name="folder"/> (an ID list) with <paramref name="count"/> of its items
    /// selected, or, given none, the folder's parent with the folder selected; in a window of its own, brought forward.
    /// </summary>
    [LibraryImport("shell32.dll")]
    public static partial int SHOpenFolderAndSelectItems(void* folder, uint count, void** items, uint flags);

    /// <summary>Does what <paramref name="info"/> asks as Explorer would (opens a file with its app); false with the last error set if it couldn't.</summary>
    [LibraryImport("shell32.dll", SetLastError = true)]
    public static partial int ShellExecuteExW(SHELLEXECUTEINFOW* info);

    /// <summary>What <see cref="ShellExecuteExW"/> is to do (<c>SHELLEXECUTEINFOW</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SHELLEXECUTEINFOW
    {
        public uint cbSize;
        public uint fMask;
        public nint hwnd;
        public char* lpVerb;
        public char* lpFile;
        public char* lpParameters;
        public char* lpDirectory;
        public int nShow;
        public nint hInstApp;
        public void* lpIDList;
        public char* lpClass;
        public nint hkeyClass;
        public uint dwHotKey;
        public nint hIconOrMonitor;
        public nint hProcess;
    }

    /// <summary>Shows no message where it fails: the caller says what went wrong, or doesn't (<c>SEE_MASK_FLAG_NO_UI</c>).</summary>
    public const uint SEE_MASK_FLAG_NO_UI = 0x00000400;

    /// <summary>The shell's file operations (<c>CLSID_FileOperation</c>): an <see cref="IFileOperation"/>.</summary>
    public static readonly Guid CLSID_FileOperation = new(0x3AD05575, 0x8857, 0x4850, 0x92, 0x77, 0x11, 0xB8, 0x5B, 0xDB, 0x8E, 0x09);

    /// <summary>A shortcut (<c>CLSID_ShellLink</c>): an <see cref="IShellLinkW"/>, loaded from a file through its <see cref="IPersistFile"/>.</summary>
    public static readonly Guid CLSID_ShellLink = new(0x00021401, 0x0000, 0x0000, 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46);

    // What a file operation may show and ask (FILEOP_FLAGS and their extensions): nothing, here.
    public const uint FOF_SILENT = 0x0004;
    public const uint FOF_NOCONFIRMATION = 0x0010;
    public const uint FOF_ALLOWUNDO = 0x0040;
    public const uint FOF_NOCONFIRMMKDIR = 0x0200;
    public const uint FOF_NOERRORUI = 0x0400;
    public const uint FOFX_RECYCLEONDELETE = 0x00080000;
    public const uint FOFX_EARLYFAILURE = 0x00100000;

    /// <summary>
    /// In the flags a progress sink is told before an item is deleted: it goes to the Recycle Bin. Without it the item
    /// would be deleted for good (too large for the bin, or on a volume that has none) (<c>TSF_DELETE_RECYCLE_IF_POSSIBLE</c>).
    /// </summary>
    public const uint TSF_DELETE_RECYCLE_IF_POSSIBLE = 0x00000080;

    /// <summary>What a progress sink answers to stop the operation before an item: <c>HRESULT_FROM_WIN32(ERROR_CANCELLED)</c>.</summary>
    public const int ERROR_CANCELLED_RESULT = unchecked((int)0x800704C7);

    /// <summary>
    /// A file of the type <paramref name="assoc"/> (an extension, <c>.txt</c>, or a class, <c>Folder</c>): the
    /// <paramref name="kind"/> of string its default verb has; with no buffer, only whether there is one (S_FALSE and the
    /// length then), failing with <c>ERROR_NO_ASSOCIATION</c> where nothing is.
    /// </summary>
    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int AssocQueryStringW(uint flags, int kind, string assoc, string? extra, char* output, uint* length);

    /// <summary>The type's own settings only, not those of the shell's Unknown type, which opens the Open with dialog (<c>ASSOCF_INIT_IGNOREUNKNOWN</c>).</summary>
    public const uint ASSOCF_INIT_IGNOREUNKNOWN = 0x00000400;

    /// <summary>The association is a URL's scheme (<c>https</c>), not a file's type (<c>ASSOCF_IS_PROTOCOL</c>).</summary>
    public const uint ASSOCF_IS_PROTOCOL = 0x00001000;

    /// <summary>The command line the verb runs (<c>ASSOCSTR_COMMAND</c>).</summary>
    public const int ASSOCSTR_COMMAND = 1;

    /// <summary>The program of the command line (<c>ASSOCSTR_EXECUTABLE</c>).</summary>
    public const int ASSOCSTR_EXECUTABLE = 2;

    /// <summary>The name of the program (<c>ASSOCSTR_FRIENDLYAPPNAME</c>).</summary>
    public const int ASSOCSTR_FRIENDLYAPPNAME = 4;

    /// <summary>The app user model id of the app the user's settings give the type or scheme (<c>ASSOCSTR_APPID</c>).</summary>
    public const int ASSOCSTR_APPID = 21;

    // What an item's image is (SIIGBF): its icon, or its thumbnail, failing where it has none.
    public const uint SIIGBF_ICONONLY = 0x4;
    public const uint SIIGBF_THUMBNAILONLY = 0x8;

    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE
    {
        public int cx;
        public int cy;
    }

    /// <summary>The COM object the verb is handed to instead (<c>ASSOCSTR_DELEGATEEXECUTE</c>): a packaged app's, Explorer's own.</summary>
    public const int ASSOCSTR_DELEGATEEXECUTE = 18;

    /// <summary>The drop target the verb's files are dropped on instead (<c>ASSOCSTR_DROPTARGET</c>).</summary>
    public const int ASSOCSTR_DROPTARGET = 17;
}

/// <summary>Makes the picture Explorer shows an item of the shell by (<c>IShellItemImageFactory</c>), which every item gives.</summary>
internal unsafe struct IShellItemImageFactory
{
    public static readonly Guid IID = new(0xBCC18B79, 0xBA16, 0x442F, 0x80, 0xC4, 0x8A, 0x59, 0xC3, 0x0C, 0x46, 0x3B);

    /// <summary>The picture within <paramref name="size"/>, as a GDI bitmap the caller deletes.</summary>
    public int GetImage(Shell32.SIZE size, uint flags, nint* bitmap) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IShellItemImageFactory*, Shell32.SIZE, uint, nint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), size, flags, bitmap);
}

/// <summary>A drag source's side of the shell's drag image helper: puts the drag's image on its data object.</summary>
internal unsafe struct IDragSourceHelper
{
    public static readonly Guid IID = new(0xDE5BF786, 0x477A, 0x11D2, 0x83, 0x9D, 0x00, 0xC0, 0x4F, 0xD9, 0x18, 0xD0);

    /// <summary>Stores <paramref name="image"/> on <paramref name="dataObject"/>; the helper owns the bitmap if it succeeds.</summary>
    public int InitializeFromBitmap(Shell32.SHDRAGIMAGE* image, IDataObject* dataObject) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDragSourceHelper*, Shell32.SHDRAGIMAGE*, IDataObject*, int>)Com.Slot(ref this, 3))(Com.This(ref this), image, dataObject);
}

/// <summary>A drop target's side of the shell's drag image helper: shows the drag's image over the target's window.</summary>
internal unsafe struct IDropTargetHelper
{
    public static readonly Guid IID = new(0x4657278B, 0x411B, 0x11D2, 0x83, 0x9A, 0x00, 0xC0, 0x4F, 0xD9, 0x18, 0xD0);

    public int DragEnter(nint hwnd, IDataObject* dataObject, User32.POINT* point, uint effect) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDropTargetHelper*, nint, IDataObject*, User32.POINT*, uint, int>)Com.Slot(ref this, 3))(Com.This(ref this), hwnd, dataObject, point, effect);

    public int DragLeave() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDropTargetHelper*, int>)Com.Slot(ref this, 4))(Com.This(ref this));

    public int DragOver(User32.POINT* point, uint effect) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDropTargetHelper*, User32.POINT*, uint, int>)Com.Slot(ref this, 5))(Com.This(ref this), point, effect);

    public int Drop(IDataObject* dataObject, User32.POINT* point, uint effect) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDropTargetHelper*, IDataObject*, User32.POINT*, uint, int>)Com.Slot(ref this, 6))(Com.This(ref this), dataObject, point, effect);
}
