using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// The Objective-C classes of a <see cref="MacWebView"/>, each instance with it as its peer: the <c>WKWebView</c> itself,
/// which says when the user presses and types in it; the view that clips it; and the one delegate WebKit tells and asks
/// everything through. As for <see cref="CocoaClasses"/>, no exception crosses into WebKit, and once the application
/// failed nothing finds its peer.
/// </summary>
/// <remarks>
/// WebKit gives its questions a block to answer with, which has to be called, once: it ends the process over one that
/// is let go of unanswered. Each callback answers whatever happened in between.
/// </remarks>
internal static unsafe partial class MacWebViewClasses
{
    private static readonly Lazy<ObjCClass> s_view = new(RegisterView);
    private static readonly Lazy<ObjCClass> s_clip = new(RegisterClip);
    private static readonly Lazy<ObjCClass> s_delegate = new(RegisterDelegate);

    /// <summary><c>CisWebView</c>, a <c>WKWebView</c>.</summary>
    public static ObjCClass View => s_view.Value;

    /// <summary><c>CisWebClip</c>: a flipped <c>NSView</c> around the web view, showing what of it isn't scrolled away.</summary>
    public static ObjCClass Clip => s_clip.Value;

    /// <summary><c>CisWebDelegate</c>: navigation, UI and download delegate, script message handler and observer.</summary>
    public static ObjCClass Delegate => s_delegate.Value;

    private const string VoidObject = "v@:@";

