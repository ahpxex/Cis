using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>The clipboard as an <c>NSPasteboard</c>: the general pasteboard, or a private one in tests.</summary>
internal sealed class MacClipboard : IClipboard, IDisposable
{
    private nint _pasteboard;

    /// <param name="pasteboard">An <c>NSPasteboard</c>; retained.</param>
    public MacClipboard(nint pasteboard) => _pasteboard = ObjCRuntime.objc_retain(pasteboard);

    public static MacClipboard General()
    {
        Frameworks.EnsureAppKitLoaded();
        return new MacClipboard(Msg.Send(ObjCRuntime.GetClass("NSPasteboard"), Sel.Get("generalPasteboard")));
    }

    private static nint StringType => Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSPasteboardTypeString");

    /// <inheritdoc/>
    /// <remarks>The pasteboard server answers synchronously and quickly, so the task is already complete.</remarks>
    public Task<string?> GetTextAsync()
    {
        using var pool = AutoreleasePool.Push();
        var text = Msg.Send(_pasteboard, Sel.Get("stringForType:"), StringType);
        return Task.FromResult(text == 0 ? null : NSString.ToManaged(text));
    }

    public void SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        using var pool = AutoreleasePool.Push();
        Msg.Send(_pasteboard, Sel.Get("clearContents"));
        if (!Msg.SendBool(_pasteboard, Sel.Get("setString:forType:"), NSString.Create(text), StringType))
            throw new InvalidOperationException("The pasteboard refused the text.");
    }

    public void Dispose()
    {
        if (_pasteboard != 0) ObjCRuntime.objc_release(_pasteboard);
        _pasteboard = 0;
    }
}
