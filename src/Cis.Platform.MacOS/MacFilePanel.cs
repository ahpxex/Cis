using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// An <c>NSOpenPanel</c> or <c>NSSavePanel</c> shown as a sheet on a view's window, for the view's file dialogs
/// (<see cref="IPlatformView.OpenFilesAsync"/>, <see cref="IPlatformView.OpenFoldersAsync"/>,
/// <see cref="IPlatformView.SaveFileAsync"/>): the window takes no input while it is up, the app's other windows still
/// do, and nothing waits in a nested event loop.
/// </summary>
/// <remarks>
/// <para>
/// AppKit calls the completion handler (a block whose context is this object) once the sheet ended: chosen, cancelled,
/// or ended by <see cref="Abandon"/> when the window closes. The handler reads the answer there, while the panel still
/// holds it, and completes the task in work posted to the UI dispatcher, so the app's code after its <c>await</c> never
/// runs inside AppKit's call.
/// </para>
/// <para>
/// The completion handler is an <see cref="EscapingBlock"/>: AppKit holds it as long as it needs it, even past the
/// window closing, and the blocks runtime frees it (and the handle to this object) after AppKit's last release. The
/// panel is released after the handler ran, once AppKit returned from it.
/// </para>
/// </remarks>
internal abstract unsafe class MacFilePanel
{
    // NSModalResponse
    private const nint ResponseCancel = 0;
    private const nint ResponseOK = 1;

    private nint _panel;
    private bool _ended;

    private protected MacFilePanel(MacPlatform platform, nint panel)
    {
        Platform = platform;
        _panel = panel;
    }

    private protected MacPlatform Platform { get; }

    /// <summary>Whether the sheet is still up: the completion handler hasn't run, nor <see cref="Abandon"/>.</summary>
    public bool IsOpen => !_ended;

    /// <summary>An open panel for files, as <paramref name="options"/> say, shown as a sheet on <paramref name="window"/>.</summary>
    public static MacFilePanel<IReadOnlyList<PickedFile>> ShowOpen(MacPlatform platform, nint window, OpenFileOptions options)
    {
        using var pool = AutoreleasePool.Push();
        // First what can throw, so that nothing is left behind when it does.
        var contentTypes = options.FileTypes.Count > 0 ? ContentTypes(options.FileTypes) : 0;
        var start = FolderUrl(options.StartFolder);
        var panel = ObjCRuntime.objc_retain(Msg.Send(ObjCRuntime.GetClass("NSOpenPanel"), Sel.Get("openPanel")));
        Msg.SendVoid(panel, Sel.Get("setCanChooseFiles:"), true);
        Msg.SendVoid(panel, Sel.Get("setCanChooseDirectories:"), false);
        Msg.SendVoid(panel, Sel.Get("setAllowsMultipleSelection:"), options.AllowMultiple);
        Msg.SendVoid(panel, Sel.Get("setResolvesAliases:"), true);
        Prepare(panel, options, start);
        if (contentTypes != 0) Msg.SendVoid(panel, Sel.Get("setAllowedContentTypes:"), contentTypes);
        return Begin(new MacFilePanel<IReadOnlyList<PickedFile>>(platform, panel, [], p => PathsAt(Msg.Send(p, Sel.Get("URLs"))).ConvertAll(path => new PickedFile(path))), window);
    }

    /// <summary>An open panel for a folder (or several), in which the user may make one, shown as a sheet on <paramref name="window"/>.</summary>
    public static MacFilePanel<IReadOnlyList<PickedFolder>> ShowFolders(MacPlatform platform, nint window, OpenFolderOptions options)
    {
        using var pool = AutoreleasePool.Push();
        var start = FolderUrl(options.StartFolder);
        var panel = ObjCRuntime.objc_retain(Msg.Send(ObjCRuntime.GetClass("NSOpenPanel"), Sel.Get("openPanel")));
        Msg.SendVoid(panel, Sel.Get("setCanChooseFiles:"), false);
        Msg.SendVoid(panel, Sel.Get("setCanChooseDirectories:"), true);
        Msg.SendVoid(panel, Sel.Get("setCanCreateDirectories:"), true);
        Msg.SendVoid(panel, Sel.Get("setAllowsMultipleSelection:"), options.AllowMultiple);
        Msg.SendVoid(panel, Sel.Get("setResolvesAliases:"), true);
        Prepare(panel, options, start);
        return Begin(new MacFilePanel<IReadOnlyList<PickedFolder>>(platform, panel, [], p => PathsAt(Msg.Send(p, Sel.Get("URLs"))).ConvertAll(path => new PickedFolder(path))), window);
    }

