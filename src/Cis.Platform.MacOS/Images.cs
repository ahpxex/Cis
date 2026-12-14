using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>AppKit's pictures made from the framework's bitmaps.</summary>
internal static unsafe class Images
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
}
