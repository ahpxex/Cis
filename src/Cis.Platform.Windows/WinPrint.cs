using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;
using Cis.Threading;

namespace Cis.Platform.Windows;

/// <summary>
/// A print (<see cref="IPlatformView.PrintAsync"/>): the system's PDF reader loads the document, the system's print
/// dialog asks for the printer, its settings and the pages, and the system's PDF renderer draws each page chosen
/// through Direct2D's print control into the print job, scaled to fit the paper's printable area.
/// </summary>
/// <remarks>
/// <para>
/// The document is loaded before the dialog shows, so that the dialog offers its pages and a document the system can't
/// read fails without one. The reader, the renderer, Direct2D and the job all live on a thread of the print's own, in
/// the multithreaded apartment: loading and the job's progress end on threads of the system's, which that apartment
/// needs nothing of the UI thread for; the dialog runs on its own thread as the other dialogs do (<see cref="WinDialog"/>).
/// </para>
/// <para>
/// The pages are drawn as the PDF has them, vector where the PDF is, on paper whose size and margins the printer's
/// driver gives for the settings chosen. A page keeps its proportions, made as large as the printable area holds and
/// centered in it; where the request leaves the orientation automatic, a page goes on its side when it fits larger so
/// (its top to the paper's left), as the paper is turned for the other orientations instead, the dialog starting with
/// that orientation.
/// </para>
/// <para>
/// Text whose font the PDF embeds as a TrueType or OpenType program, or names without embedding (Helvetica), reaches the
/// job as text in that font; text in a bare CFF program, which <c>Cis.Pdf</c> writes for every font, reaches it as the
/// glyphs' outlines: on paper the same, but Microsoft Print to PDF's file then has no text to select or search (wrapping
/// the CID-keyed CFF in an OpenType container, with a character map and widths, didn't change it). A searchable PDF of a
/// window is what <c>ExportPdfAsync</c> writes.
/// </para>
/// <para>
/// The print has printed once the job has all its pages (its status completed): the system's printing has it, a
/// printer's queue or the file a printer like Microsoft Print to PDF asks for. A print the user cancels there (that
/// printer's Save As dialog, which it shows before the job is made) is cancelled. Once the dialog is answered the print goes on whatever becomes of the view.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinPrint
{
    /// <summary>The printer whose output tests read, which every Windows has unless removed.</summary>
    internal const string PdfPrinter = "Microsoft Print to PDF";

    /// <summary>The job's progress interface (<c>IPrintDocumentPackageStatusEvent</c>), the connection point's id.</summary>
    private static readonly Guid s_statusEventIID = new(0xED90C8AD, 0x5C34, 0x4D05, 0xA1, 0xEC, 0x0E, 0x8A, 0x9B, 0x3A, 0xD7, 0xAF);

    private readonly PrintRequest _request;
    private readonly string _title;
    private readonly Thread _thread;
    private readonly TaskCompletionSource _decided = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Choice? _choice;
    private Action<PrintResult>? _sent;
    private Action<WinPrint>? _loaded;
    private Dispatcher? _dispatcher;

    private WinPrint(PrintRequest request, string title)
    {
        _request = request;
        _title = title;
        _thread = new Thread(Run) { IsBackground = true, Name = "Cis print" };
    }

    /// <summary>The document's page count once loaded; 0 where it couldn't be read.</summary>
    public int PageCount { get; private set; }

    /// <summary>Why the document couldn't be loaded, for a person to read; null where it was.</summary>
    public string? LoadFailure { get; private set; }

    /// <summary>What to print: a printer, its settings (a <c>DEVMODEW</c>, null for its defaults), and the pages.</summary>
    /// <param name="Printer">The printer's name.</param>
    /// <param name="DevMode">The settings chosen for it, as the dialog answered; null for the printer's defaults.</param>
    /// <param name="Pages">The ranges of pages, numbered from 0, last included; null for all.</param>
    internal sealed record Choice(string Printer, byte[]? DevMode, IReadOnlyList<(int First, int Last)>? Pages);

    /// <summary>
    /// Starts loading <paramref name="request"/>'s document on the print's thread; <paramref name="loaded"/> runs in
    /// work posted to <paramref name="dispatcher"/> once it has (or couldn't), when the print is to be
    /// <see cref="Send"/> or <see cref="Discard"/>ed.
    /// </summary>
    public static WinPrint Load(Dispatcher dispatcher, PrintRequest request, string title, Action<WinPrint> loaded)
    {
        var print = new WinPrint(request, title) { _dispatcher = dispatcher, _loaded = loaded };
        print._thread.Start();
        return print;
    }

    /// <summary>Prints <paramref name="choice"/> of the loaded document; <paramref name="sent"/> runs in work posted to the dispatcher with what came of it.</summary>
    public void Send(Choice choice, Action<PrintResult> sent)
    {
        _sent = sent;
        _choice = choice;
        _decided.TrySetResult();
    }

    /// <summary>Lets go of the loaded document, printing nothing.</summary>
    public void Discard() => _decided.TrySetResult();

    // The print's thread: loads, tells, waits for the choice, prints it.
    private void Run()
    {
        var com = SpellChecking.CoInitializeEx(null, SpellChecking.COINIT_MULTITHREADED) >= 0;
        IPdfDocument* document = null;
        try
        {
            document = Open(_request.Document.Span, out var count, out var failure);
            PageCount = count;
            LoadFailure = failure;
            _dispatcher!.Post(() => _loaded!(this));
            _decided.Task.Wait();
            if (_choice is not { } choice || PageCount == 0) return;
            PrintResult result;
            try
            {
                result = Print(document, PageCount, choice, _title, _request.Orientation, null, out _);
            }
            catch (Exception e) when (e is WindowsException or DllNotFoundException or EntryPointNotFoundException)
            {
                result = PrintResult.Failed(e.Message);
            }
            _dispatcher.Post(() => _sent!(result));
        }
        finally
        {
            Com.Release(ref document);
            if (com) SpellChecking.CoUninitialize();
        }
    }

    /// <summary>For the tests: <see cref="PrintWithoutDialog"/>, the job's output to memory: the PDF <see cref="PdfPrinter"/> wrote.</summary>
    internal static (PrintResult Result, byte[] Output, int? Told) PrintToMemory(PrintRequest request, string title, byte[]? settings = null) =>
        PrintWithoutDialog(request, title, toMemory: true, settings);

    /// <summary>
    /// For the tests: prints all of <paramref name="request"/>'s document on <see cref="PdfPrinter"/> (never another
    /// printer: a test can't reach the default one, which may be real) with <paramref name="settings"/> (its defaults for
    /// null) and no print dialog,
    /// on a thread of its own in the multithreaded apartment; the job's output to memory with
    /// <paramref name="toMemory"/>, otherwise to the printer's port, where the printer asks where to save it. What came
    /// of it, the output (a PDF), and how the job told it ended (<c>PrintDocumentPackageCompletion_*</c>), null where it
    /// told nothing.
    /// </summary>
    internal static (PrintResult Result, byte[] Output, int? Told) PrintWithoutDialog(PrintRequest request, string title, bool toMemory, byte[]? settings = null)
    {
        (PrintResult, byte[], int?)? done = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var com = SpellChecking.CoInitializeEx(null, SpellChecking.COINIT_MULTITHREADED) >= 0;
            IPdfDocument* document = null;
            IStream* output = null;
            try
            {
                document = Open(request.Document.Span, out var count, out var loadFailure);
                if (document is null)
                {
                    done = (PrintResult.Failed(loadFailure!), [], null);
                    return;
                }
                if (toMemory) Com.ThrowIfFailed(Ole32.CreateStreamOnHGlobal(0, 1, &output), "CreateStreamOnHGlobal");
                var result = Print(document, count, new Choice(PdfPrinter, settings, null), title, request.Orientation, output, out var told);
                done = (result, output is null ? [] : output->ReadAll(), told);
            }
            catch (Exception e)
            {
                failure = e;
            }
            finally
            {
                Com.Release(ref output);
                Com.Release(ref document);
                if (com) SpellChecking.CoUninitialize();
            }
        })
        { IsBackground = true, Name = "Cis print (tests)" };
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException($"Printing failed: {failure.Message}", failure);
        return done!.Value;
    }

    /// <summary>
    /// For the tests: the sizes of <paramref name="pdf"/>'s pages as the system's reader shows them (device-independent
    /// pixels), read on a thread of its own in the multithreaded apartment; null where it can't read it.
    /// </summary>
    internal static List<D2D1SizeF>? PageSizesOf(byte[] pdf)
    {
        List<D2D1SizeF>? sizes = null;
        var thread = new Thread(() =>
        {
            var com = SpellChecking.CoInitializeEx(null, SpellChecking.COINIT_MULTITHREADED) >= 0;
            IPdfDocument* document = null;
            try
            {
                document = Open(pdf, out var count, out _);
                if (document is null) return;
                var read = new List<D2D1SizeF>(count);
                for (var i = 0; i < count; i++)
                {
                    IPdfPage* page = null;
                    D2D1SizeF size;
                    if (document->GetPage((uint)i, &page) < 0 || page->GetSize(&size) < 0)
                    {
                        Com.Release(ref page);
                        return;
                    }
                    Com.Release(ref page);
                    read.Add(size);
                }
                sizes = read;
            }
            finally
            {
                Com.Release(ref document);
                if (com) SpellChecking.CoUninitialize();
            }
        })
        { IsBackground = true, Name = "Cis print (tests)" };
        thread.Start();
        thread.Join();
        return sizes;
    }

    /// <summary>
    /// For the tests, the system's PDF renderer as a reader of what <c>Cis.Pdf</c> writes: page
    /// <paramref name="page"/> (from 0) of <paramref name="pdf"/> drawn at <paramref name="scale"/> pixels a point into a
    /// transparent bitmap <paramref name="width"/> × <paramref name="height"/>, its top-left corner at the page's;
    /// premultiplied B, G, R, A bytes. It draws with Direct3D's software rasterizer (WARP), the same on every machine,
    /// on a thread of its own in the multithreaded apartment; it throws where the reader can't read the PDF.
    /// </summary>
    internal static byte[] RenderPage(byte[] pdf, int page, float scale, int width, int height)
    {
        byte[]? pixels = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var com = SpellChecking.CoInitializeEx(null, SpellChecking.COINIT_MULTITHREADED) >= 0;
            IPdfDocument* document = null;
            try
            {
                document = Open(pdf, out var count, out var loadFailure);
                if (document is null) throw new InvalidOperationException(loadFailure);
                if (page >= count) throw new ArgumentOutOfRangeException(nameof(page), $"The document has {count} pages.");
                pixels = Draw(document, (uint)page, scale, width, height);
            }
            catch (Exception e)
            {
                failure = e;
            }
            finally
            {
                Com.Release(ref document);
                if (com) SpellChecking.CoUninitialize();
            }
        })
        { IsBackground = true, Name = "Cis print (tests)" };
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException($"The system's PDF renderer failed: {failure.Message}", failure);
        return pixels!;
    }

    // RenderPage's drawing: into a target bitmap, copied to one the processor reads.
    private static byte[] Draw(IPdfDocument* document, uint index, float scale, int width, int height)
    {
        ID3D11Device* d3d = null;
        IDXGIDevice* dxgi = null;
        ID2D1Device* d2d = null;
        ID2D1DeviceContext* context = null;
        IPdfRendererNative* renderer = null;
        IPdfPage* page = null;
        ID2D1Bitmap1* target = null;
        ID2D1Bitmap1* readable = null;
        try
        {
            d3d = CreateDevice(D3DDriverType.Warp);
            dxgi = Com.Query<ID3D11Device, IDXGIDevice>(d3d, IDXGIDevice.Iid);
            if (dxgi is null) throw new WindowsException("The Direct3D device has no IDXGIDevice.");
            Com.ThrowIfFailed(Direct2D.D2D1CreateDevice(dxgi, null, &d2d), "D2D1CreateDevice");
            Com.ThrowIfFailed(d2d->CreateDeviceContext(0, &context), "ID2D1Device::CreateDeviceContext");
            Com.ThrowIfFailed(Pdf.PdfCreateRenderer(dxgi, &renderer), "PdfCreateRenderer");
            Com.ThrowIfFailed(document->GetPage(index, &page), "IPdfDocument::GetPage");
            var size = new D2D1SizeU { Width = (uint)width, Height = (uint)height };
            var properties = new D2D1BitmapProperties1
            {
                Format = (uint)DxgiFormat.B8G8R8A8Unorm,
                AlphaMode = Direct2D.AlphaModePremultiplied,
                DpiX = 96,
                DpiY = 96,
                Options = Direct2D.BitmapOptionsTarget,
            };
            Com.ThrowIfFailed(context->CreateBitmap(size, null, 0, &properties, &target), "ID2D1DeviceContext::CreateBitmap");
            properties.Options = Direct2D.BitmapOptionsCpuRead | Direct2D.BitmapOptionsCannotDraw;
            Com.ThrowIfFailed(context->CreateBitmap(size, null, 0, &properties, &readable), "ID2D1DeviceContext::CreateBitmap");

            context->SetTarget(target);
            context->BeginDraw();
            var clear = default(D2D1ColorF);
            context->Clear(&clear);
            // The page is drawn at its own size in device-independent pixels, 96 an inch where a point is 1/72, scaled
            // to the pixels asked. (Asking the renderer for the page's size in pixels instead smooths images even at one
            // pixel a point, and a target of 72 × scale dots an inch draws every page wrong.)
            var points = scale * 72 / 96;
            var transform = new D2D1Matrix3x2 { M11 = points, M22 = points };
            context->SetTransform(&transform);
            var parameters = new PdfRenderParams { IgnoreHighContrast = 1 };
            var drawn = renderer->RenderPageToDeviceContext(page, context, &parameters);
            var ended = context->EndDraw();
            context->SetTarget(null);
            Com.ThrowIfFailed(drawn, "IPdfRendererNative::RenderPageToDeviceContext");
            Com.ThrowIfFailed(ended, "ID2D1DeviceContext::EndDraw");

            Com.ThrowIfFailed(readable->CopyFromBitmap(target), "ID2D1Bitmap1::CopyFromBitmap");
            D2D1MappedRect mapped;
            Com.ThrowIfFailed(readable->Map(Direct2D.MapOptionsRead, &mapped), "ID2D1Bitmap1::Map");
            var pixels = new byte[width * height * 4];
            for (var y = 0; y < height; y++)
            {
                new ReadOnlySpan<byte>(mapped.Bits + (y * mapped.Pitch), width * 4).CopyTo(pixels.AsSpan(y * width * 4));
            }
            _ = readable->Unmap();
            return pixels;
        }
        finally
        {
            Com.Release(ref readable);
            Com.Release(ref target);
            Com.Release(ref page);
            Com.Release(ref renderer);
            Com.Release(ref context);
            Com.Release(ref d2d);
            Com.Release(ref dxgi);
            Com.Release(ref d3d);
        }
    }

    /// <summary>What the print dialog answered: what to print, or why it couldn't be asked; neither where the user cancelled.</summary>
    internal sealed record DialogAnswer(Choice? Choice, string? Failure);

    /// <summary>
    /// Shows the system's print dialog on <paramref name="dialog"/>'s thread, owned by its window, for a document of
    /// <paramref name="pageCount"/> pages, starting with <paramref name="orientation"/> where it isn't automatic, until
    /// the user answers; what to print, or null where they cancelled.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The dialog is <c>PrintDlgW</c>'s, with a hook (<see cref="Hook"/>), which tells it appeared as it is made and lets
    /// it be closed as any dialog is (<c>WM_CLOSE</c>). Windows 11 shows its newer print dialog for
    /// <c>PrintDlgExW</c> and for <c>PrintDlgW</c> without a hook, always (measured on 24H2, with an empty template and an
    /// extra page given too): that one runs in another process (Explorer's), ignores the orientation the app starts it
    /// with (the settings it answers have the dialog's own), tells nothing as it appears, and stays up when its owner
    /// closes, holding the document's print open. The one shown here is in the app's process like the other dialogs,
    /// owned by the view's window, and keeps the settings it is given.
    /// </para>
    /// <para>
    /// It offers all the pages or one range of them, copies and collation as the driver does them, and no selection,
    /// which a PDF has none of. Printing to a file is hidden: the job goes to the printer the dialog names (Microsoft
    /// Print to PDF asks where to save its file).
    /// </para>
    /// </remarks>
    internal static DialogAnswer? ShowDialog(WinDialog dialog, int pageCount, PrintOrientation orientation)
    {
        var (devMode, devNames) = orientation != PrintOrientation.Automatic && DefaultPrinter() is { } printer ? Preset(printer, orientation) : (0, 0);
        var self = GCHandle.Alloc(dialog);
        var lastPage = (ushort)Math.Min(pageCount, ushort.MaxValue);
        var asked = new PRINTDLGW
        {
            lStructSize = (uint)sizeof(PRINTDLGW),
            hwndOwner = dialog.Owner,
            hDevMode = devMode,
            hDevNames = devNames,
            Flags = Printing.PD_NOSELECTION | Printing.PD_USEDEVMODECOPIESANDCOLLATE | Printing.PD_NOWARNING | Printing.PD_HIDEPRINTTOFILE
                | Printing.PD_ENABLEPRINTHOOK,
            nFromPage = 1,
            nToPage = lastPage,
            nMinPage = 1,
            nMaxPage = lastPage,
            nCopies = 1,
            lCustData = GCHandle.ToIntPtr(self),
            lpfnPrintHook = &Hook,
        };
        try
        {
            if (Printing.PrintDlgW(&asked) == 0)
            {
                switch (Printing.CommDlgExtendedError())
                {
                    case 0:
                        return null;
                    case Printing.PDERR_NODEFAULTPRN:
                        return new DialogAnswer(null, "No printer is installed.");
                    case var error:
                        throw new WindowsException($"PrintDlgW failed (common dialog error 0x{error:X}).");
                }
            }
            if (asked.hDevNames == 0) return null;
            List<(int, int)>? pages = (asked.Flags & Printing.PD_PAGENUMS) == 0 ? null : [RangeOf(asked.nFromPage, asked.nToPage)];
            return new DialogAnswer(new Choice(PrinterOf(asked.hDevNames), SettingsOf(asked.hDevMode), pages), null);
        }
        finally
        {
            if (asked.hDevMode != 0) _ = Kernel32.GlobalFree(asked.hDevMode);
            if (asked.hDevNames != 0) _ = Kernel32.GlobalFree(asked.hDevNames);
            if (asked.hDC != 0) _ = Gdi32.DeleteDC(asked.hDC);
            self.Free();
        }
    }

    /// <summary>The range the dialog answered (numbered from 1, either way round) as the print's (from 0, first to last).</summary>
    internal static (int First, int Last) RangeOf(ushort from, ushort to) =>
        from <= to ? (from - 1, to - 1) : (to - 1, from - 1);

    /// <summary>
    /// The print dialog's hook: as the dialog is made (<c>WM_INITDIALOG</c>, whose lParam is its <see cref="PRINTDLGW"/>),
    /// tells its window (<see cref="WinDialog.Appeared"/>), and closes it if it was given up meanwhile; everything is
    /// left to the dialog.
    /// </summary>
    [UnmanagedCallersOnly]
    private static nuint Hook(nint window, uint message, nuint wParam, nint lParam)
    {
        try
        {
            if (message == User32.WM_INITDIALOG && GCHandle.FromIntPtr(((PRINTDLGW*)lParam)->lCustData).Target is WinDialog dialog)
            {
                dialog.Appeared(window);
                if (dialog.Abandoned) dialog.Close(window);
                // Nonzero: the dialog puts the keyboard on its first control, as it would without a hook.
                return 1;
            }
        }
        catch (Exception e)
        {
            WinPlatform.ReportFailure(e);
        }
        return 0;
    }

    /// <summary>
    /// The settings and the printer's names (both in movable memory the dialog takes) for the dialog to start with:
    /// <paramref name="printer"/>'s defaults, turned as <paramref name="orientation"/> says, as its driver merges them;
    /// zeros where its settings can't be read.
    /// </summary>
    internal static (nint DevMode, nint DevNames) Preset(string printer, PrintOrientation orientation)
    {
        if (SettingsFor(printer, orientation, null, PrintSides.PrinterDefault) is not { } settings) return (0, 0);
        var devMode = Kernel32.GlobalAlloc(Kernel32.GMEM_MOVEABLE | Kernel32.GMEM_ZEROINIT, (nuint)settings.Length);
        if (devMode == 0) return (0, 0);
        settings.CopyTo(new Span<byte>(Kernel32.GlobalLock(devMode), settings.Length));
        _ = Kernel32.GlobalUnlock(devMode);
        return (devMode, DevNamesOf(printer));
    }

    /// <summary>
    /// The settings (a <c>DEVMODEW</c>) <paramref name="printer"/> has by default, with the orientation, copies (whole,
    /// one after another) and sides given, each left as it is where it isn't, as the printer's driver takes them: what it
    /// can't do it leaves out. Null where the printer can't be reached.
    /// </summary>
    internal static byte[]? SettingsFor(string printer, PrintOrientation orientation, int? copies, PrintSides sides)
    {
        nint handle;
        if (Printing.OpenPrinterW(printer, &handle, null) == 0) return null;
        try
        {
            var size = Printing.DocumentPropertiesW(0, handle, printer, null, null, 0);
            if (size < Printing.DevModeSize) return null;
            var defaults = new byte[size];
            var merged = new byte[size];
            fixed (byte* read = defaults)
            fixed (byte* taken = merged)
            {
                if (Printing.DocumentPropertiesW(0, handle, printer, read, null, Printing.DM_OUT_BUFFER) < 0) return null;
                if (orientation != PrintOrientation.Automatic)
                {
                    Set(read, Printing.DM_ORIENTATION, Printing.DevModeOrientationOffset,
                        orientation == PrintOrientation.Landscape ? Printing.DMORIENT_LANDSCAPE : Printing.DMORIENT_PORTRAIT);
                }
                if (copies is { } count)
                {
                    Set(read, Printing.DM_COPIES, Printing.DevModeCopiesOffset, (short)count);
                    Set(read, Printing.DM_COLLATE, Printing.DevModeCollateOffset, Printing.DMCOLLATE_TRUE);
                }
                if (sides != PrintSides.PrinterDefault)
                {
                    Set(read, Printing.DM_DUPLEX, Printing.DevModeDuplexOffset, sides switch
                    {
                        PrintSides.LongEdge => Printing.DMDUP_VERTICAL,
                        PrintSides.ShortEdge => Printing.DMDUP_HORIZONTAL,
                        _ => Printing.DMDUP_SIMPLEX,
                    });
                }
                return Printing.DocumentPropertiesW(0, handle, printer, taken, read, Printing.DM_IN_BUFFER | Printing.DM_OUT_BUFFER) < 0 ? null : merged;
            }
        }
        finally
        {
            _ = Printing.ClosePrinter(handle);
        }

        static void Set(byte* devMode, uint field, int offset, short value)
        {
            *(uint*)(devMode + Printing.DevModeFieldsOffset) |= field;
            *(short*)(devMode + offset) = value;
        }
    }

    /// <summary>A <c>DEVNAMES</c> naming <paramref name="printer"/> (its driver <c>winspool</c>, no port) in movable memory.</summary>
    private static nint DevNamesOf(string printer)
    {
        const string Driver = "winspool";
        // Four offsets, in characters from the start, then the strings, each ended by a null.
        var length = 4 + Driver.Length + 1 + printer.Length + 1 + 1;
        var memory = Kernel32.GlobalAlloc(Kernel32.GMEM_MOVEABLE | Kernel32.GMEM_ZEROINIT, (nuint)(length * sizeof(char)));
        if (memory == 0) return 0;
        var names = (char*)Kernel32.GlobalLock(memory);
        names[0] = (char)4;
        names[1] = (char)(4 + Driver.Length + 1);
        names[2] = (char)(names[1] + printer.Length + 1);
        Driver.AsSpan().CopyTo(new Span<char>(names + names[0], Driver.Length));
        printer.AsSpan().CopyTo(new Span<char>(names + names[1], printer.Length));
        _ = Kernel32.GlobalUnlock(memory);
        return memory;
    }

    /// <summary>The user's default printer; null where there is none.</summary>
    internal static string? DefaultPrinter()
    {
        var name = stackalloc char[512];
        uint length = 512;
        return Printing.GetDefaultPrinterW(name, &length) != 0 && length > 1 ? new string(name, 0, (int)length - 1) : null;
    }

    /// <summary>The settings the dialog answered: the <c>DEVMODEW</c> and its driver's bytes after it (its own size, not the memory's, which may be larger).</summary>
    private static byte[]? SettingsOf(nint memory)
    {
        if (memory == 0) return null;
        var devMode = (byte*)Kernel32.GlobalLock(memory);
        try
        {
            var size = *(ushort*)(devMode + Printing.DevModeSizeOffset) + *(ushort*)(devMode + Printing.DevModeDriverExtraOffset);
            return new ReadOnlySpan<byte>(devMode, (int)Math.Min((nuint)size, Kernel32.GlobalSize(memory))).ToArray();
        }
        finally
        {
            _ = Kernel32.GlobalUnlock(memory);
        }
    }

    /// <summary>The printer's name a <c>DEVNAMES</c> holds: its device name, at the offset (in characters) its second field gives.</summary>
    private static string PrinterOf(nint memory)
    {
        var names = (ushort*)Kernel32.GlobalLock(memory);
        try
        {
            return new string((char*)names + names[1]);
        }
        finally
        {
            _ = Kernel32.GlobalUnlock(memory);
        }
    }

    /// <summary>
    /// The document <paramref name="bytes"/> hold, loaded by the system's reader, with its page count, which the caller
    /// owns; null, with why in <paramref name="failure"/>, where it couldn't read it or it has no pages.
    /// </summary>
    private static IPdfDocument* Open(ReadOnlySpan<byte> bytes, out int pageCount, out string? failure)
    {
        pageCount = 0;
        IPdfDocument* document = null;
        try
        {
            document = LoadDocument(bytes, out failure);
            uint count = 0;
            if (document is not null && document->GetPageCount(&count) >= 0 && count > 0)
            {
                pageCount = (int)count;
                var loaded = document;
                document = null;
                return loaded;
            }
            failure ??= "The document has no pages.";
            return null;
        }
        catch (Exception e) when (e is WindowsException or DllNotFoundException or EntryPointNotFoundException)
        {
            failure = $"The system's PDF reader failed: {e.Message}";
            return null;
        }
        finally
        {
            Com.Release(ref document);
        }
    }

    /// <summary>
    /// The document <paramref name="bytes"/> hold, loaded by the system's reader, which the caller owns; null, with why
    /// in <paramref name="failure"/>, where it couldn't read it.
    /// </summary>
    private static IPdfDocument* LoadDocument(ReadOnlySpan<byte> bytes, out string? failure)
    {
        failure = null;
        var memory = Kernel32.GlobalAlloc(Kernel32.GMEM_MOVEABLE, (nuint)bytes.Length);
        if (memory == 0) throw new WindowsException("GlobalAlloc failed for the document.");
        var held = Kernel32.GlobalLock(memory);
        bytes.CopyTo(new Span<byte>(held, bytes.Length));
        _ = Kernel32.GlobalUnlock(memory);
        IStream* stream = null;
        IUnknown* random = null;
        IPdfDocumentStatics* statics = null;
        IAsyncOperationOfPdfDocument* operation = null;
        try
        {
            var hr = Ole32.CreateStreamOnHGlobal(memory, 1, &stream);
            if (hr < 0)
            {
                _ = Kernel32.GlobalFree(memory);
                throw Com.Failure(hr, "CreateStreamOnHGlobal");
            }
            var iid = Shcore.IRandomAccessStreamIID;
            Com.ThrowIfFailed(Shcore.CreateRandomAccessStreamOverStream(stream, Shcore.BSOS_DEFAULT, &iid, (void**)&random), "CreateRandomAccessStreamOverStream");
            statics = Toasts.Factory<IPdfDocumentStatics>(Pdf.DocumentClass, IPdfDocumentStatics.IID);
            Com.ThrowIfFailed(statics->LoadFromStreamAsync(random, &operation), "PdfDocument.LoadFromStreamAsync");
            using var ended = new ManualResetEventSlim();
            var handler = new DocumentLoaded(ended);
            var native = ComObjects.InterfaceOf<IPdfDocumentLoadedHandler>(handler);
            try
            {
                Com.ThrowIfFailed(operation->PutCompleted(native), "IAsyncOperation<PdfDocument>::put_Completed");
            }
            finally
            {
                _ = ((IUnknown*)native)->Release();
            }
            ended.Wait();
            IPdfDocument* document = null;
            hr = operation->GetResults(&document);
            if (hr < 0 || handler.Status != Sharing.AsyncStatusCompleted || document is null)
            {
                Com.Release(ref document);
                failure = "The document isn't a PDF this system can read.";
                return null;
            }
            return document;
        }
        finally
        {
            Com.Release(ref operation);
            Com.Release(ref statics);
            Com.Release(ref random);
            Com.Release(ref stream);
        }
    }

    /// <summary>
    /// Sends the pages <paramref name="choice"/> says of <paramref name="document"/> to its printer as a job named
    /// <paramref name="title"/>, its output to <paramref name="output"/> where not null; what came of it once the job has
    /// them all or ended, and in <paramref name="told"/> how the job told it ended (null where it can't tell). A job not
    /// handed all its pages (drawing one failed) is cancelled: no printer prints part of a document.
    /// </summary>
    private static PrintResult Print(IPdfDocument* document, int pageCount, Choice choice, string title, PrintOrientation orientation, IStream* output, out int? told)
    {
        told = null;
        if (Paper.Of(choice.Printer, choice.DevMode) is not { } paper)
            return PrintResult.Failed($"The printer {choice.Printer} can't be reached.");
        IStream* ticket = null;
        IPrintDocumentPackageTargetFactory* factory = null;
        IPrintDocumentPackageTarget* target = null;
        IConnectionPoint* point = null;
        uint cookie = 0;
        ID3D11Device* d3d = null;
        IDXGIDevice* dxgi = null;
        ID2D1Device* d2d = null;
        ID2D1DeviceContext* context = null;
        IPdfRendererNative* renderer = null;
        IUnknown* imaging = null;
        ID2D1PrintControl* control = null;
        var status = new JobStatus();
        var handed = false;
        try
        {
            if (choice.DevMode is { } devMode) ticket = TicketOf(choice.Printer, devMode);
            var clsid = Printing.PrintDocumentPackageTargetFactoryCLSID;
            var iid = IPrintDocumentPackageTargetFactory.IID;
            Com.ThrowIfFailed(Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&factory), "CoCreateInstance(PrintDocumentPackageTargetFactory)");
            fixed (char* printer = choice.Printer)
            fixed (char* job = title)
            {
                var made = factory->CreateDocumentPackageTargetForPrintJob(printer, job, output, ticket, &target);
                // The printer asks before the job is made (Microsoft Print to PDF where to save its file), and the user cancelled.
                if (made is Printing.HResultPrintCancelled or Printing.HResultCancelled) return PrintResult.Cancelled;
                Com.ThrowIfFailed(made, "CreateDocumentPackageTargetForPrintJob");
            }
            point = Listen(target, status, out cookie);

            d3d = CreateDevice();
            dxgi = Com.Query<ID3D11Device, IDXGIDevice>(d3d, IDXGIDevice.Iid);
            if (dxgi is null) throw new WindowsException("The Direct3D device has no IDXGIDevice.");
            Com.ThrowIfFailed(Direct2D.D2D1CreateDevice(dxgi, null, &d2d), "D2D1CreateDevice");
            Com.ThrowIfFailed(d2d->CreateDeviceContext(0, &context), "ID2D1Device::CreateDeviceContext");
            Com.ThrowIfFailed(Pdf.PdfCreateRenderer(dxgi, &renderer), "PdfCreateRenderer");
            var wicClsid = Printing.WICImagingFactoryCLSID;
            var wicIid = Printing.IWICImagingFactoryIID;
            Com.ThrowIfFailed(Ole32.CoCreateInstance(&wicClsid, null, Ole32.CLSCTX_INPROC_SERVER, &wicIid, (void**)&imaging), "CoCreateInstance(WICImagingFactory)");
            var properties = new D2D1PrintControlProperties { FontSubset = Direct2D.PrintFontSubsetDefault, RasterDpi = 150, ColorSpace = Direct2D.ColorSpaceSrgb };
            Com.ThrowIfFailed(d2d->CreatePrintControl((void*)imaging, target, &properties, &control), "ID2D1Device::CreatePrintControl");

            foreach (var index in PagesOf(choice.Pages, pageCount))
            {
                AddPage(document, (uint)index, context, renderer, control, paper, orientation == PrintOrientation.Automatic);
            }
            Com.ThrowIfFailed(control->Close(), "ID2D1PrintControl::Close");
            handed = true;
            if (point is null) return PrintResult.Printed;
            var ended = status.Wait();
            told = ended.Completion;
            return ended.Completion switch
            {
                Printing.PrintDocumentPackageCompletion_Completed => PrintResult.Printed,
                Printing.PrintDocumentPackageCompletion_Canceled => PrintResult.Cancelled,
                _ => PrintResult.Failed($"The print job failed (0x{ended.PackageStatus:X8})."),
            };
        }
        finally
        {
            if (!handed && target is not null) _ = target->Cancel();
            if (point is not null)
            {
                _ = point->Unadvise(cookie);
                Com.Release(ref point);
            }
            Com.Release(ref control);
            Com.Release(ref imaging);
            Com.Release(ref renderer);
            Com.Release(ref context);
            Com.Release(ref d2d);
            Com.Release(ref dxgi);
            Com.Release(ref d3d);
            Com.Release(ref target);
            Com.Release(ref factory);
            Com.Release(ref ticket);
        }
    }

    /// <summary>The pages to print, numbered from 0, in order: those of <paramref name="ranges"/> within the document, or all.</summary>
    internal static IEnumerable<int> PagesOf(IReadOnlyList<(int First, int Last)>? ranges, int count)
    {
        if (ranges is null)
        {
            for (var i = 0; i < count; i++) yield return i;
            yield break;
        }
        foreach (var (first, last) in ranges)
        {
            for (var i = Math.Max(first, 0); i <= Math.Min(last, count - 1); i++) yield return i;
        }
    }

    // Draws page index of the document into a command list, as large as the paper's printable area holds, and adds it.
    private static void AddPage(IPdfDocument* document, uint index, ID2D1DeviceContext* context, IPdfRendererNative* renderer, ID2D1PrintControl* control, Paper paper, bool mayTurn)
    {
        IPdfPage* page = null;
        ID2D1CommandList* list = null;
        try
        {
            Com.ThrowIfFailed(document->GetPage(index, &page), "IPdfDocument::GetPage");
            D2D1SizeF size;
            Com.ThrowIfFailed(page->GetSize(&size), "IPdfPage::get_Size");
            Com.ThrowIfFailed(context->CreateCommandList(&list), "ID2D1DeviceContext::CreateCommandList");
            context->SetTarget(list);
            context->BeginDraw();
            var transform = Placement(size.Width, size.Height, paper.Printable, mayTurn);
            context->SetTransform(&transform);
            var parameters = new PdfRenderParams
            {
                BackgroundColor = new D2D1ColorF { R = 1, G = 1, B = 1, A = 1 },
                IgnoreHighContrast = 1,
            };
            var drawn = renderer->RenderPageToDeviceContext(page, context, &parameters);
            var hr = context->EndDraw();
            context->SetTarget(null);
            Com.ThrowIfFailed(drawn, "IPdfRendererNative::RenderPageToDeviceContext");
            Com.ThrowIfFailed(hr, "ID2D1DeviceContext::EndDraw");
            Com.ThrowIfFailed(list->Close(), "ID2D1CommandList::Close");
            Com.ThrowIfFailed(control->AddPage(list, paper.Size, null), "ID2D1PrintControl::AddPage");
        }
        finally
        {
            Com.Release(ref list);
            Com.Release(ref page);
        }
    }

    /// <summary>
    /// The transform putting a page of <paramref name="width"/> × <paramref name="height"/> in <paramref name="area"/>:
    /// as large as it holds, centered; turned a quarter counterclockwise (its top to the area's left) where
    /// <paramref name="mayTurn"/> and it is larger so.
    /// </summary>
    internal static D2D1Matrix3x2 Placement(float width, float height, D2D1RectF area, bool mayTurn)
    {
        var areaWidth = area.Right - area.Left;
        var areaHeight = area.Bottom - area.Top;
        var upright = Math.Min(areaWidth / width, areaHeight / height);
        var turned = Math.Min(areaWidth / height, areaHeight / width);
        if (mayTurn && turned > upright * 1.0001f)
        {
            var x = area.Left + ((areaWidth - (height * turned)) / 2);
            var y = area.Top + ((areaHeight - (width * turned)) / 2);
            // (px, py) → (x + s·py, y + s·(width − px)).
            return new D2D1Matrix3x2 { M11 = 0, M12 = -turned, M21 = turned, M22 = 0, Dx = x, Dy = y + (turned * width) };
        }
        return new D2D1Matrix3x2
        {
            M11 = upright,
            M22 = upright,
            Dx = area.Left + ((areaWidth - (width * upright)) / 2),
            Dy = area.Top + ((areaHeight - (height * upright)) / 2),
        };
    }

    /// <summary>
    /// A device on <paramref name="driver"/>'s adapter, the hardware's by default, or the software one (WARP) where there
    /// is none: what the PDF renderer and Direct2D draw with. The caller owns it.
    /// </summary>
    private static ID3D11Device* CreateDevice(D3DDriverType driver = D3DDriverType.Hardware)
    {
        var levels = stackalloc D3DFeatureLevel[] { D3DFeatureLevel.Level11_0, D3DFeatureLevel.Level10_1, D3DFeatureLevel.Level10_0 };
        ID3D11Device* device = null;
        var hr = D3D11.D3D11CreateDevice(null, driver, 0, D3D11CreateDeviceFlags.BgraSupport, levels, 3, D3D11.SdkVersion, &device, null, null);
        if (hr < 0 && driver != D3DDriverType.Warp) hr = D3D11.D3D11CreateDevice(null, D3DDriverType.Warp, 0, D3D11CreateDeviceFlags.BgraSupport, levels, 3, D3D11.SdkVersion, &device, null, null);
        Com.ThrowIfFailed(hr, "D3D11CreateDevice");
        return device;
    }

    /// <summary>The job's print ticket: <paramref name="devMode"/>'s settings, as the print schema writes them; the caller owns it.</summary>
    private static IStream* TicketOf(string printer, byte[] devMode)
    {
        nint provider = 0;
        Com.ThrowIfFailed(Printing.PTOpenProvider(printer, 1, &provider), "PTOpenProvider");
        IStream* ticket = null;
        try
        {
            Com.ThrowIfFailed(Ole32.CreateStreamOnHGlobal(0, 1, &ticket), "CreateStreamOnHGlobal");
            fixed (byte* settings = devMode)
            {
                Com.ThrowIfFailed(Printing.PTConvertDevModeToPrintTicket(provider, (uint)devMode.Length, settings, Printing.PTJobScope, ticket), "PTConvertDevModeToPrintTicket");
            }
            Com.ThrowIfFailed(ticket->Seek(0, IStream.STREAM_SEEK_SET, null), "IStream::Seek");
            var given = ticket;
            ticket = null;
            return given;
        }
        finally
        {
            Com.Release(ref ticket);
            _ = Printing.PTCloseProvider(provider);
        }
    }

    // Has the job tell status of its progress; no point where it has none to tell through.
    private static IConnectionPoint* Listen(IPrintDocumentPackageTarget* target, JobStatus status, out uint cookie)
    {
        cookie = 0;
        var container = Com.Query<IPrintDocumentPackageTarget, IConnectionPointContainer>(target, IConnectionPointContainer.IID);
        if (container is null) return null;
        IConnectionPoint* point = null;
        var sink = ComObjects.InterfaceOf<IPrintDocumentPackageStatusEvent>(new StatusSink(status));
        try
        {
            var iid = s_statusEventIID;
            if (container->FindConnectionPoint(&iid, &point) < 0 || point is null) return null;
            uint advised;
            if (point->Advise(sink, &advised) < 0)
            {
                Com.Release(ref point);
                return null;
            }
            cookie = advised;
            return point;
        }
        finally
        {
            _ = ((IUnknown*)sink)->Release();
            Com.Release(ref container);
        }
    }

    /// <summary>The paper a printer's settings give: its whole size and the area it prints, in device-independent pixels.</summary>
    internal readonly record struct Paper(D2D1SizeF Size, D2D1RectF Printable)
    {
        /// <summary>The paper of <paramref name="printer"/> with <paramref name="devMode"/>'s settings (its defaults for null); null where it can't be reached.</summary>
        public static Paper? Of(string printer, byte[]? devMode)
        {
            nint context;
            fixed (byte* settings = devMode)
            {
                context = Printing.CreateICW("WINSPOOL", printer, null, settings);
            }
            if (context == 0) return null;
            try
            {
                float dpiX = Printing.GetDeviceCaps(context, Printing.LOGPIXELSX);
                float dpiY = Printing.GetDeviceCaps(context, Printing.LOGPIXELSY);
                if (dpiX <= 0 || dpiY <= 0) return null;
                var x = 96 / dpiX;
                var y = 96 / dpiY;
                var size = new D2D1SizeF { Width = Printing.GetDeviceCaps(context, Printing.PHYSICALWIDTH) * x, Height = Printing.GetDeviceCaps(context, Printing.PHYSICALHEIGHT) * y };
                var left = Printing.GetDeviceCaps(context, Printing.PHYSICALOFFSETX) * x;
                var top = Printing.GetDeviceCaps(context, Printing.PHYSICALOFFSETY) * y;
                var printable = new D2D1RectF
                {
                    Left = left,
                    Top = top,
                    Right = left + (Printing.GetDeviceCaps(context, Printing.HORZRES) * x),
                    Bottom = top + (Printing.GetDeviceCaps(context, Printing.VERTRES) * y),
                };
                if (size.Width <= 0 || size.Height <= 0 || printable.Right <= printable.Left || printable.Bottom <= printable.Top) return null;
                return new Paper(size, printable);
            }
            finally
            {
                _ = Gdi32.DeleteDC(context);
            }
        }
    }

    /// <summary>The job's progress as it last told, and a wait for its end.</summary>
    private sealed class JobStatus
    {
        private readonly TaskCompletionSource<PrintDocumentPackageStatus> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Told(PrintDocumentPackageStatus status)
        {
            if (status.Completion != Printing.PrintDocumentPackageCompletion_InProgress) _ended.TrySetResult(status);
        }

        public PrintDocumentPackageStatus Wait() => _ended.Task.Result;
    }

    [GeneratedComClass]
    private sealed partial class StatusSink(JobStatus status) : IPrintDocumentPackageStatusEvent
    {
        public int GetTypeInfoCount(uint* count)
        {
            *count = 0;
            return Ole32.NOERROR;
        }

        public int GetTypeInfo(uint index, uint locale, void** info) => Ole32.E_NOTIMPL;

        public int GetIDsOfNames(Guid* iid, char** names, uint count, uint locale, int* ids) => Ole32.E_NOTIMPL;

        public int Invoke(int member, Guid* iid, uint locale, ushort flags, void* parameters, void* result, void* exception, uint* argument) => Ole32.E_NOTIMPL;

        public int PackageStatusUpdated(PrintDocumentPackageStatus* packageStatus)
        {
            status.Told(*packageStatus);
            return Ole32.NOERROR;
        }
    }

    [GeneratedComClass]
    private sealed partial class DocumentLoaded(ManualResetEventSlim ended) : IPdfDocumentLoadedHandler, IAgileObject
    {
        public int Status { get; private set; }

        public int Invoke(IAsyncOperationOfPdfDocument* operation, int status)
        {
            Status = status;
            ended.Set();
            return Ole32.NOERROR;
        }
    }
}

