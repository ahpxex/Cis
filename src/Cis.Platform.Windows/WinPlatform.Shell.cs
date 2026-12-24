namespace Cis.Platform.Windows;

public sealed partial class WinPlatform
{
    /// <inheritdoc/>
    /// <remarks>Explorer, in a window of its own on the item's folder, the item selected (<see cref="WinShell.Reveal"/>).</remarks>
    public bool RevealFile(string path)
    {
        CheckFullPath(path);
        Dispatcher.VerifyAccess();
        if (!File.Exists(path) && !Directory.Exists(path)) return false;
        return WinShell.Reveal(path);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The type's default verb, as a double-click in Explorer runs it (<see cref="WinShell.Open"/>), asked first whether
    /// the type has one: for a file of a type no app has, the shell would open the Open with dialog itself.
    /// </remarks>
    public bool OpenFile(string path)
    {
        CheckFullPath(path);
        Dispatcher.VerifyAccess();
        return WinShell.Open(path);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The shell's file operations on a thread of their own, as Explorer's Delete moves an item to the Recycle Bin; one that
    /// can't go there (larger than the bin holds, on a drive with none) stays where it is, not deleted for good as Explorer
    /// would after asking (<see cref="WinShell.TrashAsync"/>).
    /// </remarks>
    public Task<string?> MoveToTrashAsync(string path)
    {
        CheckFullPath(path);
        Dispatcher.VerifyAccess();
        return Dispatcher.Complete(WinShell.TrashAsync(path));
    }

    private WinShellWorker? _shellWorker;
    private WinFileImages? _fileImages;
    private WinDefaultApps? _defaultApps;
    private WinPrinters? _printers;

    private WinShellWorker ShellWorker() => _shellWorker ??= new WinShellWorker();

    /// <summary>Lets the shell's thread end, as the run does.</summary>
    private void EndShellWorker()
    {
        _shellWorker?.Dispose();
        _shellWorker = null;
    }

    private WinFileImages ShellImages => _fileImages ??= new WinFileImages(Dispatcher, ShellWorker);

    /// <inheritdoc/>
    /// <remarks>The shell's (<see cref="WinFileImages"/>).</remarks>
    public IFileImages FileImages => ShellImages;

    /// <inheritdoc/>
    /// <remarks>By the shell's associations; the user changes them in Settings (<see cref="WinDefaultApps"/>).</remarks>
    public IDefaultApps DefaultApps => _defaultApps ??= new WinDefaultApps(Dispatcher, ShellWorker, ShellImages, Identity.Name,
        WinSystemRun.ThisExecutable(), WinSystemRun.RegisteringExecutable() is not null, static target => target.IsScheme
            ? DeclaredUrlSchemes.Contains(target.Name)
            : WinDocumentTypes.Declared(AppContext.GetData, Identity.Name).Any(type => type.Extensions.Contains(target.Name)));

    /// <inheritdoc/>
    /// <remarks>The print spooler's (<see cref="WinPrinters"/>).</remarks>
    public IPrinters? Printers => _printers ??= new WinPrinters(Dispatcher);

    private static void CheckFullPath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" is not a full path.", nameof(path));
    }
}
