using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// Printing as the user meets it: a document the system can't read fails with no dialog; the print dialog is the
/// window's own (owned by it, the window disabled meanwhile, no other dialog of the window at once), cancelled with its
/// Cancel button, and given up as its window closes. Microsoft Print to PDF's own Save As, as a print sent to its port
/// shows it, cancels the print when cancelled. Only that printer is ever printed to: never the default one, which may be
/// real.
/// </summary>
internal sealed partial class WindowScript
{
    private async Task Printing(WinView view)
    {
        Step("printing: a document the system can't read");
        Check(view.SupportsPrinting, "the view can print");
        var unreadable = view.PrintAsync(new PrintRequest { Document = "%PDF-1.7\nnot a document"u8.ToArray() });
        Check(Throws<InvalidOperationException>(() => view.OpenFoldersAsync(new OpenFolderOptions())), "no other dialog of the window shows while the document loads");
        var failed = await Answer(unreadable);
        Check(failed.Outcome == PrintOutcome.Failed && failed.Reason == "The document isn't a PDF this system can read.", $"it fails: {failed}");
        Check(view.Dialog is null, "with no dialog");

        Step("printing: the dialog, cancelled");
        var print = view.PrintAsync(new PrintRequest { Document = PrintDocument(3), Title = "Cis test: print", Orientation = PrintOrientation.Landscape });
        var dialog = (nint)0;
        await Until(() => print.IsCompleted || (dialog = DialogOf(view)) != 0, s_dialogPatience);
        if (dialog == 0 && print is { IsCompletedSuccessfully: true, Result: { Outcome: PrintOutcome.Failed, Reason: "No printer is installed." } })
        {
            // A machine with no printer at all (the PDF printer removed) has no dialog to show.
            NotChecked("the print dialog: no printer is installed here");
            return;
        }
        if (dialog == 0)
        {
            Fail($"the print dialog appeared: no dialog window owned by the view's ({DescribeDialogThread(view)}); the process's windows: {string.Join(", ", ProcessWindows().Select(w => $"{Native.ClassOf(w)} \"{Native.TitleOf(w)}\" visible {IsWindowVisible(w)} owner {GetWindow(w, GW_OWNER)} thread {ThreadOf(w)}"))}; the view {Hwnd}");
            view.Dialog?.Abandon();
            await Answer(print);
            return;
        }
        Check(view.IsDialogUp && IsWindowEnabled(Hwnd) == 0, "the view has its dialog up, the window disabled");
        Check(Throws<InvalidOperationException>(() => view.PrintAsync(new PrintRequest { Document = PrintDocument(1) })), "a second print is refused while the dialog is up");
        // The dialog in the app's process (not Windows 11's newer one, in Explorer's): its printers in a combo box.
        var printers = Native.Descendants(dialog).Where(w => Native.ClassOf(w) == "ComboBox").Select(ComboItems).FirstOrDefault(items => items.Count > 0) ?? [];
        Check(printers.Count > 0, $"the dialog lists the printers: {string.Join(", ", printers)} (its title \"{Native.TitleOf(dialog)}\")");
        // Cancelled as its Cancel button is.
        _ = PostMessageW(dialog, WM_COMMAND, IDCANCEL, 0);
        var cancelled = await Answer(print);
        Check(cancelled == PrintResult.Cancelled, $"the dialog cancelled cancels the print: {cancelled}");
        Check(!view.IsDialogUp && IsWindowEnabled(Hwnd) != 0, "the window takes input again");

        Step("printing: the window closing");
        var other = OpenOther("Cis window tests (print)");
        var closing = other.PrintAsync(new PrintRequest { Document = PrintDocument(1) });
        var shownDialog = await DialogWindow(other);
        var shown = other.Dialog;
        Check(shownDialog != 0, "the print dialog of the other window appeared");
        other.Dispose();
        var given = await Answer(closing);
        Check(closing.IsCompleted && given == PrintResult.Cancelled, $"the print of a window closing is cancelled: {given}");
        await Until(() => shown is not { IsRunning: true }, s_dialogPatience);
        Check(shown is not { IsRunning: true }, "the dialog's thread ended once its window closed");

        await PdfPrinterSaveAs();
    }

    /// <summary>A print sent to Microsoft Print to PDF's port: it asks where to save, and cancelled there, the print is cancelled.</summary>
    private async Task PdfPrinterSaveAs()
    {
        Step("printing: Microsoft Print to PDF's Save As");
        if (WinPrint.Paper.Of(WinPrint.PdfPrinter, null) is null)
        {
            NotChecked("Microsoft Print to PDF's Save As: the printer isn't installed");
            return;
        }
        var before = ProcessWindows();
        var job = Task.Run(() => WinPrint.PrintWithoutDialog(new PrintRequest { Document = PrintDocument(2) }, "Cis test: save as", toMemory: false));
        var asked = (nint)0;
        await Until(() => job.IsCompleted || (asked = ProcessWindows().Find(w => !before.Contains(w) && IsWindowVisible(w) != 0)) != 0, s_dialogPatience);
        if (asked == 0)
        {
            Fail($"the printer asked where to save: {(job.IsCompleted ? $"the job ended {job.Result.Result}" : "no window appeared")}");
            return;
        }
        _ = PostMessageW(asked, WM_CLOSE, 0, 0);
        await Until(() => job.IsCompleted, s_dialogPatience);
        if (!job.IsCompleted)
        {
            Fail("the job ended once its Save As was cancelled");
            return;
        }
        var (result, _, told) = job.Result;
        // The printer asks before the job is made: cancelled there, there is no job to tell anything.
        Check(result == PrintResult.Cancelled && told is null, $"the print is cancelled, no job made: {result}, {told}");
    }

    private const nuint IDCANCEL = 2;

    private static unsafe uint ThreadOf(nint window) => GetWindowThreadProcessId(window, null);

    /// <summary>The top-level windows of this process.</summary>
    private static unsafe List<nint> ProcessWindows()
    {
        var found = new List<nint>();
        var handle = GCHandle.Alloc(found);
        try
        {
            _ = EnumWindows(&CollectOwn, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        return found;
    }

    [UnmanagedCallersOnly]
    private static unsafe int CollectOwn(nint window, nint data)
    {
        uint process;
        _ = GetWindowThreadProcessId(window, &process);
        if (process == (uint)Environment.ProcessId) ((List<nint>)GCHandle.FromIntPtr(data).Target!).Add(window);
        return 1;
    }

    /// <summary>The items' text of a combo box of this process (the print dialog's printers).</summary>
    private static unsafe List<string> ComboItems(nint box)
    {
        const uint CB_GETCOUNT = 0x0146;
        const uint CB_GETLBTEXT = 0x0148;
        const uint CB_GETLBTEXTLEN = 0x0149;
        var items = new List<string>();
        var count = (int)SendMessageW(box, CB_GETCOUNT, 0, 0);
        for (var i = 0; i < count; i++)
        {
            var length = (int)SendMessageW(box, CB_GETLBTEXTLEN, (nuint)i, 0);
            if (length <= 0) continue;
            var text = new char[length + 1];
            fixed (char* chars = text) _ = SendMessageW(box, CB_GETLBTEXT, (nuint)i, (nint)chars);
            items.Add(new string(text, 0, length));
        }
        return items;
    }

    /// <summary>A PDF of <paramref name="pages"/> letter-sized pages, each saying its number, with its cross-reference table.</summary>
    private static byte[] PrintDocument(int pages)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{string.Join(' ', Enumerable.Range(0, pages).Select(p => $"{4 + (2 * p)} 0 R"))}] /Count {pages} >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        for (var p = 0; p < pages; p++)
        {
            var content = $"BT /F1 36 Tf 72 700 Td (Page {p + 1}) Tj ET";
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + (2 * p)} 0 R >>");
            objects.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        }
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
