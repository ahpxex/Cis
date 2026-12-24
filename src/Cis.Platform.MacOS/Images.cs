using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>AppKit's pictures made from the framework's bitmaps, and bitmaps of the system's pictures.</summary>
internal static unsafe partial class Images
{
    /// <summary>
    /// A new <c>NSImage</c> (+1 reference) of <paramref name="bitmap"/>'s pixels in sRGB, <paramref name="scale"/>
    /// pixels to a point. The pixels are copied into memory CoreFoundation owns, so nothing refers to the bitmap
    /// afterwards.
    /// </summary>
    public static nint CreateNSImage(Bitmap bitmap, double scale)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        var cgImage = CreateCGImage(bitmap);
        try
        {
            var image = Msg.Send(ObjCRuntime.GetClass("NSImage"), Sel.Get("alloc"));
            return Msg.Send(image, Sel.Get("initWithCGImage:size:"), cgImage, new CGSize(bitmap.Width / scale, bitmap.Height / scale));
        }
        finally
        {
            Native.CGImageRelease(cgImage);
        }
    }

    /// <summary>
    /// <paramref name="bitmap"/> as uncompressed TIFF in sRGB, an autoreleased <c>NSData</c>: the type AppKit puts on
    /// the pasteboard for an <c>NSImage</c>, written straight from the pixels.
    /// </summary>
    public static nint CreateTiff(Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var cgImage = CreateCGImage(bitmap);
        var rep = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSBitmapImageRep"), Sel.Get("alloc")), Sel.Get("initWithCGImage:"), cgImage);
        Native.CGImageRelease(cgImage);
        if (rep == 0) throw new InvalidOperationException($"AppKit made no bitmap of a {bitmap.Width}×{bitmap.Height} image.");
        try
        {
            var tiff = Msg.Send(rep, Sel.Get("TIFFRepresentation"));
            return tiff != 0 ? tiff : throw new InvalidOperationException($"AppKit wrote no TIFF of a {bitmap.Width}×{bitmap.Height} image.");
        }
        finally
        {
            ObjCRuntime.objc_release(rep);
        }
    }

    /// <summary>A new <c>CGImage</c> (+1 reference) of <paramref name="bitmap"/>'s premultiplied RGBA pixels, copied, in sRGB.</summary>
    internal static nint CreateCGImage(Bitmap bitmap)
    {
        var pixels = bitmap.Pixels;
        nint data;
        fixed (byte* p = pixels) data = Native.CFDataCreate(0, p, pixels.Length);
        var provider = Native.CGDataProviderCreateWithCFData(data);
        CoreFoundation.CFRelease(data);
        var space = Native.CreateSrgbColorSpace();
        var image = Native.CGImageCreate(bitmap.Width, bitmap.Height, 8, 32, bitmap.Stride, space, Native.BitmapPremultipliedRgba,
            provider, 0, 1, 0);
        Native.CGColorSpaceRelease(space);
        Native.CGDataProviderRelease(provider);
        if (image == 0) throw new InvalidOperationException($"CoreGraphics made no image of a {bitmap.Width}×{bitmap.Height} bitmap.");
        return image;
    }

    /// <summary>A bitmap of <paramref name="image"/>'s pixels (a <c>CGImage</c>), drawn by CoreGraphics into premultiplied RGBA in sRGB.</summary>
    public static Bitmap BitmapOf(nint image) => BitmapOf(image, (int)CGImageGetWidth(image), (int)CGImageGetHeight(image));

    /// <summary>The same, drawn over <paramref name="width"/>×<paramref name="height"/> pixels.</summary>
    public static Bitmap BitmapOf(nint image, int width, int height) =>
        Bitmap.Create(width, height, (image, width, height), static (pixels, state) =>
        {
            var space = Native.CreateSrgbColorSpace();
            fixed (byte* p = pixels)
            {
                var context = CGBitmapContextCreate(p, state.width, state.height, 8, state.width * 4, space, Native.BitmapPremultipliedRgba);
                Native.CGColorSpaceRelease(space);
                if (context == 0) throw new InvalidOperationException($"CoreGraphics made no {state.width}×{state.height} context to draw the picture into.");
                CGContextSetInterpolationQuality(context, InterpolationHigh);
                ((delegate* unmanaged<nint, CGRect, nint, void>)s_drawImage)(context, new CGRect(0, 0, state.width, state.height), state.image);
                CGContextRelease(context);
            }
        });

    // CGContext.h: kCGInterpolationHigh.
    private const int InterpolationHigh = 3;

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial nint CGBitmapContextCreate(void* data, nint width, nint height, nint bitsPerComponent, nint bytesPerRow, nint space, uint bitmapInfo);

    // CGContextDrawImage takes a CGRect by value, which generated marshalling doesn't pass: called by its address.
    private static readonly nint s_drawImage = NativeLibrary.GetExport(Frameworks.CoreGraphicsHandle, "CGContextDrawImage");

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial void CGContextSetInterpolationQuality(nint context, int quality);

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial void CGContextRelease(nint context);

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial nint CGImageGetWidth(nint image);

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial nint CGImageGetHeight(nint image);
}
