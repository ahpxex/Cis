using System.Diagnostics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>
    /// The open-file dialog as a sheet on a window of its own: what it offers, a second one while it is up, cancelling
    /// it, and the window closing under it. Choosing files can't be done for the user: an open panel has no API that
    /// selects a file and confirms, so reading the chosen files is left to people (the headless tests cover what the
    /// app does with them).
    /// </summary>
    private async Task OpenPanel()
    {
        Step("open panel");
        var handler = new RecordingApp(_ => { });
        var window = (MacView)_platform!.CreateView(new ViewOptions { Title = "Cis window tests (open panel)", Size = new Size(240, 160) }, handler);
        try
        {
            // In the screen's top left corner: the sheet is larger than the window, and over the script's own window
            // (in the middle) it would hide it, which stops the frames the script waits for.
            var screen = Msg.SendRect(Msg.Send(window.Window, Sel.Get("screen")), Sel.Get("visibleFrame"));
            Msg.SendVoid(window.Window, Sel.Get("setFrameTopLeftPoint:"), new CGPoint(screen.X, screen.Y + screen.Height));
            await Frames(2);
            // AppKit makes windows key only in the active application: one started from a terminal isn't.
            var key = Msg.SendBool(window.Window, Sel.Get("isKeyWindow"));
            handler.Calls.Clear();

            var options = new OpenFileOptions
            {
                Title = "Choose books",
                AllowMultiple = true,
                FileTypes = [new FileType("EPUB book", ["epub"]), new FileType("Text", ["txt"])],
            };
            var chosen = window.OpenFilesAsync(options);
            var panel = Msg.Send(window.Window, Sel.Get("attachedSheet"));
            Check(panel != 0 && Msg.SendBool(panel, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSOpenPanel")),
                $"the dialog is an open panel attached to the window as a sheet: {Describe(panel)}");
            if (panel == 0) return;
            Check(Msg.SendBool(panel, Sel.Get("allowsMultipleSelection")) && Msg.SendBool(panel, Sel.Get("canChooseFiles")) &&
                !Msg.SendBool(panel, Sel.Get("canChooseDirectories")), "the panel chooses files, several at once as asked, and no folders");
            Check(NSString.ToManaged(Msg.Send(panel, Sel.Get("message"))) == "Choose books", "the panel shows what it asks for");
            var types = ContentTypeIdentifiers(panel);
            Check(types is ["org.idpf.epub-container", "public.plain-text"], $"the panel offers EPUB books and text files, by their uniform types: {string.Join(", ", types)}");

            var refused = false;
            try
            {
                _ = window.OpenFilesAsync(new OpenFileOptions());
            }
            catch (InvalidOperationException)
            {
                refused = true;
            }
            Check(refused, "a second dialog while one is up is refused");
            await Frames(2);

            // The user cancels: the task completes with nothing, in posted work on the UI thread, not inside AppKit's call.
            Msg.SendVoid(panel, Sel.Get("cancel:"), 0);
            Check(Msg.Send(window.Window, Sel.Get("attachedSheet")) == 0, "cancelling takes the sheet off the window");
            Check(!chosen.IsCompleted, "cancelling doesn't complete the task inside AppKit's call");
            var files = await Within(chosen, "the cancelled dialog's task");
            Check(files is { Count: 0 }, $"a cancelled dialog chose nothing: {(files is null ? "it never completed" : string.Join(", ", files))}");
            Check(Native.pthread_main_np() != 0 && !new StackTrace().ToString().Contains("MacFilePanel.Completed", StringComparison.Ordinal),
                "the code after the await runs on the main thread, outside the panel's completion handler");
            await Frames(2);
            if (!key)
            {
                NotChecked("the view losing focus to the sheet and getting it back: the application was not active, so its windows were never key");
            }
            else if (!Msg.SendBool(App, Sel.Get("isActive")))
            {
                // The user went to another application while the sheet was up: no window of this one is key until they
                // come back, so the window's getting the keyboard back can't be seen.
                NotChecked($"the view getting focus back from the sheet: the application stopped being active while it was up: {handler.Describe()}");
            }
            else
            {
                // The sheet had the keyboard while it was up, and gave it back to the window. Only the focus is looked at:
                // the real pointer, wherever the user left it, may enter or leave the view as the sheet comes and goes.
                Check(handler.Calls.Where(c => c is "unfocused" or "focused").SequenceEqual(["unfocused", "focused"]),
                    $"the view lost focus to the sheet and got it back: {handler.Describe()}");
            }

            await SavePanel(window);
            await FolderPanel(window);

            // A second dialog once the first closed is fine; the window closes with it up: the sheet goes with the
            // window and the task completes with nothing.
            var abandoned = window.OpenFilesAsync(new OpenFileOptions { Title = "Closing" });
            Check(Msg.Send(window.Window, Sel.Get("attachedSheet")) != 0, "a dialog opens again once the first one closed");
            await Frames(2);
            window.Dispose();
            files = await Within(abandoned, "the dialog of a closed window's task");
            Check(files is { Count: 0 }, $"the dialog of a window that closed chose nothing: {(files is null ? "it never completed" : string.Join(", ", files))}");
            // AppKit ends the sheet as it pleases: its completion handler, and the blocks runtime freeing it, come
            // whenever they do, which a crash here would show.
            await Frames(3);
        }
        finally
        {
            window.Dispose();
        }
    }

    /// <summary>
    /// The save dialog: what it offers, and the name suggested confirmed in the folder of the script's own it starts in (a save panel, unlike an open
    /// panel, can be confirmed for the user: its sheet ended as confirmed), read back once the sheet ended;
    /// then cancelled, which saves nowhere.
    /// </summary>
    private async Task SavePanel(MacView window)
    {
        var folder = Directory.CreateTempSubdirectory("cis-save-panel-").FullName;
        try
        {
            var options = new SaveFileOptions { Title = "Export reminders", SuggestedName = "Reminders", StartFolder = folder, FileTypes = [new FileType("JSON", ["json"])] };
            var saved = window.SaveFileAsync(options);
            var panel = Msg.Send(window.Window, Sel.Get("attachedSheet"));
            Check(panel != 0 && Msg.SendBool(panel, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSSavePanel")) &&
                !Msg.SendBool(panel, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSOpenPanel")),
                $"the save dialog is a save panel attached to the window as a sheet: {Describe(panel)}");
            if (panel == 0) return;
            Check(NSString.ToManaged(Msg.Send(panel, Sel.Get("message"))) == "Export reminders", "the save panel shows what it asks for");
            Check(NSString.ToManaged(Msg.Send(panel, Sel.Get("nameFieldStringValue"))) == "Reminders", "the save panel starts with the name suggested");
            Check(Msg.SendBool(panel, Sel.Get("canCreateDirectories")), "the save panel lets the user make a folder");
            var types = ContentTypeIdentifiers(panel);
            Check(types is ["public.json"], $"the save panel saves as JSON, by its uniform type: {string.Join(", ", types)}");
            await Frames(2);

            // The panel's service, in another process, shows the folder it starts in a while after the panel opens, as
            // for the folder panel: confirmed before, it saves where the service last was (~/Documents was seen), which
            // says nothing about this code. So it is confirmed once the panel shows the folder.
            var waiting = Stopwatch.GetTimestamp();
            while (!StartsIn(panel, folder) && Stopwatch.GetElapsedTime(waiting) < TimeSpan.FromSeconds(10)) await Frames(1);
            if (!StartsIn(panel, folder))
            {
                NotChecked($"the save panel's destination: it didn't show the folder it starts in after 10 s, showing {DirectoryOf(panel) ?? "nothing"}");
                Msg.SendVoid(panel, Sel.Get("cancel:"), 0);
                _ = await Completes(saved, "the cancelled save dialog's task");
            }
            else
            {
                // The panel's OK button has no API (ok: is not implemented: the panel runs in a service of the system's);
                // ending its sheet as confirmed is what pressing it does.
                Msg.SendVoid(window.Window, Sel.Get("endSheet:returnCode:"), panel, 1);
                var destination = await Completes(saved, "the confirmed save dialog's task") ? saved.Result : null;
                // The panel gives the name the type's extension; the folder may be named through /private.
                Check(destination is { Name: "Reminders.json", Path: { } path } && File.Exists(path) == false &&
                    System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path)) == System.IO.Path.GetFileName(folder),
                    $"the confirmed save dialog gives the name with JSON's extension in the folder chosen, writing nothing: {destination?.Path ?? "nothing"}");
            }
            Check(Msg.Send(window.Window, Sel.Get("attachedSheet")) == 0, "confirming takes the save panel off the window");
            await Frames(2);

            saved = window.SaveFileAsync(new SaveFileOptions());
            panel = Msg.Send(window.Window, Sel.Get("attachedSheet"));
            Msg.SendVoid(panel, Sel.Get("cancel:"), 0);
            Check(await Completes(saved, "the cancelled save dialog's task") && saved.Result is null, "a cancelled save dialog saves nowhere");
            await Frames(2);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// The folder dialog: an open panel for one folder, in which the user may make one; confirmed on a folder of the
    /// script's own, which it starts in (its sheet ended as confirmed, which chooses the folder shown), then cancelled.
    /// </summary>
    private async Task FolderPanel(MacView window)
    {
        var folder = Directory.CreateTempSubdirectory("cis-folder-panel-").FullName;
        try
        {
            var picked = window.OpenFoldersAsync(new OpenFolderOptions { Title = "Add a folder of books", StartFolder = folder });
            var panel = Msg.Send(window.Window, Sel.Get("attachedSheet"));
            Check(panel != 0 && Msg.SendBool(panel, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSOpenPanel")),
                $"the folder dialog is an open panel attached to the window as a sheet: {Describe(panel)}");
            if (panel == 0) return;
            Check(!Msg.SendBool(panel, Sel.Get("canChooseFiles")) && Msg.SendBool(panel, Sel.Get("canChooseDirectories")) &&
                !Msg.SendBool(panel, Sel.Get("allowsMultipleSelection")) && Msg.SendBool(panel, Sel.Get("canCreateDirectories")),
                "the folder panel chooses one folder, no files, and lets the user make a folder");
            Check(NSString.ToManaged(Msg.Send(panel, Sel.Get("message"))) == "Add a folder of books", "the folder panel shows what it asks for");
            Check(StartsIn(panel, folder), $"the folder panel starts in the folder asked for: {DirectoryOf(panel) ?? "none"}");
            await Frames(2);

            // The panel's service, in another process, selects the folder it starts in a while after it shows, later
            // when the machine is busy; until it has, confirming chooses whatever the service last showed, which says
            // nothing about this code. So the choice is read only once the service has caught up.
            var waiting = Stopwatch.GetTimestamp();
            while (!Selects(panel, folder) && Stopwatch.GetElapsedTime(waiting) < TimeSpan.FromSeconds(10)) await Frames(1);
            if (!Selects(panel, folder))
            {
                NotChecked($"reading the folder chosen: the open panel's service hadn't selected the folder it starts in after 10 s, showing {DirectoryOf(panel) ?? "nothing"}");
                Msg.SendVoid(panel, Sel.Get("cancel:"), 0);
                _ = await Completes(picked, "the cancelled folder dialog's task");
            }
            else
            {
                Msg.SendVoid(window.Window, Sel.Get("endSheet:returnCode:"), panel, 1);
                var done = await Completes(picked, "the confirmed folder dialog's task");
                var chosen = done && picked.Result is [var first] ? first : null;
                if (done && chosen is null)
                {
                    NotChecked("reading the folder chosen: the open panel, ended as confirmed, chose nothing for the folder set in code");
                }
                else
                {
                    Check(chosen is { Path: { } path } && System.IO.Path.GetFileName(path) == System.IO.Path.GetFileName(folder) && Directory.Exists(path),
                        $"the confirmed folder dialog gives the folder chosen: {chosen?.Path ?? "nothing"}");
                }
            }
            if (Msg.Send(window.Window, Sel.Get("attachedSheet")) is var left and not 0) Msg.SendVoid(left, Sel.Get("cancel:"), 0);
            await Frames(2);

            picked = window.OpenFoldersAsync(new OpenFolderOptions
            {
                Title = "Add Folders",
                Message = "The books in them are added.",
                AcceptLabel = "Add",
                ShowsHiddenFiles = true,
                AllowMultiple = true,
            });
            panel = Msg.Send(window.Window, Sel.Get("attachedSheet"));
            Check(NSString.ToManaged(Msg.Send(panel, Sel.Get("message"))) == "The books in them are added.", "the folder panel shows its message, in place of the title");
            Check(NSString.ToManaged(Msg.Send(panel, Sel.Get("prompt"))) == "Add", "the folder panel's button accepting says what was asked");
            Check(Msg.SendBool(panel, Sel.Get("showsHiddenFiles")) && Msg.SendBool(panel, Sel.Get("allowsMultipleSelection")),
                "the folder panel shows hidden files and lets the user choose several folders");
            Msg.SendVoid(panel, Sel.Get("cancel:"), 0);
            Check(await Completes(picked, "the cancelled folder dialog's task") && picked.Result.Count == 0, "a cancelled folder dialog chooses no folder");
            await Frames(2);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Whether <paramref name="panel"/> was told to start in <paramref name="folder"/>, read from the panel itself.</summary>
    private static bool StartsIn(nint panel, string folder) =>
        DirectoryOf(panel) is { } shown && System.IO.Path.GetFileName(shown) == System.IO.Path.GetFileName(folder);

    /// <summary>The path of the folder <paramref name="panel"/> shows, or null when it has none.</summary>
    private static string? DirectoryOf(nint panel)
    {
        using var pool = AutoreleasePool.Push();
        var url = Msg.Send(panel, Sel.Get("directoryURL"));
        return url == 0 ? null : NSString.ToManaged(Msg.Send(url, Sel.Get("path")));
    }

    /// <summary>Whether <paramref name="panel"/>, an open panel, has the folder <paramref name="folder"/> selected.</summary>
    private static bool Selects(nint panel, string folder)
    {
        using var pool = AutoreleasePool.Push();
        return MacFilePanel.PathsAt(Msg.Send(panel, Sel.Get("URLs"))) is [var path] &&
            System.IO.Path.GetFileName(path) == System.IO.Path.GetFileName(folder);
    }

    /// <summary>Whether the task completed within half the stall limit; a failure when it didn't.</summary>
    private async Task<bool> Completes<T>(Task<T> task, string what)
    {
        var limit = StallLimit / 2;
        if (await Task.WhenAny(task, Task.Delay(limit)) == task) return true;
        Fail($"{what} didn't complete within {limit.TotalSeconds:F0} s");
        return false;
    }

    /// <summary>The task's result, or null (a failure) when it doesn't complete within half the stall limit.</summary>
    private async Task<T?> Within<T>(Task<T> task, string what) where T : class
    {
        var limit = StallLimit / 2;
        if (await Task.WhenAny(task, Task.Delay(limit)) == task) return await task;
        Fail($"{what} didn't complete within {limit.TotalSeconds:F0} s");
        return null;
    }

    private static List<string> ContentTypeIdentifiers(nint panel)
    {
        var identifiers = new List<string>();
        using var pool = AutoreleasePool.Push();
        var types = Msg.Send(panel, Sel.Get("allowedContentTypes"));
        var count = types == 0 ? 0 : Msg.Send(types, Sel.Get("count"));
        for (nint i = 0; i < count; i++)
            identifiers.Add(NSString.ToManaged(Msg.Send(Msg.Send(types, Sel.Get("objectAtIndex:"), i), Sel.Get("identifier"))));
        return identifiers;
    }
}
