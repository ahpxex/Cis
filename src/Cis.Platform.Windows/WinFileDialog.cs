using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.FileDialogs;

namespace Cis.Platform.Windows;

/// <summary>
/// The system's file dialogs (the shell's Common Item Dialog), shown on a <see cref="WinDialog"/>'s thread: files to
/// open, where to save one, a folder. Each is a file system path: virtual items (a phone's, a library's) are offered
/// only where they are files (<c>FOS_FORCEFILESYSTEM</c>).
/// </summary>
/// <remarks>
/// <para>
/// The kinds of file are offered one at a time, as Windows does, each named with its patterns ("EPUB book (*.epub)");
/// the open dialog offers all of them together first, so any of them can be chosen without picking a kind. The save
/// dialog gives a name without an extension the first kind's.
/// </para>
/// <para>
/// None changes the process's current directory (<c>FOS_NOCHANGEDIR</c>), and Windows remembers where each was last by
/// the app, as it does for every app, unless a start folder is given.
/// </para>
/// </remarks>
internal static unsafe partial class WinFileDialog
{
    /// <summary>The files the user chose to open; none when they cancelled.</summary>
    public static IReadOnlyList<PickedFile> Open(WinDialog dialog, OpenFileOptions options)
    {
        var flags = FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_FILEMUSTEXIST | FOS_NOCHANGEDIR | (options.AllowMultiple ? FOS_ALLOWMULTISELECT : 0);
        using var picker = new Picker(CLSID_FileOpenDialog, IFileDialog.IID_IFileOpenDialog);
        picker.Prepare(flags, options.Title, options.StartFolder, options.FileTypes, allTogether: true);
        if (!picker.Show(dialog)) return [];
        IShellItemArray* items = null;
        Com.ThrowIfFailed(picker.Dialog->GetResults(&items), "IFileOpenDialog::GetResults");
        try
        {
            uint count;
            Com.ThrowIfFailed(items->GetCount(&count), "IShellItemArray::GetCount");
            var files = new List<PickedFile>((int)count);
            for (var i = 0u; i < count; i++)
            {
                IShellItem* item = null;
                Com.ThrowIfFailed(items->GetItemAt(i, &item), "IShellItemArray::GetItemAt");
                try
                {
                    if (item->FileSystemPath() is { } path) files.Add(new PickedFile(path));
                }
                finally
                {
                    Com.Release(ref item);
                }
            }
            return files;
        }
        finally
        {
            Com.Release(ref items);
        }
    }

    /// <summary>Where the user chose to save; null when they cancelled.</summary>
    public static SaveDestination? Save(WinDialog dialog, SaveFileOptions options)
    {
        using var picker = new Picker(CLSID_FileSaveDialog, IFileDialog.IID_IFileSaveDialog);
        picker.Prepare(FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_OVERWRITEPROMPT | FOS_NOCHANGEDIR, options.Title, options.StartFolder, options.FileTypes, allTogether: false);
        if (options.SuggestedName.Length > 0)
        {
            fixed (char* name = options.SuggestedName) Com.ThrowIfFailed(picker.Dialog->SetFileName(name), "IFileDialog::SetFileName");
        }
        if (options.FileTypes is [{ Extensions: [var extension, ..] }, ..])
        {
            fixed (char* chars = extension) Com.ThrowIfFailed(picker.Dialog->SetDefaultExtension(chars), "IFileDialog::SetDefaultExtension");
        }
        return picker.Show(dialog) && picker.Result() is { } path ? new SaveDestination(path) : null;
    }

    /// <summary>The folder the user chose; null when they cancelled.</summary>
    public static PickedFolder? Folder(WinDialog dialog, OpenFolderOptions options)
    {
        using var picker = new Picker(CLSID_FileOpenDialog, IFileDialog.IID_IFileOpenDialog);
        picker.Prepare(FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | FOS_NOCHANGEDIR, options.Title, options.StartFolder, [], allTogether: false);
        return picker.Show(dialog) && picker.Result() is { } path ? new PickedFolder(path) : null;
    }

    /// <summary>
    /// The names and patterns of the kinds of file offered, in order: each kind ("EPUB book (*.epub)"), after all of them
    /// together when <paramref name="allTogether"/> and there are several.
    /// </summary>
    internal static List<(string Name, string Patterns)> Filters(IReadOnlyList<FileType> types, bool allTogether)
    {
        var filters = new List<(string, string)>(types.Count + 1);
        if (allTogether && types.Count > 1)
        {
            var all = string.Join(';', types.SelectMany(t => t.Extensions).Select(e => "*." + e).Distinct(StringComparer.OrdinalIgnoreCase));
            filters.Add(($"{string.Join(", ", types.Select(t => t.Name))} ({all})", all));
        }
        foreach (var type in types)
        {
            var patterns = string.Join(';', type.Extensions.Select(e => "*." + e));
            filters.Add(($"{type.Name} ({patterns})", patterns));
        }
        return filters;
    }

    /// <summary>A file dialog being shown, and the strings its kinds of file point at, freed with it.</summary>
    private sealed class Picker : IDisposable
    {
        private readonly List<nint> _strings = [];
        private IFileDialog* _dialog;

        public Picker(Guid clsid, Guid iid)
        {
            IFileDialog* dialog;
            Com.ThrowIfFailed(Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&dialog), "CoCreateInstance (file dialog)");
            _dialog = dialog;
        }

