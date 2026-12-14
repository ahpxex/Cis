using Cis.Interop.ObjC;
using Cis.Platform.MacOS.Testing;
using Cis.Threading;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// Files dragged onto a view, without a window: what a source's operations allow, what an answer is to AppKit, and the
/// drag as AppKit describes it (a stand-in <c>NSDraggingInfo</c> over a private pasteboard, never the user's).
/// </summary>
public sealed class DraggingTests : IDisposable
{
    private readonly nint _pasteboard;

    public DraggingTests()
    {
        Frameworks.EnsureAppKitLoaded();
        using var pool = AutoreleasePool.Push();
        _pasteboard = ObjCRuntime.objc_retain(Msg.Send(ObjCRuntime.GetClass("NSPasteboard"), Sel.Get("pasteboardWithUniqueName")));
    }

    [Fact]
    public void What_a_source_allows_is_its_operations_and_an_answer_is_one_of_them()
    {
        // The Finder offers everything; Option narrows it to a copy, Command and Option to a link.
        Assert.Equal(DropEffects.Copy | DropEffects.Link | DropEffects.Move,
            MacDragging.Allowed(MacDragging.OperationCopy | MacDragging.OperationLink | MacDragging.OperationGeneric | MacDragging.OperationMove));
        Assert.Equal(DropEffects.Copy, MacDragging.Allowed(MacDragging.OperationCopy));
        Assert.Equal(DropEffects.Move, MacDragging.Allowed(MacDragging.OperationGeneric));
        Assert.Equal(DropEffects.None, MacDragging.Allowed(MacDragging.OperationNone));

        Assert.Equal(MacDragging.OperationCopy, MacDragging.Operation(DropEffects.Copy, MacDragging.OperationCopy | MacDragging.OperationMove));
        Assert.Equal(MacDragging.OperationMove, MacDragging.Operation(DropEffects.Move, MacDragging.OperationGeneric | MacDragging.OperationMove));
        // A source with a generic drop and no move: the move is the generic one.
        Assert.Equal(MacDragging.OperationGeneric, MacDragging.Operation(DropEffects.Move, MacDragging.OperationGeneric));
        // Not allowed, more than one, or none: nothing.
        Assert.Equal(MacDragging.OperationNone, MacDragging.Operation(DropEffects.Link, MacDragging.OperationCopy));
        Assert.Equal(MacDragging.OperationNone, MacDragging.Operation(DropEffects.Copy | DropEffects.Link, MacDragging.OperationCopy | MacDragging.OperationLink));
        Assert.Equal(MacDragging.OperationNone, MacDragging.Operation(DropEffects.None, MacDragging.OperationCopy));
    }

    [Fact]
    public void A_drag_reads_as_where_it_is_in_the_view_what_it_allows_and_at_the_drop_its_files()
    {
        var fake = new FakeDraggingInfo { Location = new CGPoint(12, 34), Pasteboard = _pasteboard, Mask = MacDragging.OperationCopy };
        var info = fake.Create();
        try
        {
            using var pool = AutoreleasePool.Push();
            var urls = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
            foreach (var path in new[] { "/tmp/a book.epub", "/tmp/notes 中文.txt" })
            {
                Msg.SendVoid(urls, Sel.Get("addObject:"), Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("fileURLWithPath:"), NSString.Create(path)));
            }
            Msg.Send(_pasteboard, Sel.Get("clearContents"));
            Assert.True(Msg.SendBool(_pasteboard, Sel.Get("writeObjects:"), urls));

            // A flipped view of its own (no window): the window's coordinates are its own, y down.
            var view = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSView"), Sel.Get("alloc")), Sel.Get("initWithFrame:"), new CGRect(0, 0, 200, 100));
            var kinds = MacDragging.KindsOn(_pasteboard, new HashSet<string>(), null);
            var over = MacDragging.Event(DragEventKind.Over, info, view, kinds);
            Assert.Equal((DragEventKind.Over, new Point(12, 34), DropEffects.Copy, ClipboardFormats.Files), (over.Kind, over.Position, over.Allowed, over.Formats));
            Assert.Empty(over.Files);
            ObjCRuntime.objc_release(view);

            var content = MacClipboard.ContentOn(_pasteboard, kinds.DataTypes);
            Assert.Equal(["/tmp/a book.epub", "/tmp/notes 中文.txt"], content.Files);
        }
        finally
        {
            FakeDraggingInfo.Forget(info);
        }
    }

    [Fact]
    public async Task A_drag_shows_the_apps_own_kinds_it_registered_and_all_of_them_when_it_is_the_drag_this_app_started()
    {
        using var pool = AutoreleasePool.Push();
        var dispatcher = new Dispatcher(() => { });
        var start = new DragStart
        {
            Content = new ClipboardContent
            {
                Text = "Milk",
                Data = new Dictionary<string, byte[]> { ["com.example.todo.reminder"] = [1], ["com.example.todo.secret"] = [2] },
            },
            ImageBounds = new Rect(0, 0, 10, 10),
        };
        var ours = new MacDragSession(dispatcher, start);
        var items = ours.CreateItems();
        Assert.Equal(1, Msg.Send(items, Sel.Get("count")));
        var writers = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        Msg.SendVoid(writers, Sel.Get("addObject:"), Msg.Send(Msg.Send(items, Sel.Get("objectAtIndex:"), 0), Sel.Get("item")));
        Msg.Send(_pasteboard, Sel.Get("clearContents"));
        Assert.True(Msg.SendBool(_pasteboard, Sel.Get("writeObjects:"), writers));

        // From another app (or not the drag under way): the kinds it registered alone, and no object of its own.
        var registered = new HashSet<string> { "com.example.todo.reminder" };
        var theirs = MacDragging.KindsOn(_pasteboard, registered, null);
        Assert.Equal((ClipboardFormats.Text, null), (theirs.Formats, theirs.Local));
        Assert.Equal(["com.example.todo.reminder"], theirs.DataTypes);
        Assert.Null(MacDragging.KindsOn(_pasteboard, registered, new MacDragSession(dispatcher, start)).Local);

        // The one this app started: all its kinds, the mark aside.
        var mine = MacDragging.KindsOn(_pasteboard, registered, ours);
        Assert.Same(ours, mine.Local);
        Assert.Equal(["com.example.todo.reminder", "com.example.todo.secret"], mine.DataTypes.Order());

        // What it allows: everything within the app by default, a copy outside it; a delete is nothing it allowed.
        Assert.Equal(MacDragging.OperationCopy, ours.Mask(0));
        Assert.Equal(MacDragging.OperationCopy | MacDragging.OperationGeneric | MacDragging.OperationMove, ours.Mask(1));
        Assert.Equal(DropEffects.Move, MacDragging.Effect(MacDragging.OperationGeneric));
        Assert.Equal(DropEffects.None, MacDragging.Effect(32));

        // AppKit tells it ended with what the destination did; the app hears it in posted work.
        ours.Ended(MacDragging.OperationMove);
        Assert.True(ours.IsEnded);
        Assert.False(ours.Completion.IsCompleted);
        dispatcher.RunPending();
        Assert.Equal(DropEffects.Move, await ours.Completion);
    }

    public void Dispose()
    {
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(_pasteboard, Sel.Get("releaseGlobally"));
        ObjCRuntime.objc_release(_pasteboard);
    }
}
