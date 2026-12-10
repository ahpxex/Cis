using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

/// <summary>What AppKit holds as the app's icon, read back as premultiplied RGBA to compare with what was set.</summary>
internal static unsafe partial class AppIcon
{
    /// <summary>The <c>NSImage</c> AppKit shows for the app now (never nil: without one set, the generic icon).</summary>
    public static nint Current() =>
        Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication")), Sel.Get("applicationIconImage"));

    /// <summary>
    /// The pixels of <paramref name="image"/>'s largest representation, as it holds them (not scaled to the size
    /// AppKit gives the icon, 128 points), drawn into sRGB premultiplied RGBA.
    /// </summary>
    public static Bitmap Read(nint image)
    {
        var representations = Msg.Send(image, Sel.Get("representations"));
        var count = Msg.Send(representations, Sel.Get("count"));
        nint largest = 0;
        nint largestWidth = 0;
        for (nint i = 0; i < count; i++)
        {
            var representation = Msg.Send(representations, Sel.Get("objectAtIndex:"), i);
            var pixelsWide = Msg.Send(representation, Sel.Get("pixelsWide"));
            if (pixelsWide > largestWidth) (largest, largestWidth) = (representation, pixelsWide);
        }
        if (largest == 0) throw new InvalidOperationException("The icon has no representation with pixels.");
        var cgImage = Msg.Send(largest, Sel.Get("CGImageForProposedRect:context:hints:"), 0, 0, 0);
        if (cgImage == 0) throw new InvalidOperationException("The icon has no image to read.");
        var width = (int)CGImageGetWidth(cgImage);
        var height = (int)CGImageGetHeight(cgImage);
        var pixels = new byte[width * height * 4];
        var space = CGColorSpaceCreateWithName(Frameworks.ReadPointerConstant(Frameworks.CoreGraphicsHandle, "kCGColorSpaceSRGB"));
        fixed (byte* p = pixels)
        {
            // kCGImageAlphaPremultipliedLast, the bytes in order: R, G, B, A.
            var context = CGBitmapContextCreate(p, width, height, 8, width * 4, space, 1);
            CGContextDrawImage(context, new CGRect(0, 0, width, height), cgImage);
            CGContextRelease(context);
        }
        CGColorSpaceRelease(space);
        return new Bitmap(width, height, pixels);
    }

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial nint CGImageGetWidth(nint image);

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial nint CGImageGetHeight(nint image);

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial nint CGColorSpaceCreateWithName(nint name);

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial void CGColorSpaceRelease(nint space);

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial nint CGBitmapContextCreate(byte* data, nint width, nint height, nint bitsPerComponent, nint bytesPerRow,
        nint space, uint bitmapInfo);

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial void CGContextDrawImage(nint context, CGRect rect, nint image);

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial void CGContextRelease(nint context);
}
