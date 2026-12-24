using System.Runtime.InteropServices;
using static Cis.Interop.Windows.Taskbar;

namespace Cis.Interop.Windows;

/// <summary>
/// The taskbar's button of a window (<c>ITaskbarList3</c>, made from <see cref="Taskbar.CLSID_TaskbarList"/>): its
/// progress bar and its overlay icon. Used on the UI thread, once the window's button exists (the window was sent the
/// message <c>TaskbarButtonCreated</c> names).
/// </summary>
internal unsafe struct ITaskbarList3
{
    public static readonly Guid IID = new(0xEA1AFB91, 0x9E28, 0x4B86, 0x90, 0xE9, 0x9E, 0x9F, 0x8A, 0x5E, 0xEF, 0xAF);

    /// <summary>Readies the object; called once, before the others.</summary>
    public int HrInit() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITaskbarList3*, int>)Com.Slot(ref this, 3))(Com.This(ref this));

    /// <summary>Gives the window a button, as the taskbar gives a window that asks for one when it shows.</summary>
    public int AddTab(nint hwnd) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITaskbarList3*, nint, int>)Com.Slot(ref this, 4))(Com.This(ref this), hwnd);

    /// <summary>Takes the window's button away; the window stays as it is.</summary>
    public int DeleteTab(nint hwnd) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITaskbarList3*, nint, int>)Com.Slot(ref this, 5))(Com.This(ref this), hwnd);

    /// <summary>How far the window's task is: <paramref name="completed"/> of <paramref name="total"/>, shown once the state is normal.</summary>
    public int SetProgressValue(nint hwnd, ulong completed, ulong total) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITaskbarList3*, nint, ulong, ulong, int>)Com.Slot(ref this, 9))(Com.This(ref this), hwnd, completed, total);

    /// <summary>Whether the button shows a progress bar, and how (<c>TBPF_</c> of <see cref="Taskbar"/>).</summary>
    public int SetProgressState(nint hwnd, int flags) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITaskbarList3*, nint, int, int>)Com.Slot(ref this, 10))(Com.This(ref this), hwnd, flags);

    /// <summary>Adds the buttons under the window's preview: once for a window, <paramref name="count"/> of them, 7 at most.</summary>
    public int ThumbBarAddButtons(nint hwnd, uint count, THUMBBUTTON* buttons) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITaskbarList3*, nint, uint, THUMBBUTTON*, int>)Com.Slot(ref this, 15))(Com.This(ref this), hwnd, count, buttons);

    /// <summary>Changes the buttons added, each found by its id.</summary>
    public int ThumbBarUpdateButtons(nint hwnd, uint count, THUMBBUTTON* buttons) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITaskbarList3*, nint, uint, THUMBBUTTON*, int>)Com.Slot(ref this, 16))(Com.This(ref this), hwnd, count, buttons);

    /// <summary>
    /// Puts <paramref name="icon"/> over a corner of the button (0 takes it off), described for the screen reader by
    /// <paramref name="description"/>; the taskbar copies the icon, so the caller still owns it.
    /// </summary>
    public int SetOverlayIcon(nint hwnd, nint icon, char* description) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITaskbarList3*, nint, nint, char*, int>)Com.Slot(ref this, 18))(Com.This(ref this), hwnd, icon, description);
}

/// <summary>
/// An app's jump list (<c>ICustomDestinationList</c>, made from <see cref="Taskbar.CLSID_DestinationList"/>): the
/// menu of its taskbar button, whose entries are shell links that start a program. Built whole each time: begun,
/// filled, committed.
/// </summary>
internal unsafe struct ICustomDestinationList
{
    public static readonly Guid IID = new(0x6332DEBF, 0x87B5, 0x4670, 0x90, 0xC0, 0x5E, 0x57, 0xB4, 0x08, 0xA4, 0x9E);

