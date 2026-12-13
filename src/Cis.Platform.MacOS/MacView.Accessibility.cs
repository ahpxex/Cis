using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// The view's accessibility: the content view is ignored by AppKit (as a plain <c>NSView</c> is), and the handler's
/// top-level nodes are its accessibility children, each an element made by the <see cref="AccessibilityBridge"/>.
/// </summary>
/// <remarks>
/// The bridge exists from AppKit's first question on: until assistive technology (or anything reading accessibility)
/// asks, the handler's notices are dropped and nothing is made.
/// </remarks>
internal sealed partial class MacView : IAccessibilityHost
{
    private AccessibilityBridge? _accessibility;

    /// <summary>The bridge, made on AppKit's first question.</summary>
    internal AccessibilityBridge Accessibility => _accessibility ??= new AccessibilityBridge(this);

    public void NotifyAccessibilityChanged(IAccessibilityNode? node, AccessibilityChanges changes)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_accessibility is not { } bridge) return;
        using var pool = AutoreleasePool.Push();
        bridge.Notify(node, changes);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <c>NSAccessibilityAnnouncementRequestedNotification</c> from the app, the message and its priority (medium for a
    /// polite one, high for an assertive one) in the notice's user info; dropped until AppKit has asked the view about its
    /// accessibility, as the tree's notices are.
    /// </remarks>
    public unsafe void Announce(string message, AnnouncementPriority priority)
    {
        ArgumentNullException.ThrowIfNull(message);
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_accessibility is null || message.Length == 0) return;
        using var pool = AutoreleasePool.Push();
        var keys = stackalloc nint[2];
        var values = stackalloc nint[2];
        keys[0] = Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSAccessibilityAnnouncementKey");
        values[0] = NSString.Create(message);
        keys[1] = Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSAccessibilityPriorityKey");
        // NSAccessibilityPriorityMedium and NSAccessibilityPriorityHigh.
        values[1] = Msg.Send(ObjCRuntime.GetClass("NSNumber"), Sel.Get("numberWithInteger:"), priority == AnnouncementPriority.Assertive ? 90 : 50);
        var info = CoreFoundation.CFDictionaryCreate(0, keys, values, 2, CoreFoundation.TypeDictionaryKeyCallBacks, CoreFoundation.TypeDictionaryValueCallBacks);
        try
        {
            Native.NSAccessibilityPostNotificationWithUserInfo(Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication")),
                Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSAccessibilityAnnouncementRequestedNotification"), info);
        }
        finally
        {
            CoreFoundation.CFRelease(info);
        }
    }

    /// <summary>The view is closing: its elements answer with nothing from now on.</summary>
    private void EndAccessibility()
    {
        _accessibility?.Clear();
        _accessibility = null;
    }

    // ---- what AppKit asks the view -------------------------------------------------------------------------------

    /// <summary><c>accessibilityChildren</c> of the view: the top-level nodes' elements (autoreleased), or 0 for none.</summary>
    internal nint AccessibilityChildren() => _closed ? 0 : Accessibility.ChildrenOf(null);

    /// <summary><c>accessibilityHitTest:</c> at a point on the screen: the deepest node's element there, or 0.</summary>
    internal nint AccessibilityHitTest(CGPoint screen) => _closed ? 0 : Accessibility.HitTest(screen);

    /// <summary><c>accessibilityFocusedUIElement</c>: the focused node's element, or 0.</summary>
    internal nint AccessibilityFocused() => _closed ? 0 : Accessibility.Focused();

    // ---- IAccessibilityHost ------------------------------------------------------------------------------------

    bool IAccessibilityHost.IsOpen => !_closed && !_platform.Failed;

    IAccessibilityTree? IAccessibilityHost.Tree => _handler.Accessibility;

    nint IAccessibilityHost.WindowElement => _window;

    nint IAccessibilityHost.TopLevelParent => Native.NSAccessibilityUnignoredAncestor(_view);

    CGRect IAccessibilityHost.ToScreen(Rect rect)
    {
        var inWindow = Msg.SendRect(_view, Sel.Get("convertRect:toView:"), new CGRect(rect.X, rect.Y, rect.Width, rect.Height), 0);
        return Msg.SendRect(_window, Sel.Get("convertRectToScreen:"), inWindow);
    }

    Point IAccessibilityHost.FromScreen(CGPoint point)
    {
        var inWindow = Msg.SendPoint(_window, Sel.Get("convertPointFromScreen:"), point);
        var inView = Msg.SendPoint(_view, Sel.Get("convertPoint:fromView:"), inWindow, 0);
        return new Point((float)inView.X, (float)inView.Y);
    }

    nint IAccessibilityHost.CreateElement(AccessibilityPeer peer) => AccessibilityElements.Class.CreateInstance(peer);

    void IAccessibilityHost.ReleaseElement(nint element)
    {
        AccessibilityElements.Class.ClearPeer(element);
        ObjCRuntime.objc_release(element);
    }

    void IAccessibilityHost.Post(nint element, AccessibilityNotification notification) =>
        Native.NSAccessibilityPostNotification(element == 0 ? _view : element,
            Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.NotificationConstant(notification)));
}
