using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// A print (<see cref="IPlatformView.PrintAsync"/>): PDFKit's <c>PDFDocument</c> of the document makes the
/// <c>NSPrintOperation</c>, its pages scaled to fit the paper, run with its print panel as a sheet on the view's window.
/// </summary>
/// <remarks>
/// AppKit tells how it ran through a delegate and a selector, not a block: the delegate is a <c>CisPrintDelegate</c>
/// whose peer is this object, kept (+1) until it heard, so that the call finds it whatever became of the view. The
/// operation, its document and the delegate are let go once AppKit returned from that call. The window closing with
/// the panel up ends the sheet as cancelled (<see cref="Abandon"/>); the task completes in posted work either way.
/// </remarks>
internal sealed unsafe class MacPrint
{
    // PDFDocument.h: PDFPrintScalingMode.
    private const nint PrintPageScaleToFit = 1;

    // NSPrintInfo.h: NSPaperOrientation.
    private const nint PaperOrientationPortrait = 0;
    private const nint PaperOrientationLandscape = 1;

    // NSApplication.h: NSModalResponseCancel.
    private const nint ModalResponseCancel = 0;

    private static readonly Lazy<ObjCClass> s_delegateClass = new(RegisterDelegate);

    private readonly MacPlatform _platform;
    private readonly TaskCompletionSource<PrintResult> _result = new();
    private nint _delegate;
    private nint _operation;
    private nint _document;
    private bool _ended;

    private MacPrint(MacPlatform platform)
    {
        _platform = platform;
    }

    /// <summary>Whether the panel is still up, or the pages still printing: AppKit hasn't said how it ran.</summary>
    public bool IsOpen => !_ended;

    public Task<PrintResult> Result => _result.Task;

    /// <summary>The print operation while it runs (for tests: its view lays out the pages); 0 once it ran.</summary>
    public nint Operation => _operation;

    /// <summary>Whether AppKit has said how the operation ran and the operation, its document and the delegate were let go of.</summary>
    public bool IsReleased => _ended && _operation == 0 && _document == 0 && _delegate == 0;

    /// <summary>
    /// Prints <paramref name="request"/> with its panel as a sheet on <paramref name="window"/>; one that has ended
    /// already, failed, when PDFKit can't read the document.
    /// </summary>
    public static MacPrint Show(MacPlatform platform, nint window, PrintRequest request, string title)
    {
        Frameworks.EnsurePDFKitLoaded();
        using var pool = AutoreleasePool.Push();
        var print = new MacPrint(platform);
        var document = Msg.Send(Msg.Send(ObjCRuntime.GetClass("PDFDocument"), Sel.Get("alloc")), Sel.Get("initWithData:"), NSData.Create(request.Document.Span));
        if (document == 0 || Msg.Send(document, Sel.Get("pageCount")) == 0)
        {
            if (document != 0) ObjCRuntime.objc_release(document);
            print.End(PrintResult.Failed("The document isn't a PDF this system can read."));
            return print;
        }
        print._document = document;

        // A copy of the app's print settings (its last printer and paper), turned as the request says.
        var info = Msg.Send(Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSPrintInfo"), Sel.Get("sharedPrintInfo")), Sel.Get("copy")), Sel.Get("autorelease"));
        if (request.Orientation != PrintOrientation.Automatic)
        {
            Msg.SendVoid(info, Sel.Get("setOrientation:"), request.Orientation == PrintOrientation.Landscape ? PaperOrientationLandscape : PaperOrientationPortrait);
        }
        var operation = ((delegate* unmanaged<nint, nint, nint, nint, byte, nint>)Msg.Handle)(
            document, Sel.Get("printOperationForPrintInfo:scalingMode:autoRotate:"), info, PrintPageScaleToFit,
            request.Orientation == PrintOrientation.Automatic ? (byte)1 : (byte)0);
        if (operation == 0)
        {
            print.Release();
            print.End(PrintResult.Failed("The system couldn't make a print of the document."));
            return print;
        }
        print._operation = ObjCRuntime.objc_retain(operation);
        Msg.SendVoid(operation, Sel.Get("setJobTitle:"), NSString.Create(request.Title is { Length: > 0 } named ? named : title));
        Msg.SendVoid(operation, Sel.Get("setShowsPrintPanel:"), true);
        Msg.SendVoid(operation, Sel.Get("setShowsProgressPanel:"), true);
        print._delegate = s_delegateClass.Value.CreateInstance(print);
        ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)Msg.Handle)(
            operation, Sel.Get("runOperationModalForWindow:delegate:didRunSelector:contextInfo:"), window, print._delegate,
            Sel.Get("cisPrintOperationDidRun:success:contextInfo:"), 0);
        return print;
    }

    /// <summary>
    /// The window is closing with the panel up: its sheet ends as cancelled, and the task completes so, whenever AppKit
    /// calls the delegate after.
    /// </summary>
    public void Abandon(nint window)
    {
        if (_ended) return;
        var sheet = Msg.Send(window, Sel.Get("attachedSheet"));
        if (sheet != 0) Msg.SendVoid(window, Sel.Get("endSheet:returnCode:"), sheet, ModalResponseCancel);
        End(PrintResult.Cancelled);
    }

    private void End(PrintResult result)
    {
        if (_ended) return;
        _ended = true;
        _platform.Dispatcher.Post(() => _result.SetResult(result));
    }

    /// <summary>Lets go of the operation, its document and the delegate, once AppKit no longer uses them.</summary>
    private void Release()
    {
        _platform.ReleaseLater(_operation);
        _platform.ReleaseLater(_document);
        if (_delegate != 0)
        {
            s_delegateClass.Value.ClearPeer(_delegate);
            _platform.ReleaseLater(_delegate);
        }
        _operation = _document = _delegate = 0;
    }

    private void OnDidRun(nint operation, bool success)
    {
        if (operation != _operation) return;
        try
        {
            // AppKit says only whether it printed: the user cancelling the panel and printing failing both read NO.
            End(success ? PrintResult.Printed : PrintResult.Cancelled);
        }
        finally
        {
            Release();
        }
    }

    private static ObjCClass RegisterDelegate()
    {
        Frameworks.EnsureAppKitLoaded();
        return new ObjCClassBuilder("CisPrintDelegate", "NSObject")
            .AddMethod("cisPrintOperationDidRun:success:contextInfo:",
                (nint)(delegate* unmanaged<nint, nint, nint, byte, nint, void>)&DidRun, "v@:@c^v")
            .Register();
    }

    [UnmanagedCallersOnly]
    private static void DidRun(nint self, nint cmd, nint operation, byte success, nint context)
    {
        try
        {
            s_delegateClass.Value.GetPeer<MacPrint>(self)?.OnDidRun(operation, success != 0);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}