        public IFileDialog* Dialog => _dialog;

        public void Prepare(uint flags, string title, string? startFolder, IReadOnlyList<FileType> types, bool allTogether)
        {
            uint options;
            Com.ThrowIfFailed(_dialog->GetOptions(&options), "IFileDialog::GetOptions");
            Com.ThrowIfFailed(_dialog->SetOptions(options | flags), "IFileDialog::SetOptions");
            if (title.Length > 0)
            {
                fixed (char* chars = title) Com.ThrowIfFailed(_dialog->SetTitle(chars), "IFileDialog::SetTitle");
            }
            if (startFolder is not null) StartIn(startFolder);
            var filters = Filters(types, allTogether);
            if (filters.Count == 0) return;
            var specs = stackalloc COMDLG_FILTERSPEC[filters.Count];
            for (var i = 0; i < filters.Count; i++)
            {
                specs[i] = new COMDLG_FILTERSPEC { pszName = String(filters[i].Name), pszSpec = String(filters[i].Patterns) };
            }
            Com.ThrowIfFailed(_dialog->SetFileTypes((uint)filters.Count, specs), "IFileDialog::SetFileTypes");
            Com.ThrowIfFailed(_dialog->SetFileTypeIndex(1), "IFileDialog::SetFileTypeIndex");
        }

        /// <summary>Starts the dialog in <paramref name="path"/>; one that isn't there (or can't be an item) leaves the system's choice.</summary>
        private void StartIn(string path)
        {
            var iid = IShellItem.IID;
            IShellItem* folder = null;
            if (SHCreateItemFromParsingName(path, 0, &iid, (void**)&folder) < 0) return;
            try
            {
                _ = _dialog->SetFolder(folder);
            }
            finally
            {
                Com.Release(ref folder);
            }
        }

        /// <summary>Shows the dialog owned by the dialog's owner; whether the user chose (false when they cancelled, or it was given up as it opened).</summary>
        public bool Show(WinDialog dialog)
        {
            var sink = ComObjects.InterfaceOf<IFileDialogEvents>(new Events(dialog));
            uint cookie = 0;
            try
            {
                Com.ThrowIfFailed(_dialog->Advise(sink, &cookie), "IFileDialog::Advise");
                var hr = _dialog->Show(dialog.Owner);
                if (hr == ERROR_CANCELLED_RESULT) return false;
                Com.ThrowIfFailed(hr, "IFileDialog::Show");
                return !dialog.Abandoned;
            }
            finally
            {
                if (cookie != 0) _ = _dialog->Unadvise(cookie);
                var held = (IUnknown*)sink;
                Com.Release(ref held);
            }
        }

        /// <summary>The path chosen (the save dialog's, or the folder).</summary>
        public string? Result()
        {
            IShellItem* item = null;
            Com.ThrowIfFailed(_dialog->GetResult(&item), "IFileDialog::GetResult");
            try
            {
                return item->FileSystemPath();
            }
            finally
            {
                Com.Release(ref item);
            }
        }

        private char* String(string text)
        {
            var chars = Marshal.StringToHGlobalUni(text);
            _strings.Add(chars);
            return (char*)chars;
        }

        public void Dispose()
        {
            Com.Release(ref _dialog);
            foreach (var chars in _strings) Marshal.FreeHGlobal(chars);
            _strings.Clear();
        }
    }

    /// <summary>
    /// The dialog's events: as it shows its first folder (opening, its window made), it tells its window
    /// (<see cref="WinDialog.Appeared"/>), and closes itself if it was given up meanwhile.
    /// </summary>
    [GeneratedComClass]
    private sealed partial class Events(WinDialog dialog) : IFileDialogEvents
    {
        private bool _appeared;

        public int OnFileOk(IFileDialog* picker) => Ole32.NOERROR;

        public int OnFolderChanging(IFileDialog* picker, IShellItem* folder) => Ole32.NOERROR;

        public int OnFolderChange(IFileDialog* picker)
        {
            if (!_appeared && WindowOf(picker) is not 0 and var window)
            {
                _appeared = true;
                dialog.Appeared(window);
            }
            if (dialog.Abandoned) _ = picker->Close(ERROR_CANCELLED_RESULT);
            return Ole32.NOERROR;
        }

        /// <summary>The window the dialog is shown in (<c>IOleWindow</c>); 0 before it has one.</summary>
        private static nint WindowOf(IFileDialog* picker)
        {
            var iid = IOleWindow.IID;
            IOleWindow* shown = null;
            if (((IUnknown*)picker)->QueryInterface(&iid, (void**)&shown) < 0) return 0;
            try
            {
                nint window = 0;
                return shown->GetWindow(&window) >= 0 ? window : 0;
            }
            finally
            {
                Com.Release(ref shown);
            }
        }

        public int OnSelectionChange(IFileDialog* picker) => Ole32.NOERROR;

        // The system's own answer: it asks the user.
        public int OnShareViolation(IFileDialog* picker, IShellItem* item, int* response) => Ole32.E_NOTIMPL;

        public int OnTypeChange(IFileDialog* picker) => Ole32.NOERROR;

        public int OnOverwrite(IFileDialog* picker, IShellItem* item, int* response) => Ole32.E_NOTIMPL;
    }
}