    /// <summary>The app user model id of the app whose list this is; the process's own unless set.</summary>
    public int SetAppID(char* appId) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICustomDestinationList*, char*, int>)Com.Slot(ref this, 3))(Com.This(ref this), appId);

    /// <summary>Begins a new list; <paramref name="removed"/> gets what the user took off the last one (an <see cref="IObjectArray"/> the caller releases).</summary>
    public int BeginList(uint* minSlots, Guid* iid, void** removed) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICustomDestinationList*, uint*, Guid*, void**, int>)Com.Slot(ref this, 4))(Com.This(ref this), minSlots, iid, removed);

    /// <summary>Adds a category named <paramref name="name"/> of <paramref name="items"/> (an <see cref="IObjectArray"/> of shell links).</summary>
    public int AppendCategory(char* name, void* items) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICustomDestinationList*, char*, void*, int>)Com.Slot(ref this, 5))(Com.This(ref this), name, items);

    /// <summary>Appends one of the categories the shell keeps itself (<c>KDC_RECENT</c>: the documents opened lately).</summary>
    public int AppendKnownCategory(int category) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICustomDestinationList*, int, int>)Com.Slot(ref this, 6))(Com.This(ref this), category);

    /// <summary>Adds the app's tasks, <paramref name="items"/> (an <see cref="IObjectArray"/> of shell links), at the list's end.</summary>
    public int AddUserTasks(void* items) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICustomDestinationList*, void*, int>)Com.Slot(ref this, 7))(Com.This(ref this), items);

    /// <summary>Makes the list begun the app's.</summary>
    public int CommitList() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICustomDestinationList*, int>)Com.Slot(ref this, 8))(Com.This(ref this));

    /// <summary>Deletes the list of the app <paramref name="appId"/> names (null: the process's own).</summary>
    public int DeleteList(char* appId) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICustomDestinationList*, char*, int>)Com.Slot(ref this, 10))(Com.This(ref this), appId);

    /// <summary>Gives up the list begun.</summary>
    public int AbortList() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ICustomDestinationList*, int>)Com.Slot(ref this, 11))(Com.This(ref this));
}

/// <summary>A collection of COM objects (<c>IObjectCollection</c>, made from <see cref="Taskbar.CLSID_EnumerableObjectCollection"/>), an <see cref="IObjectArray"/> one adds to.</summary>
internal unsafe struct IObjectCollection
{
    public static readonly Guid IID = new(0x5632B1A4, 0xE38A, 0x400A, 0x92, 0x8A, 0xD4, 0xCD, 0x63, 0x23, 0x02, 0x95);

    /// <summary>How many objects it holds.</summary>
    public int GetCount(uint* count) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IObjectCollection*, uint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), count);

    /// <summary>Adds <paramref name="obj"/>, which it holds a reference to.</summary>
    public int AddObject(void* obj) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IObjectCollection*, void*, int>)Com.Slot(ref this, 5))(Com.This(ref this), obj);
}

/// <summary>A read-only array of COM objects (<c>IObjectArray</c>).</summary>
internal unsafe struct IObjectArray
{
    public static readonly Guid IID = new(0x92CA9DCD, 0x5622, 0x4BBA, 0xA8, 0x05, 0x5E, 0x9F, 0x54, 0x1B, 0xD8, 0xC9);

    /// <summary>How many objects it holds.</summary>
    public int GetCount(uint* count) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IObjectArray*, uint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), count);

    /// <summary>The object at <paramref name="index"/>, queried for <paramref name="iid"/>, which the caller releases.</summary>
    public int GetAt(uint index, Guid* iid, void** obj) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IObjectArray*, uint, Guid*, void**, int>)Com.Slot(ref this, 4))(Com.This(ref this), index, iid, obj);
}

/// <summary>An object's properties (<c>IPropertyStore</c>): here, a shell link's title and kind in a jump list.</summary>
internal unsafe struct IPropertyStore
{
    public static readonly Guid IID = new(0x886D8EEB, 0x8CF2, 0x4446, 0x8D, 0x02, 0xCD, 0xBA, 0x1D, 0xBD, 0xCF, 0x99);

    /// <summary>The property <paramref name="key"/>'s value (empty where unset), which the caller clears (<see cref="Ole32.PropVariantClear"/>).</summary>
    public int GetValue(Taskbar.PROPERTYKEY* key, Taskbar.PROPVARIANT* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IPropertyStore*, Taskbar.PROPERTYKEY*, Taskbar.PROPVARIANT*, int>)Com.Slot(ref this, 5))(Com.This(ref this), key, value);

    /// <summary>Sets the property <paramref name="key"/> to <paramref name="value"/>, which it copies.</summary>
    public int SetValue(Taskbar.PROPERTYKEY* key, Taskbar.PROPVARIANT* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IPropertyStore*, Taskbar.PROPERTYKEY*, Taskbar.PROPVARIANT*, int>)Com.Slot(ref this, 6))(Com.This(ref this), key, value);

    /// <summary>Keeps what was set.</summary>
    public int Commit() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IPropertyStore*, int>)Com.Slot(ref this, 7))(Com.This(ref this));
}

