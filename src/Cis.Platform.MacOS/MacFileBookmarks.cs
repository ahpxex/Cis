using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// Security-scoped bookmarks (<see cref="IFileBookmarks"/>): <c>-[NSURL bookmarkDataWithOptions:…]</c> with
/// <c>NSURLBookmarkCreationWithSecurityScope</c>, resolved with <c>NSURLBookmarkResolutionWithSecurityScope</c>, and
/// access between <c>startAccessingSecurityScopedResource</c> and its stop. Outside the sandbox the scope grants
/// nothing more, and the bookmark still follows the item when it's moved or renamed.
/// </summary>
/// <remarks>NSURL's bookmark methods are safe on any thread; each call drains its own autorelease pool.</remarks>
internal sealed unsafe class MacFileBookmarks : IFileBookmarks
{
    // NSURL.h: NSURLBookmarkCreationWithSecurityScope.
    private const nint CreationWithSecurityScope = 1 << 11;

    // NSURL.h: NSURLBookmarkResolutionWithoutUI | NSURLBookmarkResolutionWithoutMounting | NSURLBookmarkResolutionWithSecurityScope.
    // Without UI: resolving never asks the user anything; without mounting: a volume that's gone resolves to null
    // rather than the system trying to mount a server.
    private const nint ResolutionOptions = (1 << 8) | (1 << 9) | (1 << 10);

    /// <inheritdoc/>
    public byte[] Create(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException($"\"{path}\" is not a full path.", nameof(path));
        using var pool = AutoreleasePool.Push();
        nint error = 0;
        var data = Msg.Send(MacPlatform.FileUrl(path), Sel.Get("bookmarkDataWithOptions:includingResourceValuesForKeys:relativeToURL:error:"),
            CreationWithSecurityScope, 0, 0, (nint)(&error));
        if (data != 0) return NSData.ToArray(data);
        var description = error == 0 ? "no reason given" : NSString.ToManaged(Msg.Send(error, Sel.Get("localizedDescription")));
        throw new IOException($"The system made no bookmark of \"{path}\": {description}");
    }

    /// <inheritdoc/>
    public BookmarkAccess? Resolve(byte[] bookmark)
    {
        ArgumentNullException.ThrowIfNull(bookmark);
        if (bookmark.Length == 0) return null;
        using var pool = AutoreleasePool.Push();
        byte stale = 0;
        nint error = 0;
        var url = Msg.Send(ObjCRuntime.GetClass("NSURL"), Sel.Get("URLByResolvingBookmarkData:options:relativeToURL:bookmarkDataIsStale:error:"),
            NSData.Create(bookmark), ResolutionOptions, 0, (nint)(&stale), (nint)(&error));
        if (MacFilePanel.PathOf(url) is not { } path) return null;
        if (!Msg.SendBool(url, Sel.Get("startAccessingSecurityScopedResource"))) return new BookmarkAccess(path, stale != 0, null);
        // Kept until the access ends: the stop goes to the URL the start went to.
        var held = ObjCRuntime.objc_retain(url);
        return new BookmarkAccess(path, stale != 0, () => Stop(held));
    }

    private static void Stop(nint url)
    {
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(url, Sel.Get("stopAccessingSecurityScopedResource"));
        ObjCRuntime.objc_release(url);
    }
}
