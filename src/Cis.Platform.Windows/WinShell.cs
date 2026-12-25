using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

/// <summary>
/// What the app asks of Explorer: to show an item (<see cref="Reveal"/>), to open a file as a double-click there does
/// (<see cref="Open"/>) or a URL as a click on a link does (<see cref="OpenUrl"/>), and to move an item to the Recycle
/// Bin (<see cref="TrashAsync"/>).
/// </summary>
internal static unsafe partial class WinShell
{
    // How deep a shortcut to a shortcut is followed: Explorer follows such chains too, but none go far.
    private const int ShortcutDepth = 4;

    // HRESULT_FROM_WIN32 of ERROR_FILE_NOT_FOUND and ERROR_PATH_NOT_FOUND.
    private const int FileNotFoundResult = unchecked((int)0x80070002);
    private const int PathNotFoundResult = unchecked((int)0x80070003);

    /// <summary>
    /// Has Explorer show the item at <paramref name="path"/> (a full path) selected in its folder, in a window of its own
    /// (<c>SHOpenFolderAndSelectItems</c>); false where there is nothing there. On a thread with COM (the UI thread).
    /// </summary>
    public static bool Reveal(string path)
    {
        void* item = null;
        if (Shell32.SHParseDisplayName(path, 0, &item, 0, null) < 0 || item is null) return false;
        try
        {
            return Shell32.SHOpenFolderAndSelectItems(item, 0, null, 0) >= 0;
        }
        finally
        {
            Ole32.CoTaskMemFree(item);
        }
    }

    /// <summary>
    /// Opens the item at <paramref name="path"/> with its type's default verb (<c>ShellExecuteExW</c>), as a double-click
    /// on it in Explorer does: false where nothing opens it (<see cref="Opens"/>). On a thread with COM (the UI thread).
    /// </summary>
    /// <remarks>
    /// The shell's own answer can't be what says so: given a file of a type no app has, <c>ShellExecuteExW</c> opens the
    /// Open with dialog whatever its flags say (<c>SEE_MASK_FLAG_NO_UI</c> silences only its error messages), which is
    /// the system saying it, the app's to do or not. So the type is asked first, as the dialog's settings aren't.
    /// </remarks>
    public static bool Open(string path)
    {
        if (!Opens(path, 0)) return false;
        fixed (char* file = path)
        {
            var info = new Shell32.SHELLEXECUTEINFOW
            {
                cbSize = (uint)sizeof(Shell32.SHELLEXECUTEINFOW),
                fMask = Shell32.SEE_MASK_FLAG_NO_UI,
                lpFile = file,
                nShow = User32.SW_SHOWNORMAL,
            };
            return Shell32.ShellExecuteExW(&info) != 0;
        }
    }

    /// <summary>
    /// Whether something opens the item at <paramref name="path"/>: a folder opens in Explorer; a file's type does if it
    /// has an app (<see cref="HasApp"/>); a shortcut, whose type has none, if what it points at does (where it points at
    /// no file, at an app or a place of the shell, Explorer opens that).
    /// </summary>
    /// <remarks>
    /// Only for opening the item (<see cref="Open"/>), which the user asked for: what a shortcut points at is looked for
    /// wherever it is, on another computer too, as opening it does. Saying what opens a file (<see cref="WinDefaultApps"/>)
    /// or showing it (<see cref="WinFileImages"/>) keeps to this computer (<see cref="WinNamedPlaces"/>).
    /// </remarks>
    internal static bool Opens(string path, int depth)
    {
        if (Directory.Exists(path)) return true;
        if (!File.Exists(path)) return false;
        var extension = System.IO.Path.GetExtension(path);
        if (extension.Length > 1 && HasApp(extension, 0)) return true;
        return depth < ShortcutDepth && ShortcutTarget(path) switch
        {
            null => false,
            "" => true,
            var target => Opens(target, depth + 1),
        };
    }

    /// <summary>
    /// Whether the type or scheme <paramref name="assoc"/> (<paramref name="flags"/>: 0 for a file's extension,
    /// <see cref="Shell32.ASSOCF_IS_PROTOCOL"/> for a URL's scheme) has an app: its default verb has a command, a COM
    /// object it is handed to (a packaged app, Explorer's own) or a drop target. The shell's Unknown type is left out,
    /// and so is a verb that is the Open with dialog (the command <c>OpenWith.exe</c>, its delegate), which Windows sets
    /// for a scheme no app has (<c>tel</c> on a computer without a phone app) and a type whose app went.
    /// </summary>
    internal static bool HasApp(string assoc, uint flags)
    {
        flags |= Shell32.ASSOCF_INIT_IGNOREUNKNOWN;
        var command = Query(assoc, flags, Shell32.ASSOCSTR_COMMAND);
        var handedTo = Query(assoc, flags, Shell32.ASSOCSTR_DELEGATEEXECUTE);
        if (IsOpenWith(command, handedTo)) return false;
        return command is not null || handedTo is not null || Query(assoc, flags, Shell32.ASSOCSTR_DROPTARGET) is not null;
    }