/// <summary>The taskbar's classes, keys and flags, and the functions of the app's identity and attention.</summary>
internal static unsafe partial class Taskbar
{
    public static readonly Guid CLSID_TaskbarList = new(0x56FDF344, 0xFD6D, 0x11D0, 0x95, 0x8A, 0x00, 0x60, 0x97, 0xC9, 0xA0, 0x90);
    public static readonly Guid CLSID_DestinationList = new(0x77F10CF0, 0x3DB5, 0x4966, 0xB5, 0x20, 0xB7, 0xC5, 0x4F, 0xD3, 0x5E, 0xD6);
    public static readonly Guid CLSID_EnumerableObjectCollection = new(0x2D3468C1, 0x36A7, 0x43B6, 0xAC, 0x24, 0xD3, 0xF0, 0x2F, 0xD9, 0x60, 0x7A);

    /// <summary>No progress bar (<c>TBPF_NOPROGRESS</c>).</summary>
    public const int TBPF_NOPROGRESS = 0;

    /// <summary>A bar moving along without an amount (<c>TBPF_INDETERMINATE</c>).</summary>
    public const int TBPF_INDETERMINATE = 1;

    /// <summary>A progress bar of the value set (<c>TBPF_NORMAL</c>).</summary>
    public const int TBPF_NORMAL = 2;

    /// <summary>The bar of the value set, red (<c>TBPF_ERROR</c>).</summary>
    public const int TBPF_ERROR = 4;

    /// <summary>The bar of the value set, yellow (<c>TBPF_PAUSED</c>).</summary>
    public const int TBPF_PAUSED = 8;

    /// <summary>A button of a window's thumbnail toolbar (<c>THUMBBUTTON</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct THUMBBUTTON
    {
        public const int TipLength = 260;

        public uint dwMask;
        public uint iId;
        public uint iBitmap;
        public nint hIcon;
        public fixed char szTip[TipLength];
        public uint dwFlags;
    }

    /// <summary>Which of a <see cref="THUMBBUTTON"/>'s fields say something: its icon, its tooltip, its flags.</summary>
    public const uint THB_ICON = 2, THB_TOOLTIP = 4, THB_FLAGS = 8;

    /// <summary>A <see cref="THUMBBUTTON"/>'s flags: whether it can be pressed, puts the preview away, or isn't there.</summary>
    public const uint THBF_ENABLED = 0, THBF_DISABLED = 1, THBF_DISMISSONCLICK = 2, THBF_HIDDEN = 8;

    /// <summary>In the high word of a <c>WM_COMMAND</c>: the button whose id the low word has was pressed.</summary>
    public const uint THBN_CLICKED = 0x1800;

