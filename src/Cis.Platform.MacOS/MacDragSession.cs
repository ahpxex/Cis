using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.ObjC;
using Cis.Threading;

namespace Cis.Platform.MacOS;

/// <summary>
/// A drag the app started from a view (<see cref="MacView.StartDrag"/>): AppKit's <c>NSDraggingSession</c>, with the
/// view as its source (<c>NSDraggingSource</c>), until it ends.
/// </summary>
/// <remarks>
/// <para>
/// What it carries is written as pasteboard items (<see cref="MacClipboard.Items"/>), one dragging item to each, so the
/// Finder sees each file as a file. The first also carries <see cref="MacDragging.LocalType"/>, marked with the process
/// and the drag's number: the app's views know the drag for this one by it, and see its local object and all its kinds.
/// </para>
/// <para>
/// AppKit asks the source what the drag allows outside the app and within it, and tells it once the drag ended, with
/// the operation the destination did; the session finds the drag under way by its own (there is one at a time), so the
/// answer reaches the app though the view it started in closed meanwhile.
/// </para>
/// </remarks>
internal sealed unsafe class MacDragSession : IDragSession
{
    private static long s_count;

    private readonly Dispatcher _dispatcher;
    private readonly TaskCompletionSource<DropEffects> _completion = new();
    private nint _session;
    private MacPromisedImage? _image;

    /// <param name="dispatcher">The UI thread's, which the app hears the drag ended on.</param>
    /// <param name="start">What the app started.</param>
    public MacDragSession(Dispatcher dispatcher, DragStart start)
    {
        _dispatcher = dispatcher;
        Start = start;
        Mark = new byte[16];
        BitConverter.TryWriteBytes(Mark.AsSpan(0, 8), (long)Environment.ProcessId);
        BitConverter.TryWriteBytes(Mark.AsSpan(8, 8), Interlocked.Increment(ref s_count));
    }

    /// <summary>The drag under way that this app started, if one is.</summary>
    public static MacDragSession? Current { get; private set; }

    public DragStart Start { get; }

    /// <summary>The bytes marking this drag on its pasteboard (<see cref="MacDragging.LocalType"/>).</summary>
    public byte[] Mark { get; }

    public bool IsEnded { get; private set; }

    public Task<DropEffects> Completion => _completion.Task;

    /// <summary>
    /// The dragging items, an autoreleased <c>NSMutableArray</c>: one to each pasteboard item, all at the start's image
    /// bounds (in the flipped view's coordinates), the first showing its image.
    /// </summary>
    /// <remarks>An image it carries is promised (<see cref="MacPromisedImage"/>); <see cref="Abandon"/> ends that if the drag doesn't start.</remarks>
    public nint CreateItems()
    {
        var writers = Start.Content is { } content ? MacClipboard.Items(content, out _image) : Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        var first = Msg.Send(writers, Sel.Get("count")) > 0 ? Msg.Send(writers, Sel.Get("objectAtIndex:"), 0) : MacClipboard.NewItem(writers);
        MacClipboard.SetData(first, NSData.Create(Mark), MacDragging.LocalType);
        var items = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        var count = Msg.Send(writers, Sel.Get("count"));
        for (nint i = 0; i < count; i++)
        {
            var item = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSDraggingItem"), Sel.Get("alloc")), Sel.Get("initWithPasteboardWriter:"),
                Msg.Send(writers, Sel.Get("objectAtIndex:"), i));
            SetFrame(item, i == 0 ? Start.Image : null);
            Msg.SendVoid(items, Sel.Get("addObject:"), item);
            ObjCRuntime.objc_release(item);
        }
        return items;
    }

    /// <summary>Shows <paramref name="image"/> (or nothing) in a dragging item, at the start's image bounds.</summary>
    private void SetFrame(nint item, Bitmap? image)
    {
        var bounds = Start.ImageBounds;
        var frame = new CGRect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        var contents = image is null ? 0 : Images.CreateNSImage(image, image.Width / bounds.Width);
        Msg.SendVoid(item, Sel.Get("setDraggingFrame:contents:"), frame, contents);
        if (contents != 0) ObjCRuntime.objc_release(contents);
    }

    /// <summary>The drag didn't start: what its items promised is no longer owed.</summary>
    public void Abandon()
    {
        _image?.Abandon();
        _image = null;
    }

    /// <summary>The drag began as AppKit's <paramref name="session"/>.</summary>
    public void Began(nint session)
    {
        _session = ObjCRuntime.objc_retain(session);
        // A drag no one took slides back to where it started, as the Finder's do.
        Msg.SendVoid(session, Sel.Get("setAnimatesToStartingPositionsOnCancelOrFail:"), true);
        Current = this;
    }

    public void SetImage(Bitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (IsEnded || _session == 0) return;
        using var pool = AutoreleasePool.Push();
        var state = new ImageState { Session = this, Image = image };
        var handle = GCHandle.Alloc(state);
        try
        {
            using var block = new NativeBlock((nint)(delegate* unmanaged<nint, nint, nint, byte*, void>)&SetImageOfItem, GCHandle.ToIntPtr(handle));
            var classes = Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObject:"), ObjCRuntime.GetClass("NSPasteboardItem"));
            var options = Msg.Send(ObjCRuntime.GetClass("NSDictionary"), Sel.Get("dictionary"));
            Msg.SendVoid(_session, Sel.Get("enumerateDraggingItemsWithOptions:forView:classes:searchOptions:usingBlock:"), 0, 0, classes, options, block.Handle);
        }
        finally
        {
            handle.Free();
        }
    }

    private sealed class ImageState
    {
        public required MacDragSession Session;
        public required Bitmap Image;
    }

    [UnmanagedCallersOnly]
    private static void SetImageOfItem(nint block, nint item, nint index, byte* stop)
    {
        try
        {
            var state = (ImageState)GCHandle.FromIntPtr(NativeBlock.GetContext(block)).Target!;
            // The image goes on the first item, as the start's did; the rest keep showing nothing.
            if (index == 0) state.Session.SetFrame(item, state.Image);
            *stop = 1;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    /// <summary>What the drag allows a drop to do outside the app (<c>NSDraggingContextOutsideApplication</c>, 0) or within it.</summary>
    public nuint Mask(nint context) => MacDragging.Mask(context == 0 ? Start.Allowed : Start.AllowedWithin);

    /// <summary>The drag ended, the destination having done <paramref name="operation"/>: the app hears it in posted work.</summary>
    public void Ended(nuint operation)
    {
        if (IsEnded) return;
        IsEnded = true;
        if (Current == this) Current = null;
        if (_session != 0) ObjCRuntime.objc_release(_session);
        _session = 0;
        var effect = MacDragging.Effect(operation);
        _dispatcher.Post(() => _completion.TrySetResult(effect));
    }

    /// <summary>The drag under way that AppKit's <paramref name="session"/> is, if this app started it.</summary>
    public static MacDragSession? Of(nint session) => Current is { } current && current._session == session ? current : null;
}
