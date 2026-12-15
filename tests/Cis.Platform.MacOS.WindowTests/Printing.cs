using System.Diagnostics;
using System.Globalization;
using System.Text;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    // NSApplication.h: NSModalResponseCancel. Only ever this: the script never prints.
    private const nint PrintSheetCancelled = 0;

    /// <summary>
    /// The print panel as a sheet on a window of its own: the operation PDFKit made of the document (its pages, its job's
    /// name, its orientation), a second dialog while it is up, cancelling it, and the window closing under it. Nothing is
    /// ever printed: the panel is only ever ended as cancelled, so no printer or print job is touched.
    /// </summary>
    private async Task Printing()
    {
        Step("printing");
        // The print panel is wider than the other panels: on a small screen (CI's is 1024 by 768) the sheet hanging from
        // this window covers the script's, which then shows no frames, by design, until it goes.
        _coveredOnPurpose = true;
        var handler = new RecordingApp(_ => { });
        var window = (MacView)_platform!.CreateView(new ViewOptions { Title = "Cis window tests (printing)", Size = new Size(240, 160) }, handler);
        try
        {
            // In the screen's top left corner, as for the open panel: the sheet is larger than the window.
            var screen = Msg.SendRect(Msg.Send(window.Window, Sel.Get("screen")), Sel.Get("visibleFrame"));
            Msg.SendVoid(window.Window, Sel.Get("setFrameTopLeftPoint:"), new CGPoint(screen.X, screen.Y + screen.Height));
            await Frames(2);
            Check(window.SupportsPrinting, "the window can print");

            var document = Pdf(pages: 3);
            var printed = window.PrintAsync(new PrintRequest { Document = document, Title = "Groceries", Orientation = PrintOrientation.Landscape });
            var sheet = Msg.Send(window.Window, Sel.Get("attachedSheet"));
            Check(sheet != 0 && window.IsDialogUp, $"the print panel is a sheet on the window: {Describe(sheet)}");
            var operation = window.PrintOperation;
            Check(operation != 0, "the print runs an operation");
            if (sheet == 0 || operation == 0) return;
            Check(NSString.ToManaged(Msg.Send(operation, Sel.Get("jobTitle"))) == "Groceries", "the print job is named as asked");
            Check(Msg.SendBool(operation, Sel.Get("showsPrintPanel")), "the operation shows its panel");
            Check(Msg.Send(Msg.Send(operation, Sel.Get("printInfo")), Sel.Get("orientation")) == 1, "the paper is landscape, as asked");
            Check(Pages(operation) == 3, $"the operation prints the document's three pages: {Pages(operation)}");

            var refused = false;
            try
            {
                _ = window.SaveFileAsync(new SaveFileOptions());
            }
            catch (InvalidOperationException)
            {
                refused = true;
            }
            Check(refused, "another dialog while the print panel is up is refused");
            await Frames(2);

            // The user cancels: the sheet goes, and the task completes Cancelled in posted work, not inside AppKit's call.
            Msg.SendVoid(window.Window, Sel.Get("endSheet:returnCode:"), sheet, PrintSheetCancelled);
            Check(!printed.IsCompleted, "cancelling doesn't complete the task inside AppKit's call");
            var answered = await Completes(printed, "the cancelled print's task");
            Check(answered && printed.Result == PrintResult.Cancelled, $"a cancelled print printed nothing: {(answered ? printed.Result : "it never completed")}");
            Check(Msg.Send(window.Window, Sel.Get("attachedSheet")) == 0 && !window.IsDialogUp && window.PrintOperation == 0,
                "cancelling takes the print panel off the window and ends the operation");
            Check(Native.pthread_main_np() != 0 && !new StackTrace().ToString().Contains("MacPrint.DidRun", StringComparison.Ordinal),
                "the code after the await runs on the main thread, outside the operation's delegate");
            await Frames(2);

            // A document PDFKit can't read fails without a panel.
            var unreadable = window.PrintAsync(new PrintRequest { Document = "%PDF-1.7\nnot a document"u8.ToArray() });
            Check(Msg.Send(window.Window, Sel.Get("attachedSheet")) == 0, "a document that can't be read shows no panel");
            answered = await Completes(unreadable, "the unreadable document's print");
            Check(answered && unreadable.Result.Outcome == PrintOutcome.Failed, $"a document that can't be read fails: {(answered ? unreadable.Result : "it never completed")}");

            // The window closes with the panel up: the sheet goes with it and the print is cancelled.
            var abandoned = window.PrintAsync(new PrintRequest { Document = document });
            Check(Msg.Send(window.Window, Sel.Get("attachedSheet")) != 0, "the print panel opens again once the first one closed");
            Check(NSString.ToManaged(Msg.Send(window.PrintOperation, Sel.Get("jobTitle"))) == "Cis window tests (printing)",
                "a print not named takes the window's title");
            await Frames(2);
            var print = window.LastPrint!;
            window.Dispose();
            answered = await Completes(abandoned, "the print of a closed window");
            Check(answered && abandoned.Result == PrintResult.Cancelled, $"the print of a window that closed was cancelled: {(answered ? abandoned.Result : "it never completed")}");
            // AppKit ends the operation once its sheet is gone, and says so to the delegate: then it is let go of.
            Check(await WithinTime(TimeSpan.FromSeconds(5), () => print.IsReleased), "the operation of a window that closed ends and is let go of");
            await Frames(3);
        }
        finally
        {
            window.Dispose();
            _coveredOnPurpose = false;
        }
    }

    /// <summary>The number of pages the operation's view lays the document out in.</summary>
    private static unsafe long Pages(nint operation)
    {
        var view = Msg.Send(operation, Sel.Get("view"));
        if (view == 0) return -1;
        var range = default(NSRange);
        var knows = ((delegate* unmanaged<nint, nint, NSRange*, byte>)Msg.Handle)(view, Sel.Get("knowsPageRange:"), &range) != 0;
        return knows ? (long)range.Length : -1;
    }

    /// <summary>A PDF of <paramref name="pages"/> empty letter-sized pages, with its cross-reference table.</summary>
    private static byte[] Pdf(int pages)
    {
        var objects = new List<string> { "<< /Type /Catalog /Pages 2 0 R >>" };
        var kids = string.Join(' ', Enumerable.Range(0, pages).Select(p => $"{3 + p} 0 R"));
        objects.Add($"<< /Type /Pages /Kids [{kids}] /Count {pages} >>");
        for (var p = 0; p < pages; p++) objects.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >>");
        var pdf = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
