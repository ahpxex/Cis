using Cis.Graphics;
using Cis.Interop.ObjC;
using Cis.Platform.MacOS.Testing;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>
    /// Drags onto the window: the view takes the standard kinds and the app's own it registered, and its dragging methods
    /// (called with a stand-in for AppKit's dragging info over a private pasteboard, as a real drag can't be synthesized)
    /// tell the handler where the drag is and what it allows, answer AppKit with what the handler said, and hand what
    /// the drag carries over at the drop. Then a drag the app starts (<see cref="DragsOut"/>); one it starts from
    /// automation's mouse is checked with the automation steps (<see cref="FromAutomation"/>).
    /// </summary>
    private async Task Dragging(MacView view)
    {
        DragsIn(view);
        // Awaited outside the autorelease pools of the steps before: a pool can't span an await.
        if (DragsOut(view) is { } session)
        {
            var effect = await Completes(session.Completion, "the drag's completion") ? session.Completion.Result : DropEffects.None;
            Check(effect == DropEffects.Move, $"the app hears what the destination did: {effect}");
        }
    }

    // The drag the next press starts, and the session it started.
    private DragStart? _dragOnPress;
    private IDragSession? _dragSession;

    /// <summary>
    /// A drag the app starts from automation's mouse (<see cref="MacView.SendMouse"/>), which AppKit's drag, following
    /// the user's own mouse, can't run: it follows automation's mouse within the app and drops where its button is let
    /// go; another is given up with Escape.
    /// </summary>
    private async Task FromAutomation(MacView view)
    {
        Step("automation: a drag");
        var local = new object();
        _drags.Clear();
        _pointers.Clear();
        _dropAnswer = DropEffects.Copy | DropEffects.Move;
        _dragSession = null;
        _dragOnPress = new DragStart { Content = new ClipboardContent { Text = "by automation" }, LocalData = local, AllowedWithin = DropEffects.Move, ImageBounds = new Rect(10, 10, 40, 20) };
        try
        {
            view.SendMouse(PointerEventKind.Down, new Point(20, 60), PointerButtons.Primary, KeyModifiers.None, 1);
            Check(_dragSession is InAppDrag && MacDragSession.Current is null,
                $"pressed by automation's mouse, the handler started a drag within the app, not AppKit's: {_dragSession?.GetType().Name ?? "none"}");
            if (_dragSession is not { } session) return;
            Check(_pointers.Select(p => p.Kind).SkipWhile(k => k != PointerEventKind.Down).Take(2).SequenceEqual([PointerEventKind.Down, PointerEventKind.Cancel]),
                $"the press is let go for the handler as the drag takes the mouse: {string.Join(" ", _pointers.Select(p => p.Kind))}");
            view.SendMouse(PointerEventKind.Move, new Point(60, 80), PointerButtons.None, KeyModifiers.None, 0);
            Check(_drags is [{ Kind: DragEventKind.Over, Allowed: DropEffects.Move, Formats: ClipboardFormats.Text } over] && ReferenceEquals(over.LocalData, local),
                $"moved over the window, it hears the drag, allowing what it allows within the app: {Describe(_drags)}");
            view.SendMouse(PointerEventKind.Up, new Point(60, 80), PointerButtons.Primary, KeyModifiers.None, 1);
            var effect = await Completes(session.Completion, "the drag's completion") ? session.Completion.Result : DropEffects.None;
            Check(effect == DropEffects.Move && _drags[^1] is { Kind: DragEventKind.Drop, Content.Text: "by automation" } drop && ReferenceEquals(drop.LocalData, local),
                $"let go there, it was dropped there with what was dragged, a move: {effect}, {Describe(_drags)}");

            _drags.Clear();
            _dragSession = null;
            _dragOnPress = new DragStart { LocalData = local, Allowed = DropEffects.None, ImageBounds = new Rect(10, 10, 40, 20) };
            _ = view.TakeFocus();
            view.SendMouse(PointerEventKind.Down, new Point(20, 60), PointerButtons.Primary, KeyModifiers.None, 1);
            if (_dragSession is not { } given) return;
            view.SendMouse(PointerEventKind.Move, new Point(60, 80), PointerButtons.None, KeyModifiers.None, 0);
            Check(view.SendKey(KeyEventKind.Down, Key.Escape, KeyModifiers.None), "Escape was taken, by the drag");
            var cancelled = await Completes(given.Completion, "the given-up drag's completion") ? given.Completion.Result : DropEffects.Copy;
            view.SendMouse(PointerEventKind.Up, new Point(60, 80), PointerButtons.Primary, KeyModifiers.None, 1);
            Check(cancelled == DropEffects.None && _drags.Count > 0 && _drags[^1].Kind == DragEventKind.Leave && !_drags.Exists(d => d.Kind == DragEventKind.Drop),
                $"given up with Escape, it did nothing, and left the window: {cancelled}, {Describe(_drags)}");
        }
        finally
        {
            view.ReleaseFocus();
            _dragOnPress = null;
            _dragSession = null;
            _drags.Clear();
        }
    }

    private void DragsIn(MacView view)
    {
        Step("files dragged in");
        using var pool = AutoreleasePool.Push();
        _platform!.RegisterDataTypes(["com.example.cis-window-tests.note"]);
        var registered = Msg.Send(view.NativeView, Sel.Get("registeredDraggedTypes"));
        foreach (var type in new[] { "public.file-url", "public.utf8-plain-text", "public.html", "public.url", "public.png", MacDragging.LocalType, "com.example.cis-window-tests.note" })
        {
            Check(Msg.SendBool(registered, Sel.Get("containsObject:"), NSString.Create(type)), $"the view takes {type} dragged onto it");
        }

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

            // A drop the handler refuses isn't taken.
            _dropAnswer = DropEffects.None;
            Check(!Msg.SendBool(view.NativeView, Sel.Get("performDragOperation:"), info), "a drop the handler refuses isn't taken");

            Step("text and the app's own kind dragged in");
            Msg.Send(pasteboard, Sel.Get("clearContents"));
            var item = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSPasteboardItem"), Sel.Get("alloc")), Sel.Get("init"));
            Msg.SendBool(item, Sel.Get("setString:forType:"), NSString.Create("Milk 中文"), NSString.Create("public.utf8-plain-text"));
            Msg.SendBool(item, Sel.Get("setString:forType:"), NSString.Create("<b>Milk</b>"), NSString.Create("public.html"));
            Msg.SendBool(item, Sel.Get("setData:forType:"), NSData.Create([7]), NSString.Create("com.example.cis-window-tests.note"));
            Msg.SendBool(item, Sel.Get("setData:forType:"), NSData.Create([8]), NSString.Create("com.example.cis-window-tests.other"));
            Msg.SendBool(pasteboard, Sel.Get("writeObjects:"), Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObject:"), item));
            ObjCRuntime.objc_release(item);
            fake.Sequence++;
            _drags.Clear();
            _dropAnswer = DropEffects.Copy;
            Msg.Send(view.NativeView, Sel.Get("draggingEntered:"), info);
            Check(_drags is [{ Kind: DragEventKind.Over, Formats: ClipboardFormats.Text | ClipboardFormats.Html, Content: null } textOver]
                && textOver.DataTypes.SequenceEqual(["com.example.cis-window-tests.note"]),
                $"the drag shows its kinds as it moves, of the app's own the one it registered: {Describe(_drags)} {string.Join(",", _drags.Select(e => string.Join("+", e.DataTypes)))}");
            taken = Msg.SendBool(view.NativeView, Sel.Get("performDragOperation:"), info);
            Check(taken && _drags[^1] is { Kind: DragEventKind.Drop, Content: { Text: "Milk 中文", Html: "<b>Milk</b>" } dropped } && dropped.Data.Keys.SequenceEqual(["com.example.cis-window-tests.note"])
                && dropped.Data["com.example.cis-window-tests.note"] is [7],
                $"the drop hands over its text, HTML and the registered kind's bytes: {taken}, {Describe(_drags)}");

            // A drop with nothing to read after all (a link that isn't one) isn't taken, and the drag went.
            Msg.Send(pasteboard, Sel.Get("clearContents"));
            Msg.SendBool(pasteboard, Sel.Get("setString:forType:"), NSString.Create("not a link"), NSString.Create("public.url"));
            fake.Sequence++;
            _drags.Clear();
            Check(!Msg.SendBool(view.NativeView, Sel.Get("performDragOperation:"), info) && _drags is [{ Kind: DragEventKind.Leave }],
                $"a drop with nothing to hand over isn't taken, and the handler hears the drag went: {Describe(_drags)}");
        }
        finally
        {
            FakeDraggingInfo.Forget(info);
            Msg.SendVoid(pasteboard, Sel.Get("releaseGlobally"));
            _drags.Clear();
        }
    }

    /// <summary>
    /// A drag the app starts: only from a press or move of the primary button; its items carry its content and the mark
    /// of this app's drag; over the app's own view it shows its local object; AppKit hears what it allows outside the
    /// app and within it; and its end reaches the app with what the destination did. The drag is given a stand-in
    /// session (<see cref="FakeDraggingSession"/>): a real one would drop where the user's pointer is, in another app.
    /// </summary>
    /// <returns>The drag, ended, whose completion the app hears next; null where it couldn't start.</returns>
    private MacDragSession? DragsOut(MacView view)
    {
        Step("a drag the app starts");
        var start = new DragStart
        {
            Content = new ClipboardContent { Text = "Milk", Files = ["/tmp/a book.epub", "/tmp/b.epub"] },
            LocalData = this,
            AllowedWithin = DropEffects.Move,
            ImageBounds = new Rect(10, 10, 40, 20),
            Image = Bitmap.FromStraightRgba(1, 1, [0, 0, 255, 255]),
        };
        Check(view.SupportsDragOut, "views can start drags");
        var outside = false;
        try
        {
            view.StartDrag(start);
        }
        catch (InvalidOperationException)
        {
            outside = true;
        }
        Check(outside, "a drag doesn't start outside a press or move of the primary button");

        using var pool = AutoreleasePool.Push();
        var session = new MacDragSession(_platform!.Dispatcher, start);
        var items = session.CreateItems();
        Check(Msg.Send(items, Sel.Get("count")) == 2, $"a dragging item to each file, the text with the first: {Msg.Send(items, Sel.Get("count"))}");
        var frame = Msg.SendRect(Msg.Send(items, Sel.Get("objectAtIndex:"), 0), Sel.Get("draggingFrame"));
        Check(frame.X == 10 && frame.Y == 10 && frame.Width == 40 && frame.Height == 20, $"the items are at the start's image bounds: {frame.X},{frame.Y} {frame.Width}x{frame.Height}");

        var pasteboard = Msg.Send(ObjCRuntime.GetClass("NSPasteboard"), Sel.Get("pasteboardWithUniqueName"));
        var writers = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        for (nint i = 0; i < Msg.Send(items, Sel.Get("count")); i++)
        {
            Msg.SendVoid(writers, Sel.Get("addObject:"), Msg.Send(Msg.Send(items, Sel.Get("objectAtIndex:"), i), Sel.Get("item")));
        }
        Msg.Send(pasteboard, Sel.Get("clearContents"));
        Msg.SendBool(pasteboard, Sel.Get("writeObjects:"), writers);
        var fakeSession = new FakeDraggingSession();
        var native = fakeSession.Create();
        var fake = new FakeDraggingInfo { Location = new CGPoint(100, view.Metrics.Size.Height - 50), Pasteboard = pasteboard, Sequence = 77 };
        var info = fake.Create();
        try
        {
            session.Began(native);
            Check(fakeSession.Animates && MacDragSession.Current == session, "the drag under way is this one, and slides back when no one takes it");
            session.SetImage(Bitmap.FromStraightRgba(1, 1, [255, 0, 0, 255]));
            Check(fakeSession.Enumerated == 1, "a new image goes through the drag's items");

            nuint Mask(nint context) => SourceMask(view.NativeView, native, context);
            Check(Mask(0) == MacDragging.OperationCopy && Mask(1) == (MacDragging.OperationGeneric | MacDragging.OperationMove),
                $"AppKit hears a copy is allowed outside the app, a move within it: {Mask(0)}, {Mask(1)}");

            _drags.Clear();
            _dropAnswer = DropEffects.Move;
            fake.Mask = Mask(1);
            Msg.Send(view.NativeView, Sel.Get("draggingEntered:"), info);
            Check(_drags is [{ Kind: DragEventKind.Over, Allowed: DropEffects.Move } over] && over.LocalData == this && over.Formats == (ClipboardFormats.Text | ClipboardFormats.Files),
                $"over the app's view the drag shows its own object and kinds: {Describe(_drags)}");
            Check(Msg.SendBool(view.NativeView, Sel.Get("performDragOperation:"), info) && _drags[^1] is { Kind: DragEventKind.Drop, Content.Text: "Milk" } drop && drop.LocalData == this,
                $"the drop hands over the content it started with and the object: {Describe(_drags)}");

            SourceEnded(view.NativeView, native, MacDragging.OperationMove);
            Check(MacDragSession.Current is null && session.IsEnded, "the drag ended");
            return session;
        }
        finally
        {
            if (!session.IsEnded) session.Ended(MacDragging.OperationNone);
            FakeDraggingInfo.Forget(info);
            FakeDraggingSession.Forget(native);
            Msg.SendVoid(pasteboard, Sel.Get("releaseGlobally"));
            _drags.Clear();
        }
    }

    /// <summary>The view's <c>draggingSession:sourceOperationMaskForDraggingContext:</c>, as AppKit calls it.</summary>
    private static unsafe nuint SourceMask(nint view, nint session, nint context) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nuint>)Msg.Handle)(view, Sel.Get("draggingSession:sourceOperationMaskForDraggingContext:"), session, context);

    /// <summary>The view's <c>draggingSession:endedAtPoint:operation:</c>, as AppKit calls it.</summary>
    private static unsafe void SourceEnded(nint view, nint session, nuint operation) =>
        ((delegate* unmanaged<nint, nint, nint, CGPoint, nuint, void>)Msg.Handle)(view, Sel.Get("draggingSession:endedAtPoint:operation:"), session, default, operation);

    private static string Describe(List<DragEvent> drags) =>
        string.Join(" ", drags.Select(e => $"{e.Kind}@{e.Position.X},{e.Position.Y}[{e.Allowed}]{(e.Files.Count > 0 ? $"({e.Files.Count} files)" : "")}"));
}
