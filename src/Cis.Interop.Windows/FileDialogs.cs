using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// The shell's Common Item Dialog (<c>IFileOpenDialog</c>, <c>IFileSaveDialog</c>): the system's dialogs for files to
/// open, where to save one, and a folder. Made with <c>CoCreateInstance</c> on a thread in a single-threaded apartment,
/// and called on it.
/// </summary>
internal static unsafe partial class FileDialogs
{
    public static readonly Guid CLSID_FileOpenDialog = new(0xDC1C5A9C, 0xE88A, 0x4DDE, 0xA5, 0xA1, 0x60, 0xF8, 0x2A, 0x20, 0xAE, 0xF7);
    public static readonly Guid CLSID_FileSaveDialog = new(0xC0B4E2F3, 0xBA21, 0x4773, 0x8D, 0xBA, 0x33, 0x5E, 0xC9, 0x46, 0xEB, 0x8B);

    // The dialog's options (FILEOPENDIALOGOPTIONS).
    public const uint FOS_OVERWRITEPROMPT = 0x2;
    public const uint FOS_NOCHANGEDIR = 0x8;
    public const uint FOS_PICKFOLDERS = 0x20;
    public const uint FOS_FORCEFILESYSTEM = 0x40;
    public const uint FOS_ALLOWMULTISELECT = 0x200;
    public const uint FOS_PATHMUSTEXIST = 0x800;
    public const uint FOS_FILEMUSTEXIST = 0x1000;
    public const uint FOS_FORCESHOWHIDDEN = 0x10000000;

    /// <summary>An item's display name as its full path in the file system (<c>SIGDN_FILESYSPATH</c>).</summary>
    public const uint SIGDN_FILESYSPATH = 0x80058000;

    /// <summary><c>Show</c>'s answer when the user cancelled: <c>HRESULT_FROM_WIN32(ERROR_CANCELLED)</c>.</summary>
    public const int ERROR_CANCELLED_RESULT = unchecked((int)0x800704C7);

    /// <summary>The shell item for the file or folder at <paramref name="path"/> (a full path), as <paramref name="iid"/>.</summary>
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHCreateItemFromParsingName(string path, nint bindContext, Guid* iid, void** item);

    /// <summary>A kind of file the dialog offers: what it is called, and the patterns of its names (<c>*.epub;*.txt</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct COMDLG_FILTERSPEC
    {
        public char* pszName;
        public char* pszSpec;
    }
}

/// <summary>
/// What the file dialogs share (<c>IFileDialog</c>, after <c>IModalWindow</c>): the open and the save dialog are both
/// one, their own methods after these.
/// </summary>
internal unsafe struct IFileDialog
{
    /// <summary>Shows the dialog owned by <paramref name="owner"/>, until the user is done; <see cref="FileDialogs.ERROR_CANCELLED_RESULT"/> when they cancelled.</summary>
    public int Show(nint owner) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialog*, nint, int>)Com.Slot(ref this, 3))(Com.This(ref this), owner);

    public int SetFileTypes(uint count, FileDialogs.COMDLG_FILTERSPEC* types) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialog*, uint, FileDialogs.COMDLG_FILTERSPEC*, int>)Com.Slot(ref this, 4))(Com.This(ref this), count, types);

    /// <summary>Chooses the kind offered first, counting from 1.</summary>
    public int SetFileTypeIndex(uint index) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialog*, uint, int>)Com.Slot(ref this, 5))(Com.This(ref this), index);

    /// <summary>Has <paramref name="events"/> (an <c>IFileDialogEvents</c>) hear what happens in the dialog, until <see cref="Unadvise"/>.</summary>
    public int Advise(void* events, uint* cookie) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialog*, void*, uint*, int>)Com.Slot(ref this, 7))(Com.This(ref this), events, cookie);

    public int Unadvise(uint cookie) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialog*, uint, int>)Com.Slot(ref this, 8))(Com.This(ref this), cookie);

    public int SetOptions(uint options) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialog*, uint, int>)Com.Slot(ref this, 9))(Com.This(ref this), options);

    public int GetOptions(uint* options) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialog*, uint*, int>)Com.Slot(ref this, 10))(Com.This(ref this), options);

    /// <summary>The folder it starts in this time, whatever it showed last.</summary>
    public int SetFolder(IShellItem* folder) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialog*, IShellItem*, int>)Com.Slot(ref this, 12))(Com.This(ref this), folder);

    public int SetFileName(char* name) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialog*, char*, int>)Com.Slot(ref this, 15))(Com.This(ref this), name);

    public int SetTitle(char* title) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialog*, char*, int>)Com.Slot(ref this, 17))(Com.This(ref this), title);

    /// <summary>What the button accepting the choice says; an ampersand marks its access key.</summary>
    public int SetOkButtonLabel(char* label) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialog*, char*, int>)Com.Slot(ref this, 18))(Com.This(ref this), label);

    /// <summary>The item chosen, once <see cref="Show"/> succeeded (the save dialog's, or the folder).</summary>
    public int GetResult(IShellItem** item) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialog*, IShellItem**, int>)Com.Slot(ref this, 20))(Com.This(ref this), item);

    /// <summary>The extension, without the dot, a name the user gave without one gets.</summary>
    public int SetDefaultExtension(char* extension) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialog*, char*, int>)Com.Slot(ref this, 22))(Com.This(ref this), extension);

    /// <summary>Closes the dialog while it is shown (from its events), <see cref="Show"/> answering <paramref name="result"/>.</summary>
    public int Close(int result) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialog*, int, int>)Com.Slot(ref this, 23))(Com.This(ref this), result);

    /// <summary>The open dialog's items chosen (<c>IFileOpenDialog::GetResults</c>), once <see cref="Show"/> succeeded.</summary>
    public int GetResults(IShellItemArray** items) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialog*, IShellItemArray**, int>)Com.Slot(ref this, 27))(Com.This(ref this), items);

    public static readonly Guid IID_IFileOpenDialog = new(0xD57C7288, 0xD4AD, 0x4768, 0xBE, 0x02, 0x9D, 0x96, 0x95, 0x32, 0xD9, 0x60);
    public static readonly Guid IID_IFileSaveDialog = new(0x84BCCD23, 0x5FDE, 0x4CDB, 0xAE, 0xA4, 0xAF, 0x64, 0xB8, 0x3D, 0x78, 0xAB);
}