    /// <summary>
    /// A save panel as <paramref name="options"/> say, shown as a sheet on <paramref name="window"/>: it asks before a
    /// file already there is chosen, and gives the name the first kind's extension when it has none of theirs.
    /// </summary>
    public static MacFilePanel<SaveDestination?> ShowSave(MacPlatform platform, nint window, SaveFileOptions options)
    {
        using var pool = AutoreleasePool.Push();
        var contentTypes = options.FileTypes.Count > 0 ? ContentTypes(options.FileTypes) : 0;
        var start = FolderUrl(options.StartFolder);
        var panel = ObjCRuntime.objc_retain(Msg.Send(ObjCRuntime.GetClass("NSSavePanel"), Sel.Get("savePanel")));
        Msg.SendVoid(panel, Sel.Get("setCanCreateDirectories:"), true);
        Prepare(panel, options, start);
        if (contentTypes != 0) Msg.SendVoid(panel, Sel.Get("setAllowedContentTypes:"), contentTypes);
        if (options.SuggestedName.Length > 0) Msg.SendVoid(panel, Sel.Get("setNameFieldStringValue:"), NSString.Create(options.SuggestedName));
        return Begin(new MacFilePanel<SaveDestination?>(platform, panel, null, p => PathOf(Msg.Send(p, Sel.Get("URL"))) is { } path ? new SaveDestination(path) : null), window);
    }

    /// <summary>
    /// What every panel is told, before it shows: its service takes what is set later only when it pleases.
    /// </summary>
    /// <param name="folderUrl">The folder it starts in (<see cref="FolderUrl"/>), or 0.</param>
    private static void Prepare(nint panel, FileDialogOptions options, nint folderUrl)
    {
        // A sheet shows no title: the message, above the files, says what the panel is for.
        var message = options.Message.Length > 0 ? options.Message : options.Title;
        if (message.Length > 0) Msg.SendVoid(panel, Sel.Get("setMessage:"), NSString.Create(message));
        if (options.AcceptLabel.Length > 0) Msg.SendVoid(panel, Sel.Get("setPrompt:"), NSString.Create(options.AcceptLabel));
        if (options.ShowsHiddenFiles) Msg.SendVoid(panel, Sel.Get("setShowsHiddenFiles:"), true);
        if (folderUrl != 0) Msg.SendVoid(panel, Sel.Get("setDirectoryURL:"), folderUrl);
    }