    /// <summary>A property's key: its set and its id within it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    /// <summary>A property's value: its type (<c>VT_</c>), then the value itself, eight bytes in.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public char* pwszVal;
        [FieldOffset(8)] public short boolVal;
    }

    public const ushort VT_BOOL = 11;
    public const ushort VT_LPWSTR = 31;

    /// <summary>An item's title (<c>PKEY_Title</c>): a jump list entry's text.</summary>
    public static readonly PROPERTYKEY PKEY_Title = new() { fmtid = new(0xF29F85E0, 0x4FF9, 0x1068, 0xAB, 0x91, 0x08, 0x00, 0x2B, 0x27, 0xB3, 0xD9), pid = 2 };

    /// <summary>Whether a jump list entry is a separator (<c>PKEY_AppUserModel_IsDestListSeparator</c>).</summary>
    public static readonly PROPERTYKEY PKEY_AppUserModel_IsDestListSeparator = new() { fmtid = new(0x9F4C2855, 0x9F79, 0x4B39, 0xA8, 0xD0, 0xE1, 0xD4, 0x2D, 0xE1, 0xD5, 0xF3), pid = 6 };

    /// <summary>
    /// Gives the process the app user model id <paramref name="appId"/>, which the taskbar groups its windows by and
    /// pins, and its jump list and notifications are the app's under; set before the first window.
    /// </summary>
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SetCurrentProcessExplicitAppUserModelID(string appId);

    /// <summary>The app user model id this process gave itself, in memory the caller frees (<see cref="Ole32.CoTaskMemFree"/>); a failure if it gave none.</summary>
    [LibraryImport("shell32.dll")]
    public static partial int GetCurrentProcessExplicitAppUserModelID(char** appId);

    /// <summary>A window's app user model id, where it was given one of its own (<c>PKEY_AppUserModel_ID</c>).</summary>
    public static readonly PROPERTYKEY PKEY_AppUserModel_ID = new() { fmtid = new(0x9F4C2855, 0x9F79, 0x4B39, 0xA8, 0xD0, 0xE1, 0xD4, 0x2D, 0xE1, 0xD5, 0xF3), pid = 5 };

    /// <summary>The properties of window <paramref name="hwnd"/> (an <see cref="IPropertyStore"/>, as <paramref name="iid"/>), which the caller owns.</summary>
    [LibraryImport("shell32.dll")]
    public static partial int SHGetPropertyStoreForWindow(nint hwnd, Guid* iid, void** store);

    /// <summary>
    /// The app user model id of a packaged app's <paramref name="process"/>, in <paramref name="length"/> characters
    /// with its terminator (set to how many it needs); <see cref="APPMODEL_ERROR_NO_APPLICATION"/> for a process that
    /// isn't a packaged app's.
    /// </summary>
    [LibraryImport("kernel32.dll")]
    public static partial int GetApplicationUserModelId(nint process, uint* length, char* id);

    public const int APPMODEL_ERROR_NO_APPLICATION = 15703;

    /// <summary>A window's taskbar button and caption flashing for the user's attention (<c>FLASHWINFO</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FLASHWINFO
    {
        public uint cbSize;
        public nint hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    /// <summary>Stops the flashing (<c>FLASHW_STOP</c>).</summary>
    public const uint FLASHW_STOP = 0;

    /// <summary>Flashes the taskbar button (<c>FLASHW_TRAY</c>).</summary>
    public const uint FLASHW_TRAY = 0x2;

    /// <summary>Flashes until the window comes to the foreground (<c>FLASHW_TIMERNOFG</c>).</summary>
    public const uint FLASHW_TIMERNOFG = 0xC;

    /// <summary>Flashes a window's taskbar button (or stops it); the button stays lit after a count runs out, until the window is activated.</summary>
    [LibraryImport("user32.dll")]
    public static partial int FlashWindowEx(FLASHWINFO* info);

    /// <summary>The id of the message named <paramref name="name"/>, the same in every process.</summary>
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint RegisterWindowMessageW(string name);

    /// <summary>Lets <paramref name="message"/> reach <paramref name="hwnd"/> from a process of lower integrity (<c>MSGFLT_ALLOW</c>): Explorer's to an elevated app.</summary>
    [LibraryImport("user32.dll")]
    public static partial int ChangeWindowMessageFilterEx(nint hwnd, uint message, uint action, void* status);

    public const uint MSGFLT_ALLOW = 1;

    /// <summary>Data sent to a window of another process (<c>WM_COPYDATA</c>), which the system copies across.</summary>
    public const uint WM_COPYDATA = 0x004A;

    /// <summary>What <see cref="WM_COPYDATA"/> carries: a number saying what it is, and the bytes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct COPYDATASTRUCT
    {
        public nuint dwData;
        public uint cbData;
        public void* lpData;
    }

    /// <summary>The next top-level window after <paramref name="after"/> of the class and title given (null: any).</summary>
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial nint FindWindowExW(nint parent, nint after, string? className, string? title);

    /// <summary>An icon's parts (<c>ICONINFO</c>): its color bitmap, with alpha, and its mask.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ICONINFO
    {
        public int fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public nint hbmMask;
        public nint hbmColor;
    }

    [LibraryImport("user32.dll")]
    public static partial nint CreateIconIndirect(ICONINFO* info);

    [LibraryImport("user32.dll")]
    public static partial int DestroyIcon(nint icon);

    /// <summary>What an icon or cursor is made of: copies of its bitmaps, the caller's to delete.</summary>
    [LibraryImport("user32.dll")]
    public static partial int GetIconInfo(nint icon, ICONINFO* info);

    /// <summary>A process, opened to ask for what it is (<c>PROCESS_QUERY_LIMITED_INFORMATION</c>).</summary>
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [LibraryImport("kernel32.dll")]
    public static partial nint OpenProcess(uint access, int inherit, uint processId);

    /// <summary>The full path of the executable <paramref name="process"/> runs, in <paramref name="length"/> characters (set to how many were written).</summary>
    [LibraryImport("kernel32.dll")]
    public static partial int QueryFullProcessImageNameW(nint process, uint flags, char* path, uint* length);
}
