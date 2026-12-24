using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// The pictures the Finder shows files by (<see cref="IFileImages"/>): <c>NSWorkspace</c>'s icons, Quick Look's
/// thumbnails (<c>QLThumbnailGenerator</c>) and its panel (<c>QLPreviewPanel</c>).
/// </summary>
/// <remarks>
/// The panel asks the responder chain who gives it its files, and takes the first who says it does: no view or window of
/// Cis's does, so it comes to the application delegate, the chain's end (<see cref="CocoaClasses"/>), which answers from
/// here while there are files to show. The user closing the panel leaves them, for the panel's fading out.
/// </remarks>
internal sealed unsafe class MacFileImages(MacPlatform platform) : IFileImages
{
    // QLThumbnailGenerationRequest.h: QLThumbnailGenerationRequestRepresentationTypeThumbnail.
    private const nint RepresentationThumbnail = 1 << 2;

    // The files previewed: an NSArray of their NSURLs (+1 reference), 0 for none.
    private nint _previewed;

    /// <remarks>
    /// The image is found on the UI thread, where AppKit keeps its icons, and its picture of the size nearest drawn there:
    /// under a millisecond for an icon the system has seen.
    /// </remarks>
    public Task<Bitmap?> GetIconAsync(string path, int pixels)
    {
        IFileImages.Check(path, pixels);
        platform.Dispatcher.VerifyAccess();
        return Task.FromResult(IconOf(path, pixels));
    }

    internal static Bitmap? IconOf(string path, int pixels)
    {
        // For nothing there, NSWorkspace gives the icon of a blank document.
        if (!System.IO.Path.Exists(path)) return null;
        using var pool = AutoreleasePool.Push();
        var workspace = Msg.Send(ObjCRuntime.GetClass("NSWorkspace"), Sel.Get("sharedWorkspace"));
        var icon = Msg.Send(workspace, Sel.Get("iconForFile:"), NSString.Create(path));
        if (icon == 0) return null;
        var rect = new CGRect(0, 0, pixels, pixels);
        var image = Msg.Send(icon, Sel.Get("CGImageForProposedRect:context:hints:"), (void*)&rect, 0, 0);
        return image == 0 ? null : Images.BitmapOf(image, pixels, pixels);
    }

    public Task<Bitmap?> GetThumbnailAsync(string path, int pixels)
    {
        IFileImages.Check(path, pixels);
        platform.Dispatcher.VerifyAccess();
        return platform.Dispatcher.Complete(ThumbnailOf(path, pixels));
    }

    internal static Task<Bitmap?> ThumbnailOf(string path, int pixels)
    {
        // A folder has no picture of its own; Quick Look would give its icon.
        if (!File.Exists(path)) return Task.FromResult<Bitmap?>(null);
        Frameworks.EnsureQuickLookThumbnailingLoaded();
        using var pool = AutoreleasePool.Push();
        var request = Msg.Send(ObjCRuntime.GetClass("QLThumbnailGenerationRequest"), Sel.Get("alloc"));
        request = ((delegate* unmanaged<nint, nint, nint, CGSize, double, nint, nint>)Msg.Handle)(request,
            Sel.Get("initWithFileAtURL:size:scale:representationTypes:"), MacPlatform.FileUrl(path), new CGSize(pixels, pixels), 1, RepresentationThumbnail);
        var result = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, nint, void>)&ThumbnailMade, result);
        try
        {
            var generator = Msg.Send(ObjCRuntime.GetClass("QLThumbnailGenerator"), Sel.Get("sharedGenerator"));
            Msg.SendVoid(generator, Sel.Get("generateBestRepresentationForRequest:completionHandler:"), request, block);
        }
        finally
        {
            EscapingBlock.Release(block);
            ObjCRuntime.objc_release(request);
        }
        return result.Task;
    }

    /// <summary>Quick Look made the thumbnail or couldn't, on a queue of its own.</summary>
    [UnmanagedCallersOnly]
    private static void ThumbnailMade(nint block, nint representation, nint error)
    {
        TaskCompletionSource<Bitmap?>? result = null;
        try
        {
            result = (TaskCompletionSource<Bitmap?>)EscapingBlock.GetTarget(block);
            using var pool = AutoreleasePool.Push();
            var image = representation == 0 ? 0 : Msg.Send(representation, Sel.Get("CGImage"));
            result.TrySetResult(image == 0 ? null : Images.BitmapOf(image));
        }
        catch (Exception ex)
        {
            if (result is null) MacPlatform.ReportFailure(ex);
            else result.TrySetException(ex);
        }
    }

    public bool CanShowPreview => true;

    public bool ShowPreview(IReadOnlyList<string> paths)
    {
        var files = IFileImages.CheckPreview(paths);
        platform.Dispatcher.VerifyAccess();
        if (files.Count == 0) return false;
        Frameworks.EnsureQuickLookUILoaded();
        using var pool = AutoreleasePool.Push();
        var urls = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
        foreach (var file in files) Msg.SendVoid(urls, Sel.Get("addObject:"), MacPlatform.FileUrl(file));
        SetPreviewed(ObjCRuntime.objc_retain(urls));
        var panel = Panel;
        if (Msg.SendBool(panel, Sel.Get("isVisible")) && Msg.Send(panel, Sel.Get("dataSource")) == platform.DelegateHandle)
        {
            Msg.SendVoid(panel, Sel.Get("reloadData"));
            Msg.SendVoid(panel, Sel.Get("setCurrentPreviewItemIndex:"), 0);
        }
        Msg.SendVoid(panel, Sel.Get("makeKeyAndOrderFront:"), 0);
        // Not found by the panel yet where no window of the app's is key to start the chain from.
        if (Msg.Send(panel, Sel.Get("currentController")) == 0) Msg.SendVoid(panel, Sel.Get("updateController"));
        return true;
    }

    public void ClosePreview()
    {
        platform.Dispatcher.VerifyAccess();
        if (_previewed == 0) return;
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(Panel, Sel.Get("orderOut:"), 0);
        SetPreviewed(0);
    }

    /// <summary>The app's one panel, made on first use.</summary>
    internal static nint Panel => Msg.Send(ObjCRuntime.GetClass("QLPreviewPanel"), Sel.Get("sharedPreviewPanel"));

    /// <summary>How many files the panel shows; it asks for each with <see cref="PreviewAt"/>.</summary>
    internal nint PreviewCount => _previewed == 0 ? 0 : Msg.Send(_previewed, Sel.Get("count"));

    /// <summary>The <c>NSURL</c> of the file at <paramref name="index"/>, itself a <c>QLPreviewItem</c>.</summary>
    internal nint PreviewAt(nint index) => index >= 0 && index < PreviewCount ? Msg.Send(_previewed, Sel.Get("objectAtIndex:"), index) : 0;

    internal bool HasPreviews => _previewed != 0;

    private void SetPreviewed(nint urls)
    {
        // The panel may still be asking about those before in this turn of the run loop.
        if (_previewed != 0) platform.ReleaseLater(_previewed);
        _previewed = urls;
    }
}