    /// <summary>A file URL of <paramref name="folder"/> (autoreleased), or 0 for none.</summary>
    /// <exception cref="ArgumentException">The folder isn't a full path.</exception>
    private static nint FolderUrl(string? folder)
    {
        if (folder is null) return 0;
        if (!Path.IsPathFullyQualified(folder)) throw new ArgumentException($"The folder to start in, \"{folder}\", isn't a full path.");
        return Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("fileURLWithPath:"), NSString.Create(folder));
    }

    private static T Begin<T>(T sheet, nint window) where T : MacFilePanel
    {
        var completion = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, void>)&Completed, sheet);
        try
        {
            // AppKit copies the handler to keep it.
            Msg.SendVoid(sheet._panel, Sel.Get("beginSheetModalForWindow:completionHandler:"), window, completion);
        }
        finally
        {
            EscapingBlock.Release(completion);
        }
        return sheet;
    }

    /// <summary>
    /// An <c>NSArray</c> of the uniform types for <paramref name="types"/>' extensions, in order, all at once: the panel
    /// has no list to choose one kind from. An extension the system knows nothing of still gets a type (a dynamic one)
    /// that matches files with it.
    /// </summary>
    private static nint ContentTypes(IReadOnlyList<FileType> types)
    {
        var array = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        Frameworks.EnsureUniformTypeIdentifiersLoaded();
        var utType = ObjCRuntime.GetClass("UTType");
        foreach (var type in types)
        {
            foreach (var extension in type.Extensions)
            {
                var uniformType = Msg.Send(utType, Sel.Get("typeWithFilenameExtension:"), NSString.Create(extension));
                if (uniformType != 0) Msg.SendVoid(array, Sel.Get("addObject:"), uniformType);
            }
        }
        // Not one type came back: the panel would then offer any file, which is not what was asked.
        if (Msg.Send(array, Sel.Get("count")) == 0)
            throw new ArgumentException($"The system has no type for the extensions given: {string.Join(", ", types.SelectMany(t => t.Extensions))}.");
        return array;
    }

    /// <summary>
    /// The window is closing with the sheet up: ends the sheet as cancelled and completes the task with nothing now,
    /// whether or not AppKit calls the completion handler for it.
    /// </summary>
    public void Abandon(nint window)
    {
        if (_ended) return;
        Msg.SendVoid(window, Sel.Get("endSheet:returnCode:"), _panel, ResponseCancel);
        End(chosen: false);
    }

    private void End(bool chosen)
    {
        if (_ended) return;
        _ended = true;
        using var pool = AutoreleasePool.Push();
        Complete(_panel, chosen);
    }

    /// <summary>
    /// Completes the task, in work posted to the UI dispatcher, with what <paramref name="panel"/> holds when the user
    /// <paramref name="chosen"/>, else with nothing.
    /// </summary>
    private protected abstract void Complete(nint panel, bool chosen);

    /// <summary>The sheet ended: <paramref name="response"/> says whether something was chosen.</summary>
    private void OnCompleted(nint response)
    {
        if (_panel == 0) return;
        try
        {
            End(response == ResponseOK);
        }
        finally
        {
            // AppKit still uses the panel until this returns.
            Platform.ReleaseLater(_panel);
            _panel = 0;
        }
    }

    /// <summary>The paths of <paramref name="urls"/>, an <c>NSArray</c> of <c>NSURL</c>s (or nil): each file URL's.</summary>
    internal static List<string> PathsAt(nint urls)
    {
        var count = urls == 0 ? 0 : Msg.Send(urls, Sel.Get("count"));
        var paths = new List<string>((int)count);
        for (nint i = 0; i < count; i++)
        {
            if (PathOf(Msg.Send(urls, Sel.Get("objectAtIndex:"), i)) is { } path) paths.Add(path);
        }
        return paths;
    }

    /// <summary>The path of <paramref name="url"/>, a file <c>NSURL</c> (its escapes decoded); null for nil or another URL.</summary>
    internal static string? PathOf(nint url)
    {
        // A file URL's path is the full path.
        if (url == 0 || !Msg.SendBool(url, Sel.Get("isFileURL"))) return null;
        var path = NSString.ToManaged(Msg.Send(url, Sel.Get("path")));
        return path.Length > 0 ? path : null;
    }

    [UnmanagedCallersOnly]
    private static void Completed(nint block, nint response)
    {
        try
        {
            ((MacFilePanel)EscapingBlock.GetTarget(block)).OnCompleted(response);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}

/// <summary>A file dialog whose answer is a <typeparamref name="T"/>, and <c>nothing</c> when cancelled.</summary>
internal sealed class MacFilePanel<T> : MacFilePanel
{
    private readonly TaskCompletionSource<T> _result = new();
    private readonly T _nothing;
    private readonly Func<nint, T> _read;

    /// <param name="read">Reads the answer from the panel, once the user chose.</param>
    internal MacFilePanel(MacPlatform platform, nint panel, T nothing, Func<nint, T> read)
        : base(platform, panel)
    {
        _nothing = nothing;
        _read = read;
    }

    /// <summary>The answer, or nothing: completes in work posted to the UI dispatcher.</summary>
    public Task<T> Result => _result.Task;

    private protected override void Complete(nint panel, bool chosen)
    {
        var value = chosen ? _read(panel) : _nothing;
        // Posted, so the code awaiting it runs as UI work of its own, not inside AppKit's call. Once the application
        // failed, nothing of it runs anymore: the dispatcher drops the post.
        if (!Platform.Failed) Platform.Dispatcher.Post(() => _result.TrySetResult(value));
    }
}
