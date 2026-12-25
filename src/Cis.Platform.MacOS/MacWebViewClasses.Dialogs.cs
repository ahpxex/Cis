using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

// The questions of a page's that wait for the user; apart from the rest because an async method can't be in unsafe code.
internal static partial class MacWebViewClasses
{
    // The page waits, stopped in its script, until the block is called: kept until the user answered.
    private static async Task AskAsync(MacWebView? peer, nint message, nint done, bool isConfirm)
    {
        var kept = BlockInvoke.Keep(done);
        var agreed = false;
        try
        {
            if (peer is not null) agreed = await peer.AskAsync(NSString.ToManaged(message), isConfirm);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        if (isConfirm) BlockInvoke.Call(kept, agreed);
        else BlockInvoke.Call(kept);
        BlockInvoke.Release(kept);
    }

    private static async Task PickFilesAsync(MacWebView? peer, bool multiple, nint done)
    {
        var kept = BlockInvoke.Keep(done);
        IReadOnlyList<PickedFile> files = [];
        try
        {
            if (peer is not null) files = await peer.PickFilesAsync(multiple);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        using var pool = AutoreleasePool.Push();
        nint urls = 0;
        if (files.Count > 0)
        {
            urls = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("arrayWithCapacity:"), files.Count);
            foreach (var file in files)
            {
                if (file.Path is { } path) Msg.SendVoid(urls, Sel.Get("addObject:"), MacPlatform.FileUrl(path));
            }
        }
        BlockInvoke.Call(kept, urls);
        BlockInvoke.Release(kept);
    }
}
