using Cis.Interop.ObjC;
using Cis.Platform.MacOS.Testing;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>
    /// Files dragged onto the window: the view takes file URLs, and its dragging methods (called with a stand-in for
    /// AppKit's dragging info over a private pasteboard, as a real drag can't be synthesized) tell the handler where the
    /// drag is and what it allows, answer AppKit with what the handler said, and hand the files over at the drop.
    /// </summary>
    private void Dragging(MacView view)
    {
        Step("files dragged in");
        using var pool = AutoreleasePool.Push();
        var registered = Msg.Send(view.NativeView, Sel.Get("registeredDraggedTypes"));
        Check(Msg.SendBool(registered, Sel.Get("containsObject:"), NSString.Create("public.file-url")), "the view takes file URLs dragged onto it");

        var pasteboard = Msg.Send(ObjCRuntime.GetClass("NSPasteboard"), Sel.Get("pasteboardWithUniqueName"));
        var urls = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        foreach (var path in new[] { "/tmp/Emma.epub", "/tmp/notes 中文.txt" })
        {
            Msg.SendVoid(urls, Sel.Get("addObject:"), Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("fileURLWithPath:"), NSString.Create(path)));
        }
        Msg.Send(pasteboard, Sel.Get("clearContents"));
        Msg.SendBool(pasteboard, Sel.Get("writeObjects:"), urls);

        var height = view.Metrics.Size.Height;
        // AppKit's window coordinates are y up; the view's y down.
        var fake = new FakeDraggingInfo { Location = new CGPoint(100, height - 50), Pasteboard = pasteboard };
        var info = fake.Create();
        try
        {
            _drags.Clear();
            _dropAnswer = DropEffects.Copy;
            var operation = (nuint)Msg.Send(view.NativeView, Sel.Get("draggingEntered:"), info);
            Check(operation == MacDragging.OperationCopy, $"a drag coming over the view is answered with the handler's copy: {operation}");
            Check(_drags.Count == 1 && _drags[0] is { Kind: DragEventKind.Over, Files.Count: 0 } over && over.Position == new Point(100, 50)
                && over.Allowed == (DropEffects.Copy | DropEffects.Link | DropEffects.Move), $"the handler is told where it is and what it allows, with no files: {Describe(_drags)}");

            // Option held: the source allows a copy alone, and an answer it doesn't allow is no operation.
            fake.Mask = MacDragging.OperationCopy;
            fake.Location = new CGPoint(140, height - 70);
            _dropAnswer = DropEffects.Link;
            operation = (nuint)Msg.Send(view.NativeView, Sel.Get("draggingUpdated:"), info);
            Check(operation == MacDragging.OperationNone && _drags[^1] is { Kind: DragEventKind.Over, Allowed: DropEffects.Copy } moved && moved.Position == new Point(140, 70),
                $"a moved drag allowing a copy alone, answered with a link, is no operation: {operation}, {Describe(_drags)}");

            Msg.SendVoid(view.NativeView, Sel.Get("draggingExited:"), info);
            Check(_drags[^1] is { Kind: DragEventKind.Leave } left && left.Position == new Point(140, 70), $"a drag leaving says so where it is: {Describe(_drags)}");
            // AppKit may give no dragging info as a drag ends: it left where it was last.
            Msg.SendVoid(view.NativeView, Sel.Get("draggingExited:"), 0);
            Check(_drags[^1] is { Kind: DragEventKind.Leave } gone && gone.Position == new Point(140, 70), $"one with no info left where it was last: {Describe(_drags)}");

            _dropAnswer = DropEffects.Copy;
            Msg.Send(view.NativeView, Sel.Get("draggingEntered:"), info);
            var taken = Msg.SendBool(view.NativeView, Sel.Get("performDragOperation:"), info);
            Check(taken && _drags[^1] is { Kind: DragEventKind.Drop } drop && drop.Files.Select(file => file.Path).SequenceEqual(["/tmp/Emma.epub", "/tmp/notes 中文.txt"]),
                $"a drop hands the handler the files, and AppKit hears it was taken: {taken}, {Describe(_drags)}");

            // A drop the handler refuses, and one with no file after all, aren't taken.
            _dropAnswer = DropEffects.None;
            Check(!Msg.SendBool(view.NativeView, Sel.Get("performDragOperation:"), info), "a drop the handler refuses isn't taken");
            Msg.Send(pasteboard, Sel.Get("clearContents"));
            Msg.SendBool(pasteboard, Sel.Get("setString:forType:"), NSString.Create("https://example.com"), NSString.Create("public.utf8-plain-text"));
            _dropAnswer = DropEffects.Copy;
            _drags.Clear();
            Check(!Msg.SendBool(view.NativeView, Sel.Get("performDragOperation:"), info) && _drags is [{ Kind: DragEventKind.Leave }],
                $"a drop with no files isn't taken, and the handler hears the drag went: {Describe(_drags)}");
        }
        finally
        {
            FakeDraggingInfo.Forget(info);
            Msg.SendVoid(pasteboard, Sel.Get("releaseGlobally"));
            _drags.Clear();
        }
    }

    private static string Describe(List<DragEvent> drags) =>
        string.Join(" ", drags.Select(e => $"{e.Kind}@{e.Position.X},{e.Position.Y}[{e.Allowed}]{(e.Files.Count > 0 ? $"({e.Files.Count} files)" : "")}"));
}