/// <summary>The system's PDF reader loaded a document, or couldn't (<c>AsyncOperationCompletedHandler&lt;PdfDocument&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("8d4950b3-629d-5d7d-84cc-04c0dcf7942b")]
internal unsafe partial interface IPdfDocumentLoadedHandler
{
    [PreserveSig]
    int Invoke(IAsyncOperationOfPdfDocument* operation, int status);
}

/// <summary>
/// A print job's progress (<c>IPrintDocumentPackageStatusEvent</c>, DocumentTarget.h): an <c>IDispatch</c> whose own
/// method the job calls through the vtable, as the system's printing samples have it, <c>Invoke</c> unused.
/// </summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("ed90c8ad-5c34-4d05-a1ec-0e8a9b3ad7af")]
internal unsafe partial interface IPrintDocumentPackageStatusEvent
{
    [PreserveSig]
    int GetTypeInfoCount(uint* count);

    [PreserveSig]
    int GetTypeInfo(uint index, uint locale, void** info);

    [PreserveSig]
    int GetIDsOfNames(Guid* iid, char** names, uint count, uint locale, int* ids);

    [PreserveSig]
    int Invoke(int member, Guid* iid, uint locale, ushort flags, void* parameters, void* result, void* exception, uint* argument);

    [PreserveSig]
    int PackageStatusUpdated(PrintDocumentPackageStatus* packageStatus);
}
