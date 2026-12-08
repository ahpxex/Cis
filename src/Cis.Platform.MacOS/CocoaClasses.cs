using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// The Objective-C classes the backend defines at runtime: the content view of every window (also its window
/// delegate and display link target) and the application delegate. Their methods forward to the managed peer and
/// never let an exception cross into AppKit: it goes to <see cref="MacPlatform.ReportFailure"/>, and
/// <see cref="MacPlatform.Run"/> rethrows it.
/// </summary>
internal static unsafe class CocoaClasses
{
    private static readonly Lazy<ObjCClass> s_view = new(RegisterView);
    private static readonly Lazy<ObjCClass> s_appDelegate = new(RegisterAppDelegate);

    /// <summary><c>CisView</c>: an <c>NSView</c> subclass whose peer is a <see cref="MacView"/>.</summary>
    public static ObjCClass View => s_view.Value;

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
            .AddMethod("isOpaque", (nint)(delegate* unmanaged<nint, nint, byte>)&Yes, Bool)
            .AddMethod("acceptsFirstResponder", (nint)(delegate* unmanaged<nint, nint, byte>)&Yes, Bool)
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
            .AddMethod("scrollWheel:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScrollWheel, VoidObject)
            .AddMethod("magnifyWithEvent:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Magnify, VoidObject)
            .AddMethod("rotateWithEvent:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Rotate, VoidObject)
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
            .AddMethod("cisDisplayLinkFired:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&DisplayLinkFired, VoidObject)
            .AddMethod("cisFrameTimerFired:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&FrameTimerFired, VoidObject);
        return builder.Register();
    }

    private static ObjCClass RegisterAppDelegate()
    {
        Frameworks.EnsureAppKitLoaded();
        return new ObjCClassBuilder("CisAppDelegate", "NSObject")
            .AddProtocol("NSApplicationDelegate")
            .AddMethod("applicationDidFinishLaunching:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&DidFinishLaunching, VoidObject)
            .AddMethod("applicationShouldTerminate:", (nint)(delegate* unmanaged<nint, nint, nint, nint>)&ShouldTerminate, "Q@:@")
            .AddMethod("cisQuit:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Quit, VoidObject)
            .AddMethod("cisScreensSlept:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScreenNotification, VoidObject)
            .AddMethod("cisScreensWoke:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScreenNotification, VoidObject)
            .AddMethod("cisSessionResigned:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScreenNotification, VoidObject)
            .AddMethod("cisSessionActivated:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScreenNotification, VoidObject)
            .AddMethod("cisScreenLocked:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScreenNotification, VoidObject)
            .AddMethod("cisScreenUnlocked:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScreenNotification, VoidObject)
            .Register();
    }

    private static MacView? ViewPeer(nint self) => View.GetPeer<MacView>(self);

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
            // An unused key goes up the responder chain, where AppKit plays the alert sound if nothing takes it.
            if (ViewPeer(self)?.OnKey(e, KeyEventKind.Down) != true) Msg.SendSuperVoid(self, View.SuperClass, cmd, e);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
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
            ViewPeer(self)?.OnWindowClosing();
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
            AppDelegate.GetPeer<MacPlatform>(self)?.OnLaunched();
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
            return AppDelegate.GetPeer<MacPlatform>(self)?.OnTerminationRequested() ?? NS.TerminateNow;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return NS.TerminateCancel;
        }
    }

    [UnmanagedCallersOnly]
    private static void ScreenNotification(nint self, nint cmd, nint notification)
    {
        try
        {
            AppDelegate.GetPeer<MacPlatform>(self)?.OnScreenNotification(cmd);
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
            AppDelegate.GetPeer<MacPlatform>(self)?.Quit();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}