    /// <summary>The Open with dialog's delegate (<c>OpenWith.exe</c>'s), as Windows registers it for what has no app.</summary>
    private static readonly Guid s_openWithDelegate = new(0xE44E9428, 0xBDBC, 0x4987, 0xA0, 0x99, 0x40, 0xDC, 0x8F, 0xD2, 0x55, 0xE7);

    private static bool IsOpenWith(string? command, string? handedTo) =>
        (handedTo is not null && Guid.TryParse(handedTo, out var clsid) && clsid == s_openWithDelegate)
        || (command is not null && ProgramOf(command).Equals("OpenWith.exe", StringComparison.OrdinalIgnoreCase));

    /// <summary>The file name of the program a command line runs: its first argument, quoted or not.</summary>
    private static string ProgramOf(string command)
    {
        var line = command.TrimStart();
        var program = line.StartsWith('"') ? line[1..].Split('"')[0] : line.Split(' ')[0];
        return System.IO.Path.GetFileName(program);
    }

    /// <summary>The string <paramref name="kind"/> of <paramref name="assoc"/>'s default verb; null where it has none.</summary>
    internal static string? Query(string assoc, uint flags, int kind)
    {
        uint length = 0;
        if (Shell32.AssocQueryStringW(flags, kind, assoc, null, null, &length) < 0 || length == 0) return null;
        var chars = new char[length];
        fixed (char* buffer = chars)
        {
            if (Shell32.AssocQueryStringW(flags, kind, assoc, null, buffer, &length) < 0) return null;
            return new string(buffer);
        }
    }

    /// <summary>
    /// Opens <paramref name="url"/> with the app its scheme has (<c>ShellExecuteExW</c>), a browser for <c>https</c>;
    /// a <c>file:</c> URL as <see cref="Open"/> opens its file. False where no app has the scheme (<see cref="HasApp"/>):
    /// the shell would put up its own question (an app to look for in the Store, Open with) otherwise.
    /// </summary>
    public static bool OpenUrl(Uri url)
    {
        if (url.IsFile) return (url.IsUnc || System.IO.Path.IsPathFullyQualified(url.LocalPath)) && Open(url.LocalPath);
        if (!HasApp(url.Scheme, Shell32.ASSOCF_IS_PROTOCOL)) return false;
        fixed (char* address = url.AbsoluteUri)
        {
            var info = new Shell32.SHELLEXECUTEINFOW
            {
                cbSize = (uint)sizeof(Shell32.SHELLEXECUTEINFOW),
                fMask = Shell32.SEE_MASK_FLAG_NO_UI,
                lpFile = address,
                nShow = User32.SW_SHOWNORMAL,
            };
            return Shell32.ShellExecuteExW(&info) != 0;
        }
    }

