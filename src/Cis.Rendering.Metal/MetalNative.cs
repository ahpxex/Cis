using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Rendering.Metal;

[StructLayout(LayoutKind.Sequential)]
internal struct MTLOrigin(nuint x, nuint y, nuint z)
{
    public nuint X = x, Y = y, Z = z;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MTLSize(nuint width, nuint height, nuint depth)
{
    public nuint Width = width, Height = height, Depth = depth;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MTLRegion(MTLOrigin origin, MTLSize size)
{
    public MTLOrigin Origin = origin;
    public MTLSize Size = size;

    public static MTLRegion Make2D(int x, int y, int width, int height) =>
        new(new MTLOrigin((nuint)x, (nuint)y, 0), new MTLSize((nuint)width, (nuint)height, 1));
}

[StructLayout(LayoutKind.Sequential)]
internal struct MTLClearColor(double r, double g, double b, double a)
{
    public double R = r, G = g, B = b, A = a;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MTLViewport(double x, double y, double width, double height)
{
    public double OriginX = x, OriginY = y, Width = width, Height = height, ZNear = 0, ZFar = 1;
}

/// <summary>Metal enum values used by the renderer (from the Metal headers).</summary>
internal static class MTL
{
    public const nint PixelFormatR8Unorm = 10;
    public const nint PixelFormatRGBA8Unorm = 70;
    public const nint PixelFormatBGRA8Unorm = 80;

    public const nint PrimitiveTypeTriangleStrip = 4;

    public const nint LoadActionDontCare = 0;
    public const nint LoadActionLoad = 1;
    public const nint LoadActionClear = 2;
    public const nint StoreActionStore = 1;

    public const nint ResourceStorageModeShared = 0;
    public const nint ResourceCpuCacheModeWriteCombined = 1;
    public const nint ResourceStorageModePrivate = 2 << 4;

    public const nint CommandBufferStatusCompleted = 4;
    public const nint CommandBufferStatusError = 5;

    public const nint StorageModeShared = 0;
    public const nint StorageModeManaged = 1;
    public const nint StorageModePrivate = 2;

    public const nint TextureUsageShaderRead = 1;
    public const nint TextureUsageRenderTarget = 4;

    public const nint BlendFactorOne = 1;
    public const nint BlendFactorOneMinusSourceAlpha = 5;

    public const nint SamplerMinMagFilterNearest = 0;
    public const nint SamplerMinMagFilterLinear = 1;
}

/// <summary>Metal-specific <c>objc_msgSend</c> prototypes (struct arguments not covered by <see cref="Msg"/>).</summary>
internal static unsafe partial class MetalMsg
{
    [LibraryImport(Frameworks.Metal)]
    public static partial nint MTLCreateSystemDefaultDevice();

    public static void ReplaceRegion(nint texture, MTLRegion region, void* bytes, nint bytesPerRow) =>
        ((delegate* unmanaged<nint, nint, MTLRegion, nint, void*, nint, void>)Msg.Handle)(
            texture, Sel.Get("replaceRegion:mipmapLevel:withBytes:bytesPerRow:"), region, 0, bytes, bytesPerRow);

    public static void GetBytes(nint texture, void* bytes, nint bytesPerRow, MTLRegion region) =>
        ((delegate* unmanaged<nint, nint, void*, nint, MTLRegion, nint, void>)Msg.Handle)(
            texture, Sel.Get("getBytes:bytesPerRow:fromRegion:mipmapLevel:"), bytes, bytesPerRow, region, 0);

    public static void SetClearColor(nint attachment, MTLClearColor color) =>
        ((delegate* unmanaged<nint, nint, MTLClearColor, void>)Msg.Handle)(attachment, Sel.Get("setClearColor:"), color);

    public static void SetViewport(nint encoder, MTLViewport viewport) =>
        ((delegate* unmanaged<nint, nint, MTLViewport, void>)Msg.Handle)(encoder, Sel.Get("setViewport:"), viewport);

    public static void CopyBufferToTexture(nint blit, nint buffer, nint offset, nint bytesPerRow, MTLSize size, nint texture, MTLOrigin origin) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, MTLSize, nint, nint, nint, MTLOrigin, void>)Msg.Handle)(
            blit, Sel.Get("copyFromBuffer:sourceOffset:sourceBytesPerRow:sourceBytesPerImage:sourceSize:toTexture:destinationSlice:destinationLevel:destinationOrigin:"),
            buffer, offset, bytesPerRow, bytesPerRow * (nint)size.Height, size, texture, 0, 0, origin);

    public static void CopyTextureToBuffer(nint blit, nint texture, MTLOrigin origin, MTLSize size, nint buffer, nint offset, nint bytesPerRow) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, MTLOrigin, MTLSize, nint, nint, nint, nint, void>)Msg.Handle)(
            blit, Sel.Get("copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toBuffer:destinationOffset:destinationBytesPerRow:destinationBytesPerImage:"),
            texture, 0, 0, origin, size, buffer, offset, bytesPerRow, bytesPerRow * (nint)size.Height);

    public static void DispatchThreadgroups(nint encoder, MTLSize groups, MTLSize threadsPerGroup) =>
        ((delegate* unmanaged<nint, nint, MTLSize, MTLSize, void>)Msg.Handle)(
            encoder, Sel.Get("dispatchThreadgroups:threadsPerThreadgroup:"), groups, threadsPerGroup);

    public static void DrawInstanced(nint encoder, nint primitive, nint vertexStart, nint vertexCount, nint instanceCount, nint baseInstance) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint, void>)Msg.Handle)(
            encoder, Sel.Get("drawPrimitives:vertexStart:vertexCount:instanceCount:baseInstance:"),
            primitive, vertexStart, vertexCount, instanceCount, baseInstance);

    public static void SetBytes(nint encoder, string selector, void* bytes, nint length, nint index) =>
        ((delegate* unmanaged<nint, nint, void*, nint, nint, void>)Msg.Handle)(encoder, Sel.Get(selector), bytes, length, index);

    public static void SetBuffer(nint encoder, string selector, nint buffer, nint offset, nint index) =>
        Msg.SendVoid(encoder, Sel.Get(selector), buffer, offset, index);
}