    private static ObjCClass RegisterView()
    {
        Frameworks.EnsureWebKitLoaded();
        return new ObjCClassBuilder("CisWebView", "WKWebView")
            .AddMethod("mouseDown:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Pressed, VoidObject)
            .AddMethod("rightMouseDown:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Pressed, VoidObject)
            .AddMethod("otherMouseDown:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Pressed, VoidObject)
            .AddMethod("acceptsFirstMouse:", (nint)(delegate* unmanaged<nint, nint, nint, byte>)&AcceptsFirstMouse, "c@:@")
            .AddMethod("keyDown:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Typed, VoidObject)
            .Register();
    }

    private static ObjCClass RegisterClip()
    {
        Frameworks.EnsureAppKitLoaded();
        return new ObjCClassBuilder("CisWebClip", "NSView")
            .AddMethod("isFlipped", (nint)(delegate* unmanaged<nint, nint, byte>)&Yes, "c@:")
            .Register();
    }

    private static ObjCClass RegisterDelegate()
    {
        Frameworks.EnsureWebKitLoaded();
        return new ObjCClassBuilder("CisWebDelegate", "NSObject")
            .AddProtocolIfPresent("WKNavigationDelegate")
            .AddProtocolIfPresent("WKUIDelegate")
            .AddProtocolIfPresent("WKDownloadDelegate")
            .AddProtocolIfPresent("WKScriptMessageHandler")
            .AddMethod("observeValueForKeyPath:ofObject:change:context:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)&Observed, "v@:@@@^v")
            .AddMethod("userContentController:didReceiveScriptMessage:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&ScriptMessage, "v@:@@")
            // Navigation.
            .AddMethod("webView:decidePolicyForNavigationAction:decisionHandler:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&DecideAction, "v@:@@@?")
            .AddMethod("webView:decidePolicyForNavigationResponse:decisionHandler:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&DecideResponse, "v@:@@@?")
            .AddMethod("webView:didStartProvisionalNavigation:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&Started, "v@:@@")
            .AddMethod("webView:didCommitNavigation:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&Committed, "v@:@@")
            .AddMethod("webView:didFinishNavigation:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&Finished, "v@:@@")
            .AddMethod("webView:didFailNavigation:withError:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&Failed, "v@:@@@")
            .AddMethod("webView:didFailProvisionalNavigation:withError:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&Failed, "v@:@@@")
            .AddMethod("webViewWebContentProcessDidTerminate:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&ProcessEnded, VoidObject)
            .AddMethod("webView:navigationAction:didBecomeDownload:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&BecameDownload, "v@:@@@")
            .AddMethod("webView:navigationResponse:didBecomeDownload:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&BecameDownload, "v@:@@@")
            // Downloads.
            .AddMethod("download:decideDestinationUsingResponse:suggestedFilename:completionHandler:",
                (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)&DecideDestination, "v@:@@@@?")
            .AddMethod("downloadDidFinish:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&DownloadFinished, VoidObject)
            .AddMethod("download:didFailWithError:resumeData:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&DownloadFailed, "v@:@@@")
            // What a page asks the user.
            .AddMethod("webView:createWebViewWithConfiguration:forNavigationAction:windowFeatures:",
                (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint>)&NewWindow, "@@:@@@@")
            .AddMethod("webView:runJavaScriptAlertPanelWithMessage:initiatedByFrame:completionHandler:",
                (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)&Alert, "v@:@@@@?")
            .AddMethod("webView:runJavaScriptConfirmPanelWithMessage:initiatedByFrame:completionHandler:",
                (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)&Confirm, "v@:@@@@?")
            .AddMethod("webView:runOpenPanelWithParameters:initiatedByFrame:completionHandler:",
                (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)&PickFiles, "v@:@@@@?")
            .AddMethod("webView:requestMediaCapturePermissionForOrigin:initiatedByFrame:type:decisionHandler:",
                (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint, void>)&RequestCapture, "v@:@@@q@?")
            .Register();
    }

    private static MacWebView? Peer(nint self) =>
        Delegate.GetPeer<MacWebView>(self) is { IsDisposed: false, PlatformFailed: false } peer ? peer : null;

    // ---- the web view ------------------------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static byte Yes(nint self, nint cmd) => 1;

    [UnmanagedCallersOnly]
    private static void Pressed(nint self, nint cmd, nint e)
    {
        try
        {
            if (View.GetPeer<MacWebView>(self) is { IsDisposed: false, PlatformFailed: false } peer) peer.UserInput(pressed: true);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        Msg.SendSuperVoid(self, View.SuperClass, cmd, e);
    }

    // The first press in a window without the keyboard only gives it the keyboard, as in every page of the Mac's (a page
    // isn't pressed by who meant its window). Automation's goes through: its window may never have AppKit's.
    [UnmanagedCallersOnly]
    private static byte AcceptsFirstMouse(nint self, nint cmd, nint e)
    {
        try
        {
            if (View.GetPeer<MacWebView>(self) is { IsDisposed: false, Owner.IsSendingMouse: true }) return 1;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        return Msg.SendSuperBool(self, View.SuperClass, cmd, e) ? (byte)1 : (byte)0;
    }

    [UnmanagedCallersOnly]
    private static void Typed(nint self, nint cmd, nint e)
    {
        try
        {
            if (View.GetPeer<MacWebView>(self) is { IsDisposed: false, PlatformFailed: false } peer) peer.UserInput(pressed: false);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        Msg.SendSuperVoid(self, View.SuperClass, cmd, e);
    }

    // ---- the delegate --------------------------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static void Observed(nint self, nint cmd, nint keyPath, nint obj, nint change, nint context)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            Peer(self)?.UpdateState();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void ScriptMessage(nint self, nint cmd, nint controller, nint message)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            Peer(self)?.OnScriptMessage(message);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void DecideAction(nint self, nint cmd, nint web, nint action, nint decide)
    {
        var policy = MacWebView.PolicyCancel;
        try
        {
            using var pool = AutoreleasePool.Push();
            if (Peer(self) is { } peer) policy = peer.DecideNavigation(action);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        BlockInvoke.Call(decide, policy);
    }

    [UnmanagedCallersOnly]
    private static void DecideResponse(nint self, nint cmd, nint web, nint response, nint decide)
    {
        var policy = MacWebView.PolicyCancel;
        try
        {
            using var pool = AutoreleasePool.Push();
            if (Peer(self) is not null) policy = MacWebView.DecideResponse(response);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        BlockInvoke.Call(decide, policy);
    }

    [UnmanagedCallersOnly]
    private static void Started(nint self, nint cmd, nint web, nint navigation)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            Peer(self)?.OnStarted();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void Committed(nint self, nint cmd, nint web, nint navigation)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            Peer(self)?.OnCommitted(navigation);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void Finished(nint self, nint cmd, nint web, nint navigation)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            Peer(self)?.OnFinished();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void Failed(nint self, nint cmd, nint web, nint navigation, nint error)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            Peer(self)?.OnFailed(error);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void ProcessEnded(nint self, nint cmd, nint web)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            Peer(self)?.OnProcessEnded();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void BecameDownload(nint self, nint cmd, nint web, nint source, nint download)
    {
        try
        {
            Peer(self)?.OnDownload(download);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void DecideDestination(nint self, nint cmd, nint download, nint response, nint suggestedName, nint decide)
    {
        using var pool = AutoreleasePool.Push();
        nint destination = 0;
        try
        {
            if (Peer(self) is { } peer) destination = peer.DecideDestination(download, response, suggestedName);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        BlockInvoke.Call(decide, destination);
    }

    [UnmanagedCallersOnly]
    private static void DownloadFinished(nint self, nint cmd, nint download)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            Peer(self)?.OnDownloadFinished(download);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void DownloadFailed(nint self, nint cmd, nint download, nint error, nint resumeData)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            Peer(self)?.OnDownloadFailed(download, error);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static nint NewWindow(nint self, nint cmd, nint web, nint configuration, nint action, nint features)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            Peer(self)?.OnNewWindow(action);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        return 0;
    }

    [UnmanagedCallersOnly]
    private static void Alert(nint self, nint cmd, nint web, nint message, nint frame, nint done) => _ = AskAsync(Peer(self), message, done, isConfirm: false);

    [UnmanagedCallersOnly]
    private static void Confirm(nint self, nint cmd, nint web, nint message, nint frame, nint done) => _ = AskAsync(Peer(self), message, done, isConfirm: true);

    [UnmanagedCallersOnly]
    private static void PickFiles(nint self, nint cmd, nint web, nint parameters, nint frame, nint done) =>
        _ = PickFilesAsync(Peer(self), Msg.SendBool(parameters, Sel.Get("allowsMultipleSelection")), done);

    // The camera and the microphone: refused, before the system would ask the user on the app's behalf.
    [UnmanagedCallersOnly]
    private static void RequestCapture(nint self, nint cmd, nint web, nint origin, nint frame, nint type, nint decide) =>
        BlockInvoke.Call(decide, PermissionDeny);

    // WKUIDelegate.h: WKPermissionDecisionDeny.
    private const nint PermissionDeny = 2;

    // ---- completion blocks ------------------------------------------------------------------------------------------------

    /// <summary><c>callAsyncJavaScript:…</c> ended: <c>void (^)(id, NSError *)</c>.</summary>
    [UnmanagedCallersOnly]
    internal static void ScriptEnded(nint block, nint result, nint error)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            var script = (MacWebView.PendingScript)EscapingBlock.GetTarget(block);
            script.Owner.EndScript(script, result, error);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    /// <summary><c>takeSnapshotWithConfiguration:</c> has its picture: <c>void (^)(NSImage *, NSError *)</c>.</summary>
    [UnmanagedCallersOnly]
    internal static void SnapshotTaken(nint block, nint image, nint error)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            var pending = (Pending<Graphics.Bitmap>)EscapingBlock.GetTarget(block);
            try
            {
                if (error != 0) throw new InvalidOperationException($"WebKit gave no picture of the page: {MacWebView.Describe(error)}");
                pending.Complete(MacWebView.PictureOf(image));
            }
            catch (InvalidOperationException ex)
            {
                pending.Fail(ex);
            }
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    /// <summary><c>removeDataOfTypes:…</c> is done.</summary>
    [UnmanagedCallersOnly]
    internal static void DataCleared(nint block)
    {
        try
        {
            ((Pending<bool>)EscapingBlock.GetTarget(block)).Complete(true);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}
