using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// The Objective-C classes the backend defines at runtime: the content view of every window (also its window
/// delegate and display link target) and the application delegate. Their methods forward to the managed peer and
/// never let an exception cross into AppKit: it goes to <see cref="MacPlatform.ReportFailure"/>, and
/// <see cref="MacPlatform.Run"/> rethrows it. Once the application failed, they find no peer (and do what they do
/// without one), but for <c>windowWillClose:</c>, which closes the view and tells its handler.
/// </summary>
internal static unsafe class CocoaClasses
{
    private static readonly Lazy<ObjCClass> s_view = new(RegisterView);
    private static readonly Lazy<ObjCClass> s_statusView = new(RegisterStatusView);
    private static readonly Lazy<ObjCClass> s_appDelegate = new(RegisterAppDelegate);
    private static readonly Lazy<ObjCClass> s_window = new(() => RegisterWindow("CisWindow", "NSWindow"));
    private static readonly Lazy<ObjCClass> s_panel = new(() => RegisterWindow("CisPanel", "NSPanel"));

    /// <summary>
    /// <c>CisWindow</c>: the <c>NSWindow</c> of a standard window, whose peer is its <see cref="MacView"/>: it takes the
    /// keyboard and becomes main as its view says, borderless as well (a plain one without a title bar takes neither).
    /// </summary>
    public static ObjCClass Window => s_window.Value;

    /// <summary><c>CisPanel</c>: the <c>NSPanel</c> of a panel (<see cref="WindowKind"/>), as <see cref="Window"/> is.</summary>
    public static ObjCClass Panel => s_panel.Value;

    /// <summary><c>CisView</c>: an <c>NSView</c> subclass whose peer is a <see cref="MacView"/>.</summary>
    public static ObjCClass View => s_view.Value;

    /// <summary><c>CisStatusView</c>: the view over a status item's button, whose peer is its <see cref="MacStatusItem"/>.</summary>
    public static ObjCClass StatusView => s_statusView.Value;

    /// <summary><c>CisAppDelegate</c>: the <c>NSApplicationDelegate</c>, whose peer is the <see cref="MacPlatform"/>.</summary>
    public static ObjCClass AppDelegate => s_appDelegate.Value;

    private const string Void = "v@:";
    private const string VoidObject = "v@:@";
    private const string Bool = "c@:";
    private const string BoolObject = "c@:@";