/// <summary>What an app adds to a file dialog (<c>IFileDialogCustomize</c>, which the dialogs also are), before it shows.</summary>
internal unsafe struct IFileDialogCustomize
{
    public static readonly Guid IID = new(0xE6FDD21A, 0x163F, 0x4975, 0x9C, 0x8C, 0xA6, 0x9F, 0x1B, 0xA3, 0x70, 0x34);

    /// <summary>Adds a line of text under the files, as the control <paramref name="id"/> (the app's number for it).</summary>
    public int AddText(uint id, char* text) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileDialogCustomize*, uint, char*, int>)Com.Slot(ref this, 11))(Com.This(ref this), id, text);
}

/// <summary>An item of the shell's namespace (<c>IShellItem</c>): here, a file or folder in the file system.</summary>
internal unsafe struct IShellItem
{
    public static readonly Guid IID = new(0x43826D1E, 0xE718, 0x42EE, 0xBC, 0x55, 0xA1, 0xE2, 0x61, 0xC3, 0x7B, 0xFE);

    /// <summary>Its name as <paramref name="kind"/> has it, in memory the caller frees with <c>CoTaskMemFree</c>.</summary>
    public int GetDisplayName(uint kind, char** name) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IShellItem*, uint, char**, int>)Com.Slot(ref this, 5))(Com.This(ref this), kind, name);

    /// <summary>Its full path in the file system; null where it has none.</summary>
    public string? FileSystemPath()
    {
        char* name = null;
        if (GetDisplayName(FileDialogs.SIGDN_FILESYSPATH, &name) < 0 || name is null) return null;
        try
        {
            return new string(name);
        }
        finally
        {
            Ole32.CoTaskMemFree(name);
        }
    }
}

/// <summary>Items of the shell's namespace (<c>IShellItemArray</c>), as the open dialog gives those chosen.</summary>
internal unsafe struct IShellItemArray
{
    public int GetCount(uint* count) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IShellItemArray*, uint*, int>)Com.Slot(ref this, 7))(Com.This(ref this), count);

    public int GetItemAt(uint index, IShellItem** item) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IShellItemArray*, uint, IShellItem**, int>)Com.Slot(ref this, 8))(Com.This(ref this), index, item);
}

/// <summary>An object shown in a window (<c>IOleWindow</c>): a file dialog, asked for the window it is shown in.</summary>
internal unsafe struct IOleWindow
{
    public static readonly Guid IID = new(0x00000114, 0x0000, 0x0000, 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46);

    public int GetWindow(nint* window) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IOleWindow*, nint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), window);
}
