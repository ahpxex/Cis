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
            Check(Native.pthread_main_np() != 0 && !new StackTrace().ToString().Contains("MacOpenPanel.Completed", StringComparison.Ordinal),
                "the code after the await runs on the main thread, outside the panel's completion handler");
            await Frames(2);
            if (key)
            {
                // The sheet had the keyboard while it was up, and gave it back to the window.
                Check(handler.Calls is ["unfocused", "focused"], $"the view lost focus to the sheet and got it back: {handler.Describe()}");
            }
            else
            {
                NotChecked("the view losing focus to the sheet and getting it back: the application was not active, so its windows were never key");
            }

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
