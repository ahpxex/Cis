namespace Cis.Interop.Windows;

/// <summary>
/// The shell's file operations (<c>IFileOperation</c>, made from <see cref="Shell32.CLSID_FileOperation"/>): items to
/// copy, move or delete queued, then done together by <see cref="PerformOperations"/>, as Explorer does them (a deleted
/// item goes to the Recycle Bin where the flags allow). Used on a thread in a single-threaded apartment.
/// </summary>
internal unsafe struct IFileOperation
{
    public static readonly Guid IID = new(0x947AAB5F, 0x0A5C, 0x4C13, 0xB4, 0xD6, 0x4B, 0xF7, 0x83, 0x6F, 0xC9, 0xF8);

    /// <summary>Has <paramref name="sink"/> (an <c>IFileOperationProgressSink</c>) hear each step, until <see cref="Unadvise"/> with <paramref name="cookie"/>.</summary>
    public int Advise(void* sink, uint* cookie) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileOperation*, void*, uint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), sink, cookie);

    public int Unadvise(uint cookie) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileOperation*, uint, int>)Com.Slot(ref this, 4))(Com.This(ref this), cookie);

    /// <summary>What the operations may show and ask, and how they delete (<c>FOF_</c> and <c>FOFX_</c> flags of <see cref="Shell32"/>).</summary>
    public int SetOperationFlags(uint flags) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileOperation*, uint, int>)Com.Slot(ref this, 5))(Com.This(ref this), flags);

    /// <summary>Queues <paramref name="item"/> (an <see cref="IShellItem"/>) to be deleted; <paramref name="sink"/> may be null.</summary>
    public int DeleteItem(IShellItem* item, void* sink) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileOperation*, IShellItem*, void*, int>)Com.Slot(ref this, 18))(Com.This(ref this), item, sink);

    /// <summary>Does what was queued; it fails, or <see cref="GetAnyOperationsAborted"/> says so, where something wasn't done.</summary>
    public int PerformOperations() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileOperation*, int>)Com.Slot(ref this, 21))(Com.This(ref this));

    /// <summary>Whether any operation was stopped part way (by the user, or by a sink's answer), though <see cref="PerformOperations"/> succeeded.</summary>
    public int GetAnyOperationsAborted(int* aborted) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IFileOperation*, int*, int>)Com.Slot(ref this, 22))(Com.This(ref this), aborted);
}

/// <summary>A shortcut (<c>IShellLinkW</c>, made from <see cref="Shell32.CLSID_ShellLink"/>): what it points at.</summary>
internal unsafe struct IShellLinkW
{
    public static readonly Guid IID = new(0x000214F9, 0x0000, 0x0000, 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46);

    /// <summary>The path of the file or folder it points at, in <paramref name="length"/> characters; S_FALSE where it points at no file (an app, a place of the shell).</summary>
    public int GetPath(char* path, int length, void* findData, uint flags) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IShellLinkW*, char*, int, void*, uint, int>)Com.Slot(ref this, 3))(Com.This(ref this), path, length, findData, flags);

    /// <summary>What it points at as an ID list, which the caller frees with <see cref="Ole32.CoTaskMemFree"/>; null for nothing.</summary>
    public int GetIDList(void** idList) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IShellLinkW*, void**, int>)Com.Slot(ref this, 4))(Com.This(ref this), idList);

    /// <summary>Sets what it says it does (a tooltip in a jump list).</summary>
    public int SetDescription(char* description) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IShellLinkW*, char*, int>)Com.Slot(ref this, 7))(Com.This(ref this), description);

    /// <summary>Sets the folder it starts its program in.</summary>
    public int SetWorkingDirectory(char* folder) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IShellLinkW*, char*, int>)Com.Slot(ref this, 9))(Com.This(ref this), folder);

    /// <summary>The command-line arguments it starts its program with, in <paramref name="length"/> characters.</summary>
    public int GetArguments(char* arguments, int length) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IShellLinkW*, char*, int, int>)Com.Slot(ref this, 10))(Com.This(ref this), arguments, length);

    /// <summary>Sets the command-line arguments it starts its program with.</summary>
    public int SetArguments(char* arguments) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IShellLinkW*, char*, int>)Com.Slot(ref this, 11))(Com.This(ref this), arguments);

    /// <summary>Sets its icon: the one at <paramref name="index"/> in the file at <paramref name="path"/>.</summary>
    public int SetIconLocation(char* path, int index) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IShellLinkW*, char*, int, int>)Com.Slot(ref this, 17))(Com.This(ref this), path, index);

    /// <summary>Points it at the file or folder at <paramref name="path"/>.</summary>
    public int SetPath(char* path) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IShellLinkW*, char*, int>)Com.Slot(ref this, 20))(Com.This(ref this), path);
}

/// <summary>An object kept in a file (<c>IPersistFile</c>): here, a shortcut's <c>.lnk</c>.</summary>
internal unsafe struct IPersistFile
{
    public static readonly Guid IID = new(0x0000010B, 0x0000, 0x0000, 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46);

    /// <summary>Reads the object from the file at <paramref name="path"/>, opened in <paramref name="mode"/> (<c>STGM_</c> flags; 0 to read).</summary>
    public int Load(char* path, uint mode) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IPersistFile*, char*, uint, int>)Com.Slot(ref this, 5))(Com.This(ref this), path, mode);

    /// <summary>Writes the object to the file at <paramref name="path"/>.</summary>
    public int Save(char* path, int remember) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IPersistFile*, char*, int, int>)Com.Slot(ref this, 6))(Com.This(ref this), path, remember);
}
