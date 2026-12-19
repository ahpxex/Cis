using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// The system's PDF reader (<c>Windows.Data.Pdf</c>, windows.data.pdf.h) and its renderer into Direct2D
/// (windows.data.pdf.interop.h): what a print draws its pages with. The generic interfaces' ids are those of their
/// instances, <c>IAsyncOperation&lt;PdfDocument&gt;</c> and its completed handler, as windows.data.pdf.h gives them.
/// </summary>
internal static unsafe partial class Pdf
{
    /// <summary>The runtime class whose statics load documents.</summary>
    public const string DocumentClass = "Windows.Data.Pdf.PdfDocument";

    /// <summary><c>IAsyncOperation&lt;PdfDocument&gt;</c>.</summary>
    public static readonly Guid DocumentOperationIID = new(0xD6B166EC, 0x099A, 0x5EE2, 0xAD, 0x2E, 0xF4, 0xC8, 0x86, 0x14, 0xAA, 0xBB);

    /// <summary>
    /// A renderer drawing PDF pages with <paramref name="device"/> (the Direct3D device the Direct2D device context
    /// drawn into is made over), which the caller owns.
    /// </summary>
    [LibraryImport("Windows.Data.Pdf.dll")]
    public static partial int PdfCreateRenderer(IDXGIDevice* device, IPdfRendererNative** renderer);
}

/// <summary>How a page is drawn (<c>PDF_RENDER_PARAMS</c>): the whole page where the source is empty, at its own size where the destination is 0.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PdfRenderParams
{
    /// <summary>The part of the page drawn, in its device-independent pixels; all 0 for the whole page.</summary>
    public D2D1RectF SourceRect;

    /// <summary>The width the page is drawn at; 0 for its own (or as the height scales it).</summary>
    public uint DestinationWidth;

    /// <summary>The height the page is drawn at; 0 for its own (or as the width scales it).</summary>
    public uint DestinationHeight;

    /// <summary>What the page is drawn on.</summary>
    public D2D1ColorF BackgroundColor;

    /// <summary>Whether the page keeps its colors when the user has a contrast theme on (BOOLEAN: 1 keeps them).</summary>
    public byte IgnoreHighContrast;
}

/// <summary>Draws PDF pages with Direct2D (<c>IPdfRendererNative</c>).</summary>
internal unsafe struct IPdfRendererNative
{
    /// <summary>
    /// Draws <paramref name="page"/> (an <c>IPdfPage</c>) into <paramref name="context"/>, which is between its
    /// <c>BeginDraw</c> and <c>EndDraw</c>, through its transform.
    /// </summary>
    public int RenderPageToDeviceContext(IPdfPage* page, ID2D1DeviceContext* context, PdfRenderParams* parameters) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IPdfRendererNative*, IPdfPage*, ID2D1DeviceContext*, PdfRenderParams*, int>)Com.Slot(ref this, 4))(Com.This(ref this), page, context, parameters);
}

/// <summary>Loading PDF documents (<c>IPdfDocumentStatics</c>: IInspectable's 6 slots, then its own).</summary>
internal unsafe struct IPdfDocumentStatics
{
    public static readonly Guid IID = new(0x433A0B5F, 0xC007, 0x4788, 0x90, 0xF2, 0x08, 0x14, 0x3D, 0x92, 0x25, 0x99);

    /// <summary>
    /// Starts loading the document <paramref name="stream"/> (an <c>IRandomAccessStream</c>) holds; the operation
    /// (<see cref="Pdf.DocumentOperationIID"/>), which the caller owns, ends with it or the failure.
    /// </summary>
    public int LoadFromStreamAsync(void* stream, IAsyncOperationOfPdfDocument** operation) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IPdfDocumentStatics*, void*, IAsyncOperationOfPdfDocument**, int>)Com.Slot(ref this, 8))(Com.This(ref this), stream, operation);
}

/// <summary>Loading a document (<c>IAsyncOperation&lt;PdfDocument&gt;</c>).</summary>
internal unsafe struct IAsyncOperationOfPdfDocument
{
    /// <summary>The handler called once, as the operation ends (at once if it has); set only once.</summary>
    public int PutCompleted(void* handler) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAsyncOperationOfPdfDocument*, void*, int>)Com.Slot(ref this, 6))(Com.This(ref this), handler);

    /// <summary>The document, which the caller owns; the failure if it failed.</summary>
    public int GetResults(IPdfDocument** document) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IAsyncOperationOfPdfDocument*, IPdfDocument**, int>)Com.Slot(ref this, 8))(Com.This(ref this), document);
}

/// <summary>A PDF document (<c>IPdfDocument</c>).</summary>
internal unsafe struct IPdfDocument
{
    /// <summary>Page <paramref name="index"/>, from 0, which the caller owns.</summary>
    public int GetPage(uint index, IPdfPage** page) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IPdfDocument*, uint, IPdfPage**, int>)Com.Slot(ref this, 6))(Com.This(ref this), index, page);

    public int GetPageCount(uint* count) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IPdfDocument*, uint*, int>)Com.Slot(ref this, 7))(Com.This(ref this), count);
}

/// <summary>A page of a PDF document (<c>IPdfPage</c>).</summary>
internal unsafe struct IPdfPage
{
    /// <summary>
    /// The page's size as it is shown, in device-independent pixels: its crop box (its media box where it has none),
    /// turned as its rotation says.
    /// </summary>
    public int GetSize(D2D1SizeF* size) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IPdfPage*, D2D1SizeF*, int>)Com.Slot(ref this, 10))(Com.This(ref this), size);
}