    /// <summary>
    /// What the shortcut at <paramref name="path"/> points at: the file or folder's path, empty where it points at no
    /// file (an app, a place of the shell); null where it isn't a shortcut or points at nothing.
    /// </summary>
    /// <remarks>
    /// Only what is written in the shortcut is read (<c>IPersistFile::Load</c>, <c>GetPath</c>), never whether it is
    /// there: not <c>IShellLink::Resolve</c>, which looks for the target, on the network if it is there, and searches for
    /// it if it isn't. The path may be anyone's, so it is looked at only as <see cref="WinNamedPlaces.IsLocal"/> says.
    /// </remarks>
    internal static string? ShortcutTarget(string path)
    {
        var clsid = Shell32.CLSID_ShellLink;
        var iid = IShellLinkW.IID;
        IShellLinkW* link = null;
        IPersistFile* file = null;
        if (Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&link) < 0) return null;
        try
        {
            var persistIid = IPersistFile.IID;
            if (((IUnknown*)link)->QueryInterface(&persistIid, (void**)&file) < 0) return null;
            fixed (char* name = path)
            {
                if (file->Load(name, 0) < 0) return null;
            }
            const int Length = 32_768;
            var target = new char[Length];
            fixed (char* chars = target)
            {
                if (link->GetPath(chars, Length, null, 0) == Ole32.NOERROR && chars[0] != '\0') return new string(chars);
            }
            void* idList = null;
            if (link->GetIDList(&idList) < 0 || idList is null) return null;
            Ole32.CoTaskMemFree(idList);
            return "";
        }
        finally
        {
            Com.Release(ref file);
            Com.Release(ref link);
        }
    }

    /// <summary>
    /// Writes the shortcut at <paramref name="path"/> (a <c>.lnk</c>, replaced if there), which opens the program
    /// <paramref name="target"/> in <paramref name="folder"/> with the program's icon, under the app user model id
    /// <paramref name="appId"/>: the taskbar then groups the app's windows with it, and toasts name the app by it.
    /// </summary>
    /// <remarks>Called in a single-threaded apartment.</remarks>
    /// <exception cref="IOException">The shell couldn't write it.</exception>
    internal static void WriteShortcut(string path, string target, string folder, string appId)
    {
        var clsid = Shell32.CLSID_ShellLink;
        var iid = IShellLinkW.IID;
        IShellLinkW* link = null;
        IPropertyStore* properties = null;
        IPersistFile* file = null;
        var hr = Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&link);
        try
        {
            if (hr >= 0)
            {
                fixed (char* program = target, working = folder)
                {
                    hr = link->SetPath(program);
                    if (hr >= 0) hr = link->SetWorkingDirectory(working);
                    if (hr >= 0) hr = link->SetIconLocation(program, 0);
                }
            }
            var storeIid = IPropertyStore.IID;
            if (hr >= 0) hr = ((IUnknown*)link)->QueryInterface(&storeIid, (void**)&properties);
            if (hr >= 0)
            {
                fixed (char* id = appId)
                {
                    var value = new Taskbar.PROPVARIANT { vt = Taskbar.VT_LPWSTR, pwszVal = id };
                    var key = Taskbar.PKEY_AppUserModel_ID;
                    hr = properties->SetValue(&key, &value);
                }
                if (hr >= 0) hr = properties->Commit();
            }
            var persistIid = IPersistFile.IID;
            if (hr >= 0) hr = ((IUnknown*)link)->QueryInterface(&persistIid, (void**)&file);
            if (hr >= 0)
            {
                fixed (char* name = path) hr = file->Save(name, 1);
            }
        }
        finally
        {
            Com.Release(ref file);
            Com.Release(ref properties);
            Com.Release(ref link);
        }
        if (hr < 0) throw new IOException($"The shortcut {path} couldn't be written: {Com.Failure(hr, "IShellLinkW").Message}");
    }

    /// <summary>
    /// Deletes the shortcuts directly in <paramref name="folder"/> that open the program <paramref name="target"/>,
    /// whatever they are named; what can't be deleted stays.
    /// </summary>
    /// <remarks>Called in a single-threaded apartment.</remarks>
    internal static void RemoveShortcuts(string folder, string target)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var path in Directory.GetFiles(folder, "*.lnk"))
        {
            if (!string.Equals(ShortcutTarget(path), target, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"cis: the shortcut {path} wasn't deleted: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Moves the item at <paramref name="path"/> to the Recycle Bin, on a thread of its own (a single-threaded apartment,
    /// as the shell's file operations need); the task completes there with where the item is in the bin now, or null
    /// where the shell doesn't say.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The shell's file operations (<c>IFileOperation</c>), asked to show and ask nothing and to recycle what they delete,
    /// do as Explorer's Delete does. But an item that can't go to the bin (larger than the bin holds, on a drive that has
    /// none, a network share) Explorer would delete for good, after asking; not asked, they'd do it unasked. So the
    /// progress sink is told, before the item is deleted, whether it goes to the bin
    /// (<see cref="Shell32.TSF_DELETE_RECYCLE_IF_POSSIBLE"/>), and stops the operation where it wouldn't: the item stays
    /// where it was, as the contract has it (an <see cref="IOException"/>).
    /// </para>
    /// <para>
    /// Where it is then is the item the sink is told the deletion made: the bin keeps it in the drive's
    /// <c>$Recycle.Bin</c>, under a name of its own (<c>$R</c> and six characters), its name and where it came from in a
    /// file beside it (<c>$I</c>).
    /// </para>
    /// </remarks>
    public static Task<string?> TrashAsync(string path)
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                done.SetResult(Trash(path));
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        })
        { IsBackground = true, Name = "Cis Recycle Bin" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static string? Trash(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException($"There is nothing at \"{path}\" to move to the Recycle Bin.", path);
        IShellItem* item = null;
        IFileOperation* operation = null;
        IUnknown* sinkUnknown = null;
        try
        {
            var itemIid = IShellItem.IID;
            var hr = FileDialogs.SHCreateItemFromParsingName(path, 0, &itemIid, (void**)&item);
            if (hr is FileNotFoundResult or PathNotFoundResult) throw new FileNotFoundException($"There is nothing at \"{path}\" to move to the Recycle Bin.", path);
            if (hr < 0) throw new IOException($"\"{path}\" couldn't be moved to the Recycle Bin: {Com.Failure(hr, "SHCreateItemFromParsingName").Message}", hr);
            var clsid = Shell32.CLSID_FileOperation;
            var iid = IFileOperation.IID;
            Com.ThrowIfFailed(Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&operation), "CoCreateInstance (file operation)");
            Com.ThrowIfFailed(operation->SetOperationFlags(Shell32.FOF_SILENT | Shell32.FOF_NOCONFIRMATION | Shell32.FOF_NOERRORUI | Shell32.FOF_NOCONFIRMMKDIR
                | Shell32.FOF_ALLOWUNDO | Shell32.FOFX_RECYCLEONDELETE | Shell32.FOFX_EARLYFAILURE), "IFileOperation::SetOperationFlags");
            var sink = new RecycleSink();
            sinkUnknown = (IUnknown*)ComObjects.InterfaceOf<IFileOperationProgressSink>(sink);
            uint cookie;
            Com.ThrowIfFailed(operation->Advise(sinkUnknown, &cookie), "IFileOperation::Advise");
            int performed, aborted = 0;
            try
            {
                Com.ThrowIfFailed(operation->DeleteItem(item, null), "IFileOperation::DeleteItem");
                performed = operation->PerformOperations();
                _ = operation->GetAnyOperationsAborted(&aborted);
            }
            finally
            {
                _ = operation->Unadvise(cookie);
            }
            if (sink.WouldDelete)
            {
                throw new IOException($"\"{path}\" can't go to the Recycle Bin (it's larger than the bin holds, or its drive has none), and was left where it is.");
            }
            var failed = performed < 0 ? performed : sink.Result;
            if (failed is FileNotFoundResult or PathNotFoundResult) throw new FileNotFoundException($"There is nothing at \"{path}\" to move to the Recycle Bin.", path);
            if (failed < 0) throw new IOException($"\"{path}\" couldn't be moved to the Recycle Bin: {Com.Failure(failed, "IFileOperation::PerformOperations").Message}", failed);
            if (aborted != 0) throw new IOException($"Moving \"{path}\" to the Recycle Bin was stopped part way.");
            return sink.Where;
        }
        finally
        {
            Com.Release(ref sinkUnknown);
            Com.Release(ref operation);
            Com.Release(ref item);
        }
    }

    /// <summary>
    /// Hears a deletion to the Recycle Bin: stops it before an item that wouldn't go to the bin
    /// (<see cref="WouldDelete"/>), and keeps where the item went (<see cref="Where"/>) and how it went (<see cref="Result"/>).
    /// </summary>
    [GeneratedComClass]
    private sealed partial class RecycleSink : IFileOperationProgressSink
    {
        /// <summary>Whether an item would have been deleted for good, and the operation was stopped before it.</summary>
        public bool WouldDelete { get; private set; }

        /// <summary>How the deletion went (its HRESULT), as the sink was told after it.</summary>
        public int Result { get; private set; }

        /// <summary>The item in the Recycle Bin, as the sink was told; null if it wasn't.</summary>
        public string? Where { get; private set; }

        public int PreDeleteItem(uint flags, IShellItem* item)
        {
            if ((flags & Shell32.TSF_DELETE_RECYCLE_IF_POSSIBLE) != 0) return Ole32.NOERROR;
            WouldDelete = true;
            return Shell32.ERROR_CANCELLED_RESULT;
        }

        public int PostDeleteItem(uint flags, IShellItem* item, int result, IShellItem* created)
        {
            Result = result;
            if (result >= 0 && created is not null) Where = created->FileSystemPath();
            return Ole32.NOERROR;
        }

        public int StartOperations() => Ole32.NOERROR;

        public int FinishOperations(int result) => Ole32.NOERROR;

        public int PreRenameItem(uint flags, IShellItem* item, char* newName) => Ole32.NOERROR;

        public int PostRenameItem(uint flags, IShellItem* item, char* newName, int result, IShellItem* created) => Ole32.NOERROR;

        public int PreMoveItem(uint flags, IShellItem* item, IShellItem* destination, char* newName) => Ole32.NOERROR;

        public int PostMoveItem(uint flags, IShellItem* item, IShellItem* destination, char* newName, int result, IShellItem* created) => Ole32.NOERROR;

        public int PreCopyItem(uint flags, IShellItem* item, IShellItem* destination, char* newName) => Ole32.NOERROR;

        public int PostCopyItem(uint flags, IShellItem* item, IShellItem* destination, char* newName, int result, IShellItem* created) => Ole32.NOERROR;

        public int PreNewItem(uint flags, IShellItem* destination, char* newName) => Ole32.NOERROR;

        public int PostNewItem(uint flags, IShellItem* destination, char* newName, char* template, uint attributes, int result, IShellItem* created) => Ole32.NOERROR;

        public int UpdateProgress(uint total, uint done) => Ole32.NOERROR;

        public int ResetTimer() => Ole32.NOERROR;

        public int PauseTimer() => Ole32.NOERROR;

        public int ResumeTimer() => Ole32.NOERROR;
    }
}
