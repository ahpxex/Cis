using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Cis.Interop.ObjC;
using Cis.Testing;

namespace Cis.Pdf.Tests;

/// <summary>
/// macOS's own PDF implementations as independent readers of what the writer makes: CoreGraphics draws a page into a
/// bitmap, and PDFKit extracts and searches the text, as Preview does.
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe partial class Quartz
{
    private const string CoreGraphics = Frameworks.CoreGraphics;
    private const string PdfKitPath = "/System/Library/Frameworks/PDFKit.framework/PDFKit";

    // kCGImageAlphaPremultipliedFirst | kCGBitmapByteOrder32Little: B, G, R, A bytes, premultiplied, as the renderers write.
    private const uint PremultipliedBgra = 2 | (2 << 12);

    private static readonly Lazy<nint> s_srgb = new(() =>
    {
        var name = *(nint*)NativeLibrary.GetExport(NativeLibrary.Load(CoreGraphics), "kCGColorSpaceSRGB");
        return CGColorSpaceCreateWithName(name);
    });

    private static readonly Lazy<nint> s_pdfKit = new(() => NativeLibrary.Load(PdfKitPath));

    /// <summary>How many pages CoreGraphics finds in <paramref name="pdf"/>; throws if it can't open it.</summary>
    public static int PageCount(ReadOnlySpan<byte> pdf)
    {
        var document = Open(pdf);
        try
        {
            return (int)CGPDFDocumentGetNumberOfPages(document);
        }
        finally
        {
            CGPDFDocumentRelease(document);
        }
    }

    /// <summary>
    /// Draws page <paramref name="page"/> (from 1) of <paramref name="pdf"/> at <paramref name="scale"/> pixels a
    /// point into a transparent sRGB bitmap <paramref name="width"/> x <paramref name="height"/>, its top-left corner
    /// at the page's; premultiplied BGRA.
    /// </summary>
    public static RenderedImage Render(ReadOnlySpan<byte> pdf, int page, float scale, int width, int height)
    {
        var document = Open(pdf);
        var pixels = new byte[width * height * 4];
        try
        {
            var handle = CGPDFDocumentGetPage(document, (nuint)page);
            if (handle == 0) throw new InvalidOperationException($"CoreGraphics finds no page {page}.");
            var box = CGPDFPageGetBoxRect(handle, 0);
            fixed (byte* p = pixels)
            {
                var context = CGBitmapContextCreate(p, (nuint)width, (nuint)height, 8, (nuint)(width * 4), s_srgb.Value, PremultipliedBgra);
                if (context == 0) throw new InvalidOperationException("CoreGraphics made no bitmap context.");
                try
                {
                    // Glyphs as their outlines where the PDF puts them: no font smoothing (dilation), and positions
                    // not rounded to the pixel or quantized to a fraction of one.
                    CGContextSetAllowsFontSmoothing(context, 0);
                    CGContextSetShouldSmoothFonts(context, 0);
                    CGContextSetAllowsFontSubpixelPositioning(context, 1);
                    CGContextSetShouldSubpixelPositionFonts(context, 1);
                    CGContextSetAllowsFontSubpixelQuantization(context, 0);
                    CGContextSetShouldSubpixelQuantizeFonts(context, 0);
                    // The bitmap's y points up: its top row is the page's top at this scale.
                    CGContextTranslateCTM(context, 0, height);
                    CGContextScaleCTM(context, scale, -scale);
                    CGContextTranslateCTM(context, 0, box.Height);
                    CGContextScaleCTM(context, 1, -1);
                    CGContextTranslateCTM(context, -box.X, -box.Y);
                    CGContextDrawPDFPage(context, handle);
                    CGContextFlush(context);
                }
                finally
                {
                    CGContextRelease(context);
                }
            }
        }
        finally
        {
            CGPDFDocumentRelease(document);
        }
        return new RenderedImage(pixels, width, height);
    }

    /// <summary>The text PDFKit reads from each page of <paramref name="pdf"/>, as copying a whole page gives it.</summary>
    public static string[] PageTexts(ReadOnlySpan<byte> pdf)
    {
        using var pool = AutoreleasePool.Push();
        var document = OpenPdfKit(pdf);
        try
        {
            var count = (int)Msg.Send(document, Sel.Get("pageCount"));
            var texts = new string[count];
            for (var i = 0; i < count; i++)
            {
                var page = Msg.Send(document, Sel.Get("pageAtIndex:"), i);
                var text = Msg.Send(page, Sel.Get("string"));
                texts[i] = text == 0 ? "" : NSString.ToManaged(text);
            }
            return texts;
        }
        finally
        {
            ObjCRuntime.objc_release(document);
        }
    }

    /// <summary>How many times PDFKit finds <paramref name="text"/> in <paramref name="pdf"/>, as Preview's search does.</summary>
    public static int Find(ReadOnlySpan<byte> pdf, string text)
    {
        using var pool = AutoreleasePool.Push();
        var document = OpenPdfKit(pdf);
        try
        {
            // NSLiteralSearch: the characters as given, so a match is the text's own code points.
            var found = Msg.Send(document, Sel.Get("findString:withOptions:"), NSString.Create(text), 2);
            return found == 0 ? 0 : (int)Msg.Send(found, Sel.Get("count"));
        }
        finally
        {
            ObjCRuntime.objc_release(document);
        }
    }

    private static nint OpenPdfKit(ReadOnlySpan<byte> pdf)
    {
        _ = s_pdfKit.Value;
        var alloc = Msg.Send(ObjCRuntime.GetClass("PDFDocument"), Sel.Get("alloc"));
        var document = Msg.Send(alloc, Sel.Get("initWithData:"), NSData.Create(pdf));
        return document != 0 ? document : throw new InvalidOperationException("PDFKit can't open the document.");
    }

    private static nint Open(ReadOnlySpan<byte> pdf)
    {
        nint data;
        fixed (byte* p = pdf) data = CoreFoundation.CFDataCreate(0, p, pdf.Length);
        var provider = CGDataProviderCreateWithCFData(data);
        CoreFoundation.CFRelease(data);
        var document = CGPDFDocumentCreateWithProvider(provider);
        CGDataProviderRelease(provider);
        return document != 0 ? document : throw new InvalidOperationException("CoreGraphics can't open the document.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CGRect(double X, double Y, double Width, double Height);

    [LibraryImport(CoreGraphics)]
    private static partial nint CGColorSpaceCreateWithName(nint name);

    [LibraryImport(CoreGraphics)]
    private static partial nint CGDataProviderCreateWithCFData(nint data);

    [LibraryImport(CoreGraphics)]
    private static partial void CGDataProviderRelease(nint provider);

    [LibraryImport(CoreGraphics)]
    private static partial nint CGPDFDocumentCreateWithProvider(nint provider);

    [LibraryImport(CoreGraphics)]
    private static partial void CGPDFDocumentRelease(nint document);

    [LibraryImport(CoreGraphics)]
    private static partial nuint CGPDFDocumentGetNumberOfPages(nint document);

    [LibraryImport(CoreGraphics)]
    private static partial nint CGPDFDocumentGetPage(nint document, nuint pageNumber);

    [LibraryImport(CoreGraphics)]
    private static partial CGRect CGPDFPageGetBoxRect(nint page, int box);

    [LibraryImport(CoreGraphics)]
    private static partial nint CGBitmapContextCreate(void* data, nuint width, nuint height, nuint bitsPerComponent, nuint bytesPerRow, nint space, uint bitmapInfo);

    [LibraryImport(CoreGraphics)]
    private static partial void CGContextRelease(nint context);

    [LibraryImport(CoreGraphics)]
    private static partial void CGContextFlush(nint context);

    [LibraryImport(CoreGraphics)]
    private static partial void CGContextTranslateCTM(nint context, double tx, double ty);

    [LibraryImport(CoreGraphics)]
    private static partial void CGContextScaleCTM(nint context, double sx, double sy);

    [LibraryImport(CoreGraphics)]
    private static partial void CGContextSetAllowsFontSmoothing(nint context, byte allows);

    [LibraryImport(CoreGraphics)]
    private static partial void CGContextSetShouldSmoothFonts(nint context, byte should);

    [LibraryImport(CoreGraphics)]
    private static partial void CGContextSetAllowsFontSubpixelPositioning(nint context, byte allows);

    [LibraryImport(CoreGraphics)]
    private static partial void CGContextSetShouldSubpixelPositionFonts(nint context, byte should);

    [LibraryImport(CoreGraphics)]
    private static partial void CGContextSetAllowsFontSubpixelQuantization(nint context, byte allows);

    [LibraryImport(CoreGraphics)]
    private static partial void CGContextSetShouldSubpixelQuantizeFonts(nint context, byte should);

    [LibraryImport(CoreGraphics)]
    private static partial void CGContextDrawPDFPage(nint context, nint page);
}
