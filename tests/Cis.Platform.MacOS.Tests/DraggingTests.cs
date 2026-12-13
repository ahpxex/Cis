using Cis.Interop.ObjC;
using Cis.Platform.MacOS.Testing;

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
            var over = MacDragging.Event(DragEventKind.Over, info, view);
            Assert.Equal((DragEventKind.Over, new Point(12, 34), DropEffects.Copy), (over.Kind, over.Position, over.Allowed));
            Assert.Empty(over.Files);
            ObjCRuntime.objc_release(view);

            Assert.Equal(["/tmp/a book.epub", "/tmp/notes 中文.txt"], MacDragging.Files(info).Select(file => file.Path));
        }
        finally
        {
            FakeDraggingInfo.Forget(info);
        }
    }

    public void Dispose()
    {
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(_pasteboard, Sel.Get("releaseGlobally"));
        ObjCRuntime.objc_release(_pasteboard);
    }
}
