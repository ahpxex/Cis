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

    internal bool IsClosed => _closed;

    /// <summary>The bridge, made on AppKit's first question.</summary>
    internal AccessibilityBridge Accessibility => _accessibility ??= new AccessibilityBridge(this);

    public void NotifyAccessibilityChanged(IAccessibilityNode? node, AccessibilityChanges changes)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_accessibility is not { } bridge) return;
        using var pool = AutoreleasePool.Push();
        bridge.Notify(node, changes);
    }

    /// <summary>The view is closing: its elements answer with nothing from now on.</summary>
    private void EndAccessibility()
    {
        _accessibility?.Clear();
        _accessibility = null;
    }

    // ---- what AppKit asks the view -------------------------------------------------------------------------------

    /// <summary><c>accessibilityChildren</c> of the view: the top-level nodes' elements (autoreleased), or 0 for none.</summary>
    internal nint AccessibilityChildren()
    {
        if (_closed || _handler.Accessibility is not { } tree) return 0;
        var nodes = new List<IAccessibilityNode>();
        tree.GetChildren(nodes);
        return ElementArray(nodes);
    }

    /// <summary><c>accessibilityHitTest:</c> at a point on the screen: the deepest node's element there, or 0.</summary>
    internal nint AccessibilityHitTest(CGPoint screen)
    {
        if (_closed || _handler.Accessibility is not { } tree) return 0;
        return Accessibility.ElementOf(tree.NodeAt(FromScreen(screen)));
    }

    /// <summary><c>accessibilityFocusedUIElement</c>: the focused node's element, or 0.</summary>
    internal nint AccessibilityFocused()
    {
        if (_closed || _handler.Accessibility is not { } tree) return 0;
        return Accessibility.ElementOf(tree.Focused);
    }

    // ---- what elements ask -----------------------------------------------------------------------------------------

    /// <summary>The element of the node's parent, or for a top-level node the view's nearest ancestor AppKit doesn't ignore.</summary>
    internal nint AccessibilityParentOf(IAccessibilityNode node) =>
        node.Parent is { } parent ? Accessibility.ElementOf(parent) : Native.NSAccessibilityUnignoredAncestor(_view);

    internal nint AccessibilityChildrenOf(IAccessibilityNode node)
    {
        var nodes = new List<IAccessibilityNode>();
        node.GetChildren(nodes);
        return ElementArray(nodes);
    }

    private nint ElementArray(List<IAccessibilityNode> nodes)
    {
        var array = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("arrayWithCapacity:"), nodes.Count);
        var bridge = Accessibility;
        foreach (var node in nodes)
        {
            if (bridge.ElementOf(node) is var element && element != 0) Msg.SendVoid(array, Sel.Get("addObject:"), element);
        }
        return array;
    }

    /// <summary>A rectangle in the view (y down) on the screen (AppKit's, y up).</summary>
    internal CGRect ToScreen(Rect rect)
    {
        var inWindow = Msg.SendRect(_view, Sel.Get("convertRect:toView:"), new CGRect(rect.X, rect.Y, rect.Width, rect.Height), 0);
        return Msg.SendRect(_window, Sel.Get("convertRectToScreen:"), inWindow);
    }

    /// <summary>A point on the screen in the view.</summary>
    internal Point FromScreen(CGPoint screen)
    {
        var inWindow = Msg.SendPoint(_window, Sel.Get("convertPointFromScreen:"), screen);
        var inView = Msg.SendPoint(_view, Sel.Get("convertPoint:fromView:"), inWindow, 0);
        return new Point((float)inView.X, (float)inView.Y);
    }

    // ---- IAccessibilityHost ------------------------------------------------------------------------------------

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
