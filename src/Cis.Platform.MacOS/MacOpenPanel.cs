using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// An <c>NSOpenPanel</c> shown as a sheet on a view's window, for <see cref="IPlatformView.OpenFilesAsync"/>: the
/// window takes no input while it is up, the app's other windows still do, and nothing waits in a nested event loop.
/// </summary>
/// <remarks>
/// <para>
/// AppKit calls the completion handler (a block whose context is this object) once the sheet ended: chosen, cancelled,
/// or ended by <see cref="Abandon"/> when the window closes. The handler reads the chosen files there, while the panel
/// still holds them, and completes the task in work posted to the UI dispatcher, so the app's code after its
/// <c>await</c> never runs inside AppKit's call.
/// </para>
/// <para>
/// The completion handler is an <see cref="EscapingBlock"/>: AppKit holds it as long as it needs it, even past the
/// window closing, and the blocks runtime frees it (and the handle to this object) after AppKit's last release. The
/// panel is released after the handler ran, once AppKit returned from it.
/// </para>
/// </remarks>
internal sealed unsafe class MacOpenPanel
{
    // NSModalResponse
    private const nint ResponseCancel = 0;
    private const nint ResponseOK = 1;

    private readonly MacPlatform _platform;
    private readonly TaskCompletionSource<IReadOnlyList<PickedFile>> _result = new();
    private nint _panel;
    private bool _ended;

    private MacOpenPanel(MacPlatform platform, nint panel)
    {
        _platform = platform;
        _panel = panel;
    }

    /// <summary>The files chosen, or none: completes in work posted to the UI dispatcher.</summary>
    public Task<IReadOnlyList<PickedFile>> Result => _result.Task;

    /// <summary>Whether the sheet is still up: the completion handler hasn't run, nor <see cref="Abandon"/>.</summary>
    public bool IsOpen => !_ended;

    /// <summary>Shows a panel for <paramref name="options"/> as a sheet on <paramref name="window"/>.</summary>
    public static MacOpenPanel Show(MacPlatform platform, nint window, OpenFileOptions options)
    {
        using var pool = AutoreleasePool.Push();
        // First what can throw, so that nothing is left behind when it does.
        var contentTypes = options.FileTypes.Count > 0 ? ContentTypes(options.FileTypes) : 0;
        var panel = ObjCRuntime.objc_retain(Msg.Send(ObjCRuntime.GetClass("NSOpenPanel"), Sel.Get("openPanel")));
        Msg.SendVoid(panel, Sel.Get("setCanChooseFiles:"), true);
        Msg.SendVoid(panel, Sel.Get("setCanChooseDirectories:"), false);
        Msg.SendVoid(panel, Sel.Get("setAllowsMultipleSelection:"), options.AllowMultiple);
        Msg.SendVoid(panel, Sel.Get("setResolvesAliases:"), true);
        // A sheet shows no title: the message, above the files, says what the panel is for.
        if (options.Title.Length > 0) Msg.SendVoid(panel, Sel.Get("setMessage:"), NSString.Create(options.Title));
        if (contentTypes != 0) Msg.SendVoid(panel, Sel.Get("setAllowedContentTypes:"), contentTypes);

        var sheet = new MacOpenPanel(platform, panel);
        var completion = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, void>)&Completed, sheet);
        try
        {
            // AppKit copies the handler to keep it.
            Msg.SendVoid(panel, Sel.Get("beginSheetModalForWindow:completionHandler:"), window, completion);
        }
        finally
        {
            EscapingBlock.Release(completion);
        }
        return sheet;
    }

    /// <summary>
    /// An <c>NSArray</c> of the uniform types for <paramref name="types"/>' extensions, all at once: the panel has no
    /// list to choose one kind from. An extension the system knows nothing of still gets a type (a dynamic one) that
    /// matches files with it.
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
    /// The window is closing with the sheet up: ends the sheet as cancelled and completes the task with no files now,
    /// whether or not AppKit calls the completion handler for it.
    /// </summary>
    public void Abandon(nint window)
    {
        if (_ended) return;
        Msg.SendVoid(window, Sel.Get("endSheet:returnCode:"), _panel, ResponseCancel);
        End([]);
    }

    private void End(IReadOnlyList<PickedFile> files)
    {
        if (_ended) return;
        _ended = true;
        // Posted, so the code awaiting it runs as UI work of its own, not inside AppKit's call. Once the application
        // failed, nothing of it runs anymore: the dispatcher drops the post.
        if (!_platform.Failed) _platform.Dispatcher.Post(() => _result.TrySetResult(files));
    }

    /// <summary>The sheet ended: <paramref name="response"/> says whether files were chosen.</summary>
    private void OnCompleted(nint response)
    {
        if (_panel == 0) return;
        try
        {
            if (!_ended) End(response == ResponseOK ? ReadChosen() : []);
        }
        finally
        {
            // AppKit still uses the panel until this returns.
            _platform.ReleaseLater(_panel);
            _panel = 0;
        }
    }

    private List<PickedFile> ReadChosen()
    {
        using var pool = AutoreleasePool.Push();
        return FilesAt(Msg.Send(_panel, Sel.Get("URLs")));
    }

    /// <summary>The files at <paramref name="urls"/>, an <c>NSArray</c> of <c>NSURL</c>s (or nil): each file URL's path.</summary>
    internal static List<PickedFile> FilesAt(nint urls)
    {
        var count = urls == 0 ? 0 : Msg.Send(urls, Sel.Get("count"));
        var files = new List<PickedFile>((int)count);
        for (nint i = 0; i < count; i++)
        {
            var url = Msg.Send(urls, Sel.Get("objectAtIndex:"), i);
            // An open panel only hands out file URLs; their path is the file's full path, its escapes decoded.
            if (!Msg.SendBool(url, Sel.Get("isFileURL"))) continue;
            var path = NSString.ToManaged(Msg.Send(url, Sel.Get("path")));
            if (path.Length > 0) files.Add(new PickedFile(path));
        }
        return files;
    }

    [UnmanagedCallersOnly]
    private static void Completed(nint block, nint response)
    {
        try
        {
            ((MacOpenPanel)EscapingBlock.GetTarget(block)).OnCompleted(response);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}