    private static ObjCClass RegisterView()
    {
        Frameworks.EnsureAppKitLoaded();
        var builder = new ObjCClassBuilder("CisView", "NSView")
            .AddProtocol("NSWindowDelegate")
            .AddMethod("isFlipped", (nint)(delegate* unmanaged<nint, nint, byte>)&Yes, Bool)
            .AddMethod("isOpaque", (nint)(delegate* unmanaged<nint, nint, byte>)&IsOpaque, Bool)
            .AddMethod("acceptsFirstResponder", (nint)(delegate* unmanaged<nint, nint, byte>)&AcceptsFirstResponder, Bool)
            .AddMethod("acceptsFirstMouse:", (nint)(delegate* unmanaged<nint, nint, nint, byte>)&YesForObject, BoolObject)
            .AddMethod("mouseDown:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&MouseDown, VoidObject)
            .AddMethod("rightMouseDown:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&MouseDown, VoidObject)
            .AddMethod("otherMouseDown:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&MouseDown, VoidObject)
            .AddMethod("mouseUp:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&MouseUp, VoidObject)
            .AddMethod("rightMouseUp:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&MouseUp, VoidObject)
            .AddMethod("otherMouseUp:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&MouseUp, VoidObject)
            .AddMethod("mouseMoved:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&MouseMoved, VoidObject)
            .AddMethod("mouseDragged:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&MouseMoved, VoidObject)
            .AddMethod("rightMouseDragged:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&MouseMoved, VoidObject)
            .AddMethod("otherMouseDragged:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&MouseMoved, VoidObject)
            .AddMethod("mouseEntered:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&MouseEntered, VoidObject)
            .AddMethod("mouseExited:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&MouseExited, VoidObject)
            .AddMethod("cursorUpdate:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&CursorUpdate, VoidObject)
            .AddMethod("scrollWheel:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScrollWheel, VoidObject)
            .AddMethod("magnifyWithEvent:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Magnify, VoidObject)
            .AddMethod("rotateWithEvent:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Rotate, VoidObject)
            .AddMethod("quickLookWithEvent:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&QuickLook, VoidObject)
            .AddMethod("keyDown:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&KeyDown, VoidObject)
            .AddMethod("keyUp:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&KeyUp, VoidObject)
            .AddMethod("flagsChanged:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&FlagsChanged, VoidObject)
            .AddMethod("updateTrackingAreas", (nint)(delegate* unmanaged<nint, nint, void>)&UpdateTrackingAreas, Void)
            .AddMethod("setFrameSize:", (nint)(delegate* unmanaged<nint, nint, CGSize, void>)&SetFrameSize, "v@:" + TypeEncodings.CGSize)
            .AddMethod("viewDidChangeBackingProperties", (nint)(delegate* unmanaged<nint, nint, void>)&BackingChanged, Void)
            .AddMethod("viewWillStartLiveResize", (nint)(delegate* unmanaged<nint, nint, void>)&LiveResizeStarted, Void)
            .AddMethod("viewDidEndLiveResize", (nint)(delegate* unmanaged<nint, nint, void>)&LiveResizeEnded, Void)
            .AddMethod("windowShouldClose:", (nint)(delegate* unmanaged<nint, nint, nint, byte>)&WindowShouldClose, BoolObject)
            .AddMethod("windowWillClose:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&WindowWillClose, VoidObject)
            .AddMethod("windowDidChangeOcclusionState:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&OcclusionChanged, VoidObject)
            .AddMethod("windowDidBecomeKey:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&BecameKey, VoidObject)
            .AddMethod("windowDidResignKey:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ResignedKey, VoidObject)
            .AddMethod("windowDidMove:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&WindowMoved, VoidObject)
            .AddMethod("windowDidMiniaturize:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Miniaturized, VoidObject)
            .AddMethod("windowDidDeminiaturize:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Deminiaturized, VoidObject)
            .AddMethod("windowShouldZoom:toFrame:", (nint)(delegate* unmanaged<nint, nint, nint, CGRect, byte>)&ShouldZoom, BoolObject + TypeEncodings.CGRect)
            .AddMethod("windowWillEnterFullScreen:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&WillEnterFullScreen, VoidObject)
            .AddMethod("windowDidEnterFullScreen:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&DidEnterFullScreen, VoidObject)
            .AddMethod("windowDidFailToEnterFullScreen:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&DidFailToEnterFullScreen, VoidObject)
            .AddMethod("windowWillExitFullScreen:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&WillExitFullScreen, VoidObject)
            .AddMethod("windowDidExitFullScreen:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&DidExitFullScreen, VoidObject)
            .AddMethod("windowDidFailToExitFullScreen:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&DidFailToExitFullScreen, VoidObject)
            .AddMethod("window:willUseFullScreenPresentationOptions:", (nint)(delegate* unmanaged<nint, nint, nint, nuint, nuint>)&FullScreenPresentation, "Q@:@Q")
            .AddMethod("cisDisplayLinkFired:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&DisplayLinkFired, VoidObject)
            .AddMethod("cisFrameTimerFired:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&FrameTimerFired, VoidObject)
            .AddMethod("performKeyEquivalent:", (nint)(delegate* unmanaged<nint, nint, nint, byte>)&PerformKeyEquivalent, BoolObject)
            // Text input: the view is the client AppKit's input methods talk to.
            .AddProtocol("NSTextInputClient")
            .AddMethod("inputContext", (nint)(delegate* unmanaged<nint, nint, nint>)&InputContext, "@@:")
            .AddMethod("insertText:replacementRange:", (nint)(delegate* unmanaged<nint, nint, nint, NSRange, void>)&InsertText,
                "v@:@" + TypeEncodings.NSRange)
            .AddMethod("setMarkedText:selectedRange:replacementRange:",
                (nint)(delegate* unmanaged<nint, nint, nint, NSRange, NSRange, void>)&SetMarkedText, "v@:@" + TypeEncodings.NSRange + TypeEncodings.NSRange)
            .AddMethod("unmarkText", (nint)(delegate* unmanaged<nint, nint, void>)&UnmarkText, Void)
            .AddMethod("selectedRange", (nint)(delegate* unmanaged<nint, nint, NSRange>)&SelectedRange, TypeEncodings.NSRange + "@:")
            .AddMethod("markedRange", (nint)(delegate* unmanaged<nint, nint, NSRange>)&MarkedRange, TypeEncodings.NSRange + "@:")
            .AddMethod("hasMarkedText", (nint)(delegate* unmanaged<nint, nint, byte>)&HasMarkedText, Bool)
            .AddMethod("attributedSubstringForProposedRange:actualRange:",
                (nint)(delegate* unmanaged<nint, nint, NSRange, NSRange*, nint>)&AttributedSubstring, "@@:" + TypeEncodings.NSRange + "^" + TypeEncodings.NSRange)
            .AddMethod("validAttributesForMarkedText", (nint)(delegate* unmanaged<nint, nint, nint>)&ValidAttributes, "@@:")
            .AddMethod("firstRectForCharacterRange:actualRange:",
                (nint)(delegate* unmanaged<nint, nint, NSRange, NSRange*, CGRect>)&FirstRect, TypeEncodings.CGRect + "@:" + TypeEncodings.NSRange + "^" + TypeEncodings.NSRange)
            .AddMethod("characterIndexForPoint:", (nint)(delegate* unmanaged<nint, nint, CGPoint, nuint>)&CharacterIndex, "Q@:" + TypeEncodings.CGPoint)
            // Optional in the protocol, but AppKit asks for the first without checking once the view tells of a moved
            // selection (seen on macOS 26.6).
            .AddMethod("unionRectInVisibleSelectedRange", (nint)(delegate* unmanaged<nint, nint, CGRect>)&UnionRectInVisibleSelectedRange,
                TypeEncodings.CGRect + "@:")
            .AddMethod("documentVisibleRect", (nint)(delegate* unmanaged<nint, nint, CGRect>)&DocumentVisibleRect, TypeEncodings.CGRect + "@:")
            .AddMethod("doCommandBySelector:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&DoCommand, "v@::")
            .AddMethod("validateMenuItem:", (nint)(delegate* unmanaged<nint, nint, nint, byte>)&ValidateMenuItem, BoolObject)
            // Drags onto the view (NSDraggingDestination), of the kinds it registered.
            .AddMethod("draggingEntered:", (nint)(delegate* unmanaged<nint, nint, nint, nuint>)&DraggingUpdated, "Q@:@")
            .AddMethod("draggingUpdated:", (nint)(delegate* unmanaged<nint, nint, nint, nuint>)&DraggingUpdated, "Q@:@")
            .AddMethod("draggingExited:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&DraggingExited, VoidObject)
            .AddMethod("performDragOperation:", (nint)(delegate* unmanaged<nint, nint, nint, byte>)&PerformDragOperation, BoolObject)
            // Drags the app started (NSDraggingSource): what they allow, outside the app and within it, and how they ended.
            .AddMethod("draggingSession:sourceOperationMaskForDraggingContext:",
                (nint)(delegate* unmanaged<nint, nint, nint, nint, nuint>)&DragSourceMask, "Q@:@q")
            .AddMethod("draggingSession:endedAtPoint:operation:",
                (nint)(delegate* unmanaged<nint, nint, nint, CGPoint, nuint, void>)&DragEnded, "v@:@" + TypeEncodings.CGPoint + "Q")
            // The share menu's delegate (NSSharingServicePickerDelegate): the service chosen, or nil once it was dismissed.
            .AddMethod("sharingServicePicker:didChooseSharingService:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&ShareServiceChosen, "v@:@@")
            // The Services menu (NSServicesMenuRequestor), served from the editable's selection.
            .AddMethod("validRequestorForSendType:returnType:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint>)&ValidRequestor, "@@:@@")
            .AddMethod("writeSelectionToPasteboard:types:", (nint)(delegate* unmanaged<nint, nint, nint, nint, byte>)&WriteSelection, "c@:@@")
            .AddMethod("readSelectionFromPasteboard:", (nint)(delegate* unmanaged<nint, nint, nint, byte>)&ReadSelection, BoolObject)
            // Accessibility: the handler's nodes are the view's children (the view itself is ignored, as an NSView is).
            .AddMethod("accessibilityChildren", (nint)(delegate* unmanaged<nint, nint, nint>)&AccessibilityChildren, "@@:")
            .AddMethod("accessibilityHitTest:", (nint)(delegate* unmanaged<nint, nint, CGPoint, nint>)&AccessibilityHitTest, "@@:" + TypeEncodings.CGPoint)
            .AddMethod("accessibilityFocusedUIElement", (nint)(delegate* unmanaged<nint, nint, nint>)&AccessibilityFocused, "@@:");
        // The Edit menu's actions reach the first responder: the editable's commands.
        foreach (var (action, _) in TextInputSelectors.EditActions)
        {
            builder.AddMethod(action, (nint)(delegate* unmanaged<nint, nint, nint, void>)&EditAction, VoidObject);
        }
        return builder.Register();
    }

    private static ObjCClass RegisterStatusView()
    {
        Frameworks.EnsureAppKitLoaded();
        return new ObjCClassBuilder("CisStatusView", "NSView")
            .AddMethod("isFlipped", (nint)(delegate* unmanaged<nint, nint, byte>)&Yes, Bool)
            .AddMethod("acceptsFirstMouse:", (nint)(delegate* unmanaged<nint, nint, nint, byte>)&YesForObject, BoolObject)
            .AddMethod("hitTest:", (nint)(delegate* unmanaged<nint, nint, CGPoint, nint>)&StatusHitTest, "@@:" + TypeEncodings.CGPoint)
            .AddMethod("mouseDown:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&StatusMouseDown, VoidObject)
            .AddMethod("mouseUp:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&StatusMouseUp, VoidObject)
            .AddMethod("rightMouseDown:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&StatusMouseDown, VoidObject)
            .AddMethod("rightMouseUp:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&StatusMouseUp, VoidObject)
            .AddMethod("otherMouseDown:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&StatusMouseDown, VoidObject)
            .AddMethod("otherMouseUp:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&StatusMouseUp, VoidObject)
            .AddMethod("draggingEntered:", (nint)(delegate* unmanaged<nint, nint, nint, nuint>)&StatusDraggingUpdated, "Q@:@")
            .AddMethod("draggingUpdated:", (nint)(delegate* unmanaged<nint, nint, nint, nuint>)&StatusDraggingUpdated, "Q@:@")
            .AddMethod("draggingExited:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&StatusDraggingExited, VoidObject)
            .AddMethod("performDragOperation:", (nint)(delegate* unmanaged<nint, nint, nint, byte>)&StatusPerformDrag, BoolObject)
            .Register();
    }

    private static MacStatusItem? StatusPeer(nint self) => StatusView.GetPeer<MacStatusItem>(self) is { Failed: false } peer ? peer : null;

    /// <summary>The view itself for a point over it while it takes the mouse; nothing otherwise, which leaves it to the button.</summary>
    [UnmanagedCallersOnly]
    private static nint StatusHitTest(nint self, nint cmd, CGPoint point)
    {
        try
        {
            if (StatusPeer(self) is not { TakesMouse: true }) return 0;
            var frame = Msg.SendRect(self, Sel.Get("frame"));
            return point.X >= frame.X && point.Y >= frame.Y && point.X < frame.X + frame.Width && point.Y < frame.Y + frame.Height ? self : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void StatusMouseDown(nint self, nint cmd, nint e) => StatusMouse(self, e, down: true);

    [UnmanagedCallersOnly]
    private static void StatusMouseUp(nint self, nint cmd, nint e) => StatusMouse(self, e, down: false);

    private static void StatusMouse(nint self, nint e, bool down)
    {
        try
        {
            var button = EventTranslation.Button(Msg.Send(e, Sel.Get("type")), Msg.Send(e, Sel.Get("buttonNumber")));
            if (button is PointerButtons.Primary or PointerButtons.Secondary or PointerButtons.Middle) StatusPeer(self)?.OnMouse(e, button, down);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static nuint StatusDraggingUpdated(nint self, nint cmd, nint info)
    {
        try
        {
            return StatusPeer(self)?.DropTarget?.Over(info) ?? MacDragging.OperationNone;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return MacDragging.OperationNone;
        }
    }

    [UnmanagedCallersOnly]
    private static void StatusDraggingExited(nint self, nint cmd, nint info)
    {
        try
        {
            StatusPeer(self)?.DropTarget?.Exited(info);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static byte StatusPerformDrag(nint self, nint cmd, nint info)
    {
        try
        {
            return StatusPeer(self)?.DropTarget?.Drop(info) == true ? (byte)1 : (byte)0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    private static ObjCClass RegisterWindow(string name, string superclass)
    {
        Frameworks.EnsureAppKitLoaded();
        return new ObjCClassBuilder(name, superclass)
            .AddMethod("canBecomeKeyWindow", (nint)(delegate* unmanaged<nint, nint, byte>)&CanBecomeKey, Bool)
            .AddMethod("canBecomeMainWindow", (nint)(delegate* unmanaged<nint, nint, byte>)&CanBecomeMain, Bool)
            // How WebKit comes to a page's first or last stop, and goes on past them.
            .AddMethod("keyViewSelectionDirection", (nint)(delegate* unmanaged<nint, nint, nint>)&KeyViewDirection, "Q@:")
            .AddMethod("selectKeyViewFollowingView:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&SelectFollowing, VoidObject)
            .AddMethod("selectKeyViewPrecedingView:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&SelectPreceding, VoidObject)
            .Register();
    }

    private static nint WindowSuperClass(nint self) => (ObjCRuntime.object_getClass(self) == Panel.Handle ? Panel : Window).SuperClass;

    [UnmanagedCallersOnly]
    private static nint KeyViewDirection(nint self, nint cmd)
    {
        try
        {
            if (WindowPeer(self)?.KeyViewDirection is { } direction) return direction;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        return Msg.SendSuper(self, WindowSuperClass(self), cmd);
    }

    [UnmanagedCallersOnly]
    private static void SelectFollowing(nint self, nint cmd, nint view) => LeaveKeyView(self, cmd, view, forward: true);

    [UnmanagedCallersOnly]
    private static void SelectPreceding(nint self, nint cmd, nint view) => LeaveKeyView(self, cmd, view, forward: false);

    private static void LeaveKeyView(nint self, nint cmd, nint view, bool forward)
    {
        try
        {
            if (WindowPeer(self)?.OnKeyViewLeaving(view, forward) == true) return;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        Msg.SendSuperVoid(self, WindowSuperClass(self), cmd, view);
    }

    /// <summary>The window's view, unless the application failed or the view closed.</summary>
    private static MacView? WindowPeer(nint self)
    {
        var cls = ObjCRuntime.object_getClass(self) == Panel.Handle ? Panel : Window;
        return cls.GetPeer<MacView>(self) is { Platform.Failed: false } peer ? peer : null;
    }

    [UnmanagedCallersOnly]
    private static byte AcceptsFirstResponder(nint self, nint cmd)
    {
        try
        {
            return ViewPeer(self) is { AcceptsFirstResponder: false } ? (byte)0 : (byte)1;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 1;
        }
    }

    [UnmanagedCallersOnly]
    private static byte CanBecomeKey(nint self, nint cmd)
    {
        try
        {
            return WindowPeer(self) is { CanBecomeKey: true } ? (byte)1 : (byte)0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static byte CanBecomeMain(nint self, nint cmd)
    {
        try
        {
            return WindowPeer(self) is { CanBecomeMain: true } ? (byte)1 : (byte)0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static byte IsOpaque(nint self, nint cmd)
    {
        try
        {
            // A see-through view: AppKit draws what is behind it.
            return ViewPeer(self) is { IsSeeThrough: true } ? (byte)0 : (byte)1;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 1;
        }
    }

    private static ObjCClass RegisterAppDelegate()
    {
        Frameworks.EnsureAppKitLoaded();
        var builder = new ObjCClassBuilder("CisAppDelegate", "NSObject");
        // What the system tells the app: delegate methods and the notifications the delegate observes alike.
        foreach (var selector in MacPlatform.SystemEventSelectors)
            builder.AddMethod(selector, (nint)(delegate* unmanaged<nint, nint, nint, void>)&SystemNotification, VoidObject);
        return builder
            .AddProtocol("NSApplicationDelegate")
            .AddMethod("applicationDidFinishLaunching:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&DidFinishLaunching, VoidObject)
            .AddMethod("applicationShouldTerminate:", (nint)(delegate* unmanaged<nint, nint, nint, nint>)&ShouldTerminate, "Q@:@")
            .AddMethod("cisQuit:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Quit, VoidObject)
            .AddMethod("cisAbout:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&About, VoidObject)
            // The app's menu commands and status items are targeted at the delegate.
            .AddMethod("cisMenuItemChosen:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&MenuItemChosen, VoidObject)
            .AddMethod("validateMenuItem:", (nint)(delegate* unmanaged<nint, nint, nint, byte>)&ValidateAppMenuItem, BoolObject)
            .AddMethod("cisStatusItemPressed:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&StatusItemPressed, VoidObject)
            .AddMethod("applicationDockMenu:", (nint)(delegate* unmanaged<nint, nint, nint, nint>)&DockMenu, "@@:@")
            .AddMethod("applicationShouldHandleReopen:hasVisibleWindows:", (nint)(delegate* unmanaged<nint, nint, nint, byte, byte>)&ShouldHandleReopen, "c@:@c")
            // Documents the system asks the app to open (the Finder, the Dock icon, Open With).
            .AddMethod("application:openURLs:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&OpenUrls, "v@:@@")
            .AddMethod("cisScreensSlept:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScreenNotification, VoidObject)
            .AddMethod("cisScreensWoke:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScreenNotification, VoidObject)
            .AddMethod("cisSessionResigned:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScreenNotification, VoidObject)
            .AddMethod("cisSessionActivated:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScreenNotification, VoidObject)
            .AddMethod("cisScreenLocked:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScreenNotification, VoidObject)
            .AddMethod("cisScreenUnlocked:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScreenNotification, VoidObject)
            .AddMethod("cisScrollerStyleChanged:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScrollerStyleChanged, VoidObject)
            .AddMethod("cisDisplayOptionsChanged:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&DisplayOptionsChanged, VoidObject)
            // The color and font panels' changes (their target is the delegate) and their closing.
            .AddMethod("cisColorChanged:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ColorChanged, VoidObject)
            .AddMethod("changeFont:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&FontChanged, VoidObject)
            .AddMethod("cisPanelWillClose:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&PanelWillClose, VoidObject)
            // Quick Look's panel, which asks the responder chain who controls it: its last link is the delegate.
            .AddMethod("acceptsPreviewPanelControl:", (nint)(delegate* unmanaged<nint, nint, nint, byte>)&AcceptsPreviewPanel, BoolObject)
            .AddMethod("beginPreviewPanelControl:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&BeginPreviewPanel, VoidObject)
            .AddMethod("endPreviewPanelControl:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&EndPreviewPanel, VoidObject)
            .AddMethod("numberOfPreviewItemsInPreviewPanel:", (nint)(delegate* unmanaged<nint, nint, nint, nint>)&PreviewItemCount, "q@:@")
            .AddMethod("previewPanel:previewItemAtIndex:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint>)&PreviewItem, "@@:@q")
            // Key-value observing of NSApp's effectiveAppearance, the only key path the delegate observes.
            .AddMethod("observeValueForKeyPath:ofObject:change:context:",
                (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)&ObservedValueChanged, "v@:@@@^v")
            .Register();
    }

    /// <summary>The view's peer, unless the application failed.</summary>
    private static MacView? ViewPeer(nint self) => View.GetPeer<MacView>(self) is { Platform.Failed: false } peer ? peer : null;

    /// <summary>The application delegate's peer, unless the application failed.</summary>
    private static MacPlatform? PlatformPeer(nint self) => AppDelegate.GetPeer<MacPlatform>(self) is { Failed: false } peer ? peer : null;

    // ---- view ----------------------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static byte Yes(nint self, nint cmd) => 1;

    [UnmanagedCallersOnly]
    private static byte YesForObject(nint self, nint cmd, nint arg) => 1;

    [UnmanagedCallersOnly]
    private static void MouseDown(nint self, nint cmd, nint e)
    {
        try
        {
            ViewPeer(self)?.OnMouseButton(e, down: true);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void MouseUp(nint self, nint cmd, nint e)
    {
        try
        {
            ViewPeer(self)?.OnMouseButton(e, down: false);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void MouseMoved(nint self, nint cmd, nint e)
    {
        try
        {
            ViewPeer(self)?.OnMouseMoved(e);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void MouseEntered(nint self, nint cmd, nint e)
    {
        try
        {
            ViewPeer(self)?.OnMouseEntered(e, entered: true);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void MouseExited(nint self, nint cmd, nint e)
    {
        try
        {
            ViewPeer(self)?.OnMouseEntered(e, entered: false);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void CursorUpdate(nint self, nint cmd, nint e)
    {
        try
        {
            ViewPeer(self)?.ShowCursor();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void ScrollWheel(nint self, nint cmd, nint e)
    {
        try
        {
            ViewPeer(self)?.OnScroll(e);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void Magnify(nint self, nint cmd, nint e)
    {
        try
        {
            ViewPeer(self)?.OnGesture(e, GestureKind.Magnify);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void QuickLook(nint self, nint cmd, nint e)
    {
        try
        {
            ViewPeer(self)?.OnLookUpGesture(e);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    // The view serves the service itself, or the responders after it may.
    [UnmanagedCallersOnly]
    private static nint ValidRequestor(nint self, nint cmd, nint sendType, nint returnType)
    {
        try
        {
            if (ViewPeer(self)?.ServesService(sendType, returnType) == true) return self;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
        return Msg.SendSuper(self, View.SuperClass, cmd, sendType, returnType);
    }

    [UnmanagedCallersOnly]
    private static byte WriteSelection(nint self, nint cmd, nint pasteboard, nint types)
    {
        try
        {
            return ViewPeer(self)?.WriteSelection(pasteboard, types) == true ? (byte)1 : (byte)0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static byte ReadSelection(nint self, nint cmd, nint pasteboard)
    {
        try
        {
            return ViewPeer(self)?.ReadSelection(pasteboard) == true ? (byte)1 : (byte)0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void Rotate(nint self, nint cmd, nint e)
    {
        try
        {
            ViewPeer(self)?.OnGesture(e, GestureKind.Rotate);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void KeyDown(nint self, nint cmd, nint e)
    {
        try
        {
            // The peer passes an unused key up the responder chain, where AppKit plays the alert sound if nothing
            // takes it.
            if (ViewPeer(self) is { } peer) peer.OnKeyDown(e);
            else Msg.SendSuperVoid(self, View.SuperClass, cmd, e);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static byte PerformKeyEquivalent(nint self, nint cmd, nint e)
    {
        try
        {
            if (ViewPeer(self)?.OnKeyEquivalent(e) == true) return 1;
            return Msg.SendSuperBool(self, View.SuperClass, cmd, e) ? (byte)1 : (byte)0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    // ---- text input ----------------------------------------------------------------------------------------
    // Each returns a harmless answer (nothing, NSNotFound, an empty rectangle) if the managed side fails.

    [UnmanagedCallersOnly]
    private static nint InputContext(nint self, nint cmd)
    {
        try
        {
            return ViewPeer(self)?.WantsInputContext == true ? Msg.SendSuper(self, View.SuperClass, cmd) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void InsertText(nint self, nint cmd, nint text, NSRange replacement)
    {
        try
        {
            ViewPeer(self)?.InsertText(text, replacement);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void SetMarkedText(nint self, nint cmd, nint text, NSRange selection, NSRange replacement)
    {
        try
        {
            ViewPeer(self)?.SetMarkedText(text, selection, replacement);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void UnmarkText(nint self, nint cmd)
    {
        try
        {
            ViewPeer(self)?.UnmarkText();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static NSRange SelectedRange(nint self, nint cmd)
    {
        try
        {
            return ViewPeer(self)?.SelectedRange() ?? NSRange.Empty;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return NSRange.Empty;
        }
    }

    [UnmanagedCallersOnly]
    private static NSRange MarkedRange(nint self, nint cmd)
    {
        try
        {
            return ViewPeer(self)?.MarkedRange() ?? NSRange.Empty;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return NSRange.Empty;
        }
    }

    [UnmanagedCallersOnly]
    private static byte HasMarkedText(nint self, nint cmd)
    {
        try
        {
            return ViewPeer(self)?.HasMarkedText() == true ? (byte)1 : (byte)0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint AttributedSubstring(nint self, nint cmd, NSRange range, NSRange* actual)
    {
        try
        {
            if (ViewPeer(self) is { } peer) return peer.AttributedSubstring(range, actual);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        if (actual != null) *actual = NSRange.Empty;
        return 0;
    }

    /// <summary>No attributes of marked text are drawn as the input method asks: the editable underlines it itself.</summary>
    [UnmanagedCallersOnly]
    private static nint ValidAttributes(nint self, nint cmd) => Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("array"));

    [UnmanagedCallersOnly]
    private static CGRect FirstRect(nint self, nint cmd, NSRange range, NSRange* actual)
    {
        try
        {
            if (ViewPeer(self) is { } peer) return peer.FirstRect(range, actual);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        if (actual != null) *actual = NSRange.Empty;
        return default;
    }

    [UnmanagedCallersOnly]
    private static CGRect UnionRectInVisibleSelectedRange(nint self, nint cmd)
    {
        try
        {
            if (ViewPeer(self) is { } peer) return peer.UnionRectInVisibleSelectedRange();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        return default;
    }

    [UnmanagedCallersOnly]
    private static CGRect DocumentVisibleRect(nint self, nint cmd)
    {
        try
        {
            if (ViewPeer(self) is { } peer) return peer.DocumentVisibleRect();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        return default;
    }

    [UnmanagedCallersOnly]
    private static nuint CharacterIndex(nint self, nint cmd, CGPoint point)
    {
        try
        {
            return ViewPeer(self)?.CharacterIndex(point) ?? NSRange.NotFound;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return NSRange.NotFound;
        }
    }

    [UnmanagedCallersOnly]
    private static void DoCommand(nint self, nint cmd, nint selector)
    {
        try
        {
            ViewPeer(self)?.DoCommand(selector);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void EditAction(nint self, nint cmd, nint sender)
    {
        try
        {
            if (EditCommand(cmd) is { } kind) ViewPeer(self)?.PerformEditAction(kind);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    // ---- drags in and out ----------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static nuint DraggingUpdated(nint self, nint cmd, nint info)
    {
        try
        {
            return ViewPeer(self)?.OnDragOver(info) ?? MacDragging.OperationNone;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return MacDragging.OperationNone;
        }
    }

    [UnmanagedCallersOnly]
    private static void DraggingExited(nint self, nint cmd, nint info)
    {
        try
        {
            ViewPeer(self)?.OnDragExited(info);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static byte PerformDragOperation(nint self, nint cmd, nint info)
    {
        try
        {
            return ViewPeer(self)?.OnDrop(info) == true ? (byte)1 : (byte)0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nuint DragSourceMask(nint self, nint cmd, nint session, nint context)
    {
        try
        {
            return MacDragSession.Of(session)?.Mask(context) ?? MacDragging.OperationNone;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return MacDragging.OperationNone;
        }
    }

    [UnmanagedCallersOnly]
    private static void DragEnded(nint self, nint cmd, nint session, CGPoint at, nuint operation)
    {
        try
        {
            MacDragSession.Of(session)?.Ended(operation);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static byte ValidateMenuItem(nint self, nint cmd, nint item)
    {
        try
        {
            // Only the Edit menu's items have the view as their target.
            if (EditCommand(Msg.Send(item, Sel.Get("action"))) is not { } kind) return 1;
            return ViewPeer(self)?.CanPerformEditAction(kind) == true ? (byte)1 : (byte)0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    // ---- accessibility -------------------------------------------------------------------------------------------
    // Where the handler has no node, AppKit's own answer stands.

    [UnmanagedCallersOnly]
    private static nint AccessibilityChildren(nint self, nint cmd)
    {
        try
        {
            if (ViewPeer(self)?.AccessibilityChildren() is { } children && children != 0) return children;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        return Msg.SendSuper(self, View.SuperClass, cmd);
    }

    [UnmanagedCallersOnly]
    private static nint AccessibilityHitTest(nint self, nint cmd, CGPoint point)
    {
        try
        {
            if (ViewPeer(self)?.AccessibilityHitTest(point) is { } hit && hit != 0) return hit;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        return Msg.SendSuper(self, View.SuperClass, cmd, point);
    }

    [UnmanagedCallersOnly]
    private static nint AccessibilityFocused(nint self, nint cmd)
    {
        try
        {
            if (ViewPeer(self)?.AccessibilityFocused() is { } focused && focused != 0) return focused;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        return Msg.SendSuper(self, View.SuperClass, cmd);
    }

    private static TextCommandKind? EditCommand(nint action)
    {
        foreach (var (name, kind) in TextInputSelectors.EditActions)
        {
            if (Sel.Get(name) == action) return kind;
        }
        return null;
    }

    [UnmanagedCallersOnly]
    private static void KeyUp(nint self, nint cmd, nint e)
    {
        try
        {
            if (ViewPeer(self)?.OnKey(e, KeyEventKind.Up) != true) Msg.SendSuperVoid(self, View.SuperClass, cmd, e);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void FlagsChanged(nint self, nint cmd, nint e)
    {
        try
        {
            if (ViewPeer(self)?.OnModifierKey(e) != true) Msg.SendSuperVoid(self, View.SuperClass, cmd, e);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void UpdateTrackingAreas(nint self, nint cmd)
    {
        try
        {
            ViewPeer(self)?.UpdateTrackingArea();
            Msg.SendSuperVoid(self, View.SuperClass, cmd);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void SetFrameSize(nint self, nint cmd, CGSize size)
    {
        try
        {
            Msg.SendSuperVoid(self, View.SuperClass, cmd, size);
            ViewPeer(self)?.OnGeometryChanged();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void BackingChanged(nint self, nint cmd)
    {
        try
        {
            Msg.SendSuperVoid(self, View.SuperClass, cmd);
            ViewPeer(self)?.OnGeometryChanged();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void LiveResizeStarted(nint self, nint cmd)
    {
        try
        {
            Msg.SendSuperVoid(self, View.SuperClass, cmd);
            ViewPeer(self)?.OnLiveResize(started: true);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void LiveResizeEnded(nint self, nint cmd)
    {
        try
        {
            Msg.SendSuperVoid(self, View.SuperClass, cmd);
            ViewPeer(self)?.OnLiveResize(started: false);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static byte WindowShouldClose(nint self, nint cmd, nint window)
    {
        try
        {
            return ViewPeer(self)?.OnCloseRequested() == false ? (byte)0 : (byte)1;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void WindowWillClose(nint self, nint cmd, nint notification)
    {
        try
        {
            // Even once the application failed: the view closes, and its handler hears of it.
            View.GetPeer<MacView>(self)?.OnWindowClosing();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void OcclusionChanged(nint self, nint cmd, nint notification)
    {
        try
        {
            ViewPeer(self)?.OnOcclusionChanged();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void WindowMoved(nint self, nint cmd, nint notification) => TellView(self, static view => view.OnMoved());

    [UnmanagedCallersOnly]
    private static void Miniaturized(nint self, nint cmd, nint notification) => TellView(self, static view => view.OnMiniaturized(true));

    [UnmanagedCallersOnly]
    private static void Deminiaturized(nint self, nint cmd, nint notification) => TellView(self, static view => view.OnMiniaturized(false));

    /// <summary><c>windowShouldZoom:toFrame:</c>: always yes, the view noting where the window goes back to.</summary>
    [UnmanagedCallersOnly]
    private static byte ShouldZoom(nint self, nint cmd, nint window, CGRect frame)
    {
        TellView(self, static view => view.OnZooming());
        return 1;
    }

    [UnmanagedCallersOnly]
    private static void WillEnterFullScreen(nint self, nint cmd, nint notification) =>
        TellView(self, static view => view.OnFullScreenTransition(FullScreenStage.WillEnter));

    [UnmanagedCallersOnly]
    private static void DidEnterFullScreen(nint self, nint cmd, nint notification) =>
        TellView(self, static view => view.OnFullScreenTransition(FullScreenStage.DidEnter));

    [UnmanagedCallersOnly]
    private static void DidFailToEnterFullScreen(nint self, nint cmd, nint notification) =>
        TellView(self, static view => view.OnFullScreenTransition(FullScreenStage.Failed));

    [UnmanagedCallersOnly]
    private static void WillExitFullScreen(nint self, nint cmd, nint notification) =>
        TellView(self, static view => view.OnFullScreenTransition(FullScreenStage.WillExit));

    [UnmanagedCallersOnly]
    private static void DidExitFullScreen(nint self, nint cmd, nint notification) =>
        TellView(self, static view => view.OnFullScreenTransition(FullScreenStage.DidExit));

    [UnmanagedCallersOnly]
    private static void DidFailToExitFullScreen(nint self, nint cmd, nint notification) =>
        TellView(self, static view => view.OnFullScreenTransition(FullScreenStage.Failed));

    /// <summary><c>window:willUseFullScreenPresentationOptions:</c>: AppKit's own, or what kiosk mode holds back.</summary>
    [UnmanagedCallersOnly]
    private static nuint FullScreenPresentation(nint self, nint cmd, nint window, nuint proposed)
    {
        try
        {
            return ViewPeer(self) is { } view ? (nuint)view.PresentationInFullScreen((nint)proposed) : proposed;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return proposed;
        }
    }

    /// <summary>Passes a window's move or full-screen notification to its view, keeping exceptions on this side of AppKit.</summary>
    private static void TellView(nint self, Action<MacView> told)
    {
        try
        {
            if (ViewPeer(self) is { } view) told(view);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void BecameKey(nint self, nint cmd, nint notification)
    {
        try
        {
            ViewPeer(self)?.OnKeyWindowChanged(isKey: true);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void ResignedKey(nint self, nint cmd, nint notification)
    {
        try
        {
            ViewPeer(self)?.OnKeyWindowChanged(isKey: false);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void DisplayLinkFired(nint self, nint cmd, nint link)
    {
        try
        {
            ViewPeer(self)?.OnDisplayLink(link);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void FrameTimerFired(nint self, nint cmd, nint timer)
    {
        try
        {
            ViewPeer(self)?.OnFrameTimer();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    // ---- application delegate ------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static void DidFinishLaunching(nint self, nint cmd, nint notification)
    {
        try
        {
            PlatformPeer(self)?.OnLaunched();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static nint ShouldTerminate(nint self, nint cmd, nint application)
    {
        try
        {
            // Failed or not: the platform decides (a failed one ends through Run).
            return AppDelegate.GetPeer<MacPlatform>(self)?.OnTerminationRequested() ?? NS.TerminateNow;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return NS.TerminateCancel;
        }
    }

    [UnmanagedCallersOnly]
    private static byte ShouldHandleReopen(nint self, nint cmd, nint application, byte hasVisibleWindows)
    {
        try
        {
            PlatformPeer(self)?.OnReopen();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        // AppKit goes on as it does by itself: a minimized window comes back.
        return 1;
    }

    [UnmanagedCallersOnly]
    private static void SystemNotification(nint self, nint cmd, nint notification)
    {
        try
        {
            PlatformPeer(self)?.OnSystemNotification(cmd);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void ScreenNotification(nint self, nint cmd, nint notification)
    {
        try
        {
            PlatformPeer(self)?.OnScreenNotification(cmd);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void ObservedValueChanged(nint self, nint cmd, nint keyPath, nint obj, nint change, nint context)
    {
        try
        {
            PlatformPeer(self)?.OnAppearanceChanged();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void ScrollerStyleChanged(nint self, nint cmd, nint notification)
    {
        try
        {
            PlatformPeer(self)?.OnScrollerStyleChanged();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void DisplayOptionsChanged(nint self, nint cmd, nint notification)
    {
        try
        {
            PlatformPeer(self)?.OnDisplayOptionsChanged();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void Quit(nint self, nint cmd, nint sender)
    {
        try
        {
            _ = PlatformPeer(self)?.Quit();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void About(nint self, nint cmd, nint sender)
    {
        try
        {
            PlatformPeer(self)?.AboutPanel?.Show();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void MenuItemChosen(nint self, nint cmd, nint sender)
    {
        try
        {
            PlatformPeer(self)?.OnMenuItemChosen(sender);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    /// <summary>Whether a menu item targeted at the delegate is enabled: an app's command as the app has it, Quit always.</summary>
    [UnmanagedCallersOnly]
    private static byte ValidateAppMenuItem(nint self, nint cmd, nint item)
    {
        try
        {
            // A failed app has nothing to do: only Quit, which ends the run that rethrows the failure.
            var platform = AppDelegate.GetPeer<MacPlatform>(self);
            if (platform is null) return 0;
            if (platform.Failed) return platform.MenuItemFor(item) is null ? (byte)1 : (byte)0;
            return platform.ValidateMenuItem(item) ? (byte)1 : (byte)0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void StatusItemPressed(nint self, nint cmd, nint sender)
    {
        try
        {
            PlatformPeer(self)?.OnStatusItemPressed(sender);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    /// <summary>The Dock asks for the app's menu: its commands, or nil for the Dock's own items alone.</summary>
    [UnmanagedCallersOnly]
    private static nint DockMenu(nint self, nint cmd, nint sender)
    {
        try
        {
            return PlatformPeer(self)?.DockMenu ?? 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void ColorChanged(nint self, nint cmd, nint sender)
    {
        try
        {
            PlatformPeer(self)?.ColorPanelInUse?.OnChanged();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void FontChanged(nint self, nint cmd, nint sender)
    {
        try
        {
            PlatformPeer(self)?.FontPanelInUse?.OnChanged();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void PanelWillClose(nint self, nint cmd, nint notification)
    {
        try
        {
            PlatformPeer(self)?.OnPanelWillClose(Msg.Send(notification, Sel.Get("object")));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static byte AcceptsPreviewPanel(nint self, nint cmd, nint panel)
    {
        try
        {
            return PlatformPeer(self)?.PreviewsInUse is not null ? (byte)1 : (byte)0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void BeginPreviewPanel(nint self, nint cmd, nint panel)
    {
        try
        {
            if (PlatformPeer(self)?.PreviewsInUse is not null) Msg.SendVoid(panel, Sel.Get("setDataSource:"), self);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void EndPreviewPanel(nint self, nint cmd, nint panel)
    {
        try
        {
            Msg.SendVoid(panel, Sel.Get("setDataSource:"), 0);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static nint PreviewItemCount(nint self, nint cmd, nint panel)
    {
        try
        {
            return PlatformPeer(self)?.PreviewsInUse?.PreviewCount ?? 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint PreviewItem(nint self, nint cmd, nint panel, nint index)
    {
        try
        {
            return PlatformPeer(self)?.PreviewsInUse?.PreviewAt(index) ?? 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void ShareServiceChosen(nint self, nint cmd, nint picker, nint service)
    {
        try
        {
            ViewPeer(self)?.OnShareServiceChosen(picker, service);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void OpenUrls(nint self, nint cmd, nint application, nint urls)
    {
        try
        {
            PlatformPeer(self)?.OnOpenUrls(urls);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}
