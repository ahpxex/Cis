using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// Direct2D (<c>d2d1.dll</c>), as far as printing uses it: a device over a Direct3D device, a device context that
/// records into a command list, and the print control that turns each page's command list into a page of the print
/// job (d2d1_1.h); and, for the tests reading PDFs with the system's renderer, bitmaps drawn into and read back. Cis
/// draws with its own renderers; Direct2D is here because it is what the system's PDF renderer draws into and what
/// turns drawing into a printer's pages.
/// </summary>
internal static unsafe partial class Direct2D
{
    /// <summary>
    /// A Direct2D device over <paramref name="device"/>'s adapter, which the caller owns; <paramref name="properties"/>
    /// may be null for one used on one thread with no debug layer.
    /// </summary>
    [LibraryImport("d2d1.dll")]
    public static partial int D2D1CreateDevice(IDXGIDevice* device, D2D1CreationProperties* properties, ID2D1Device** d2dDevice);

    /// <summary>The fonts a print control embeds: each font's glyphs the job uses (<c>D2D1_PRINT_FONT_SUBSET_MODE_DEFAULT</c>).</summary>
    public const int PrintFontSubsetDefault = 0;

    /// <summary>The color space drawing is in (<c>D2D1_COLOR_SPACE_SRGB</c>).</summary>
    public const int ColorSpaceSrgb = 1;

    // d2d1_1.h: D2D1_BITMAP_OPTIONS.
    public const uint BitmapOptionsTarget = 0x1;
    public const uint BitmapOptionsCannotDraw = 0x2;
    public const uint BitmapOptionsCpuRead = 0x4;

    /// <summary>Pixels whose colors are multiplied by their alpha (<c>D2D1_ALPHA_MODE_PREMULTIPLIED</c>).</summary>
    public const uint AlphaModePremultiplied = 1;

    /// <summary>A bitmap mapped to be read (<c>D2D1_MAP_OPTIONS_READ</c>).</summary>
    public const uint MapOptionsRead = 0x1;
}

/// <summary>A size in pixels (<c>D2D_SIZE_U</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D2D1SizeU
{
    public uint Width;
    public uint Height;
}

/// <summary>What a bitmap is (<c>D2D1_BITMAP_PROPERTIES1</c>, its pixel format inline).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct D2D1BitmapProperties1
{
    /// <summary>The pixels' <c>DXGI_FORMAT</c>.</summary>
    public uint Format;

    /// <summary>Their <c>D2D1_ALPHA_MODE</c> (<see cref="Direct2D.AlphaModePremultiplied"/>).</summary>
    public uint AlphaMode;

    public float DpiX;
    public float DpiY;

    /// <summary>What it is for (<c>D2D1_BITMAP_OPTIONS</c>, <see cref="Direct2D.BitmapOptionsTarget"/> and the others).</summary>
    public uint Options;

    /// <summary>Its color context (<c>ID2D1ColorContext</c>); null for sRGB.</summary>
    public void* ColorContext;
}

/// <summary>A mapped bitmap's pixels (<c>D2D1_MAPPED_RECT</c>): bytes a row and the first row.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct D2D1MappedRect
{
    public uint Pitch;
    public byte* Bits;
}

/// <summary>How a Direct2D device is made (<c>D2D1_CREATION_PROPERTIES</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D2D1CreationProperties
{
    /// <summary><c>D2D1_THREADING_MODE</c>: 0 used on one thread, 1 on several.</summary>
    public int ThreadingMode;

    /// <summary><c>D2D1_DEBUG_LEVEL</c>: 0 none.</summary>
    public int DebugLevel;

    /// <summary><c>D2D1_DEVICE_CONTEXT_OPTIONS</c>.</summary>
    public int Options;
}

/// <summary>A 3×2 matrix (<c>D2D1_MATRIX_3X2_F</c>): a point (x, y) goes to (x·M11 + y·M21 + Dx, x·M12 + y·M22 + Dy).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D2D1Matrix3x2
{
    public float M11;
    public float M12;
    public float M21;
    public float M22;
    public float Dx;
    public float Dy;
}

/// <summary>A size in device-independent pixels, 1/96 inch (<c>D2D_SIZE_F</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D2D1SizeF
{
    public float Width;
    public float Height;
}

/// <summary>A rectangle by its edges (<c>D2D_RECT_F</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D2D1RectF
{
    public float Left;
    public float Top;
    public float Right;
    public float Bottom;
}

/// <summary>A color, straight alpha, each part 0 to 1 (<c>D2D_COLOR_F</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D2D1ColorF
{
    public float R;
    public float G;
    public float B;
    public float A;
}

/// <summary>How a print control makes its job (<c>D2D1_PRINT_CONTROL_PROPERTIES</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct D2D1PrintControlProperties
{
    /// <summary>Which glyphs of each font the job embeds (<see cref="Direct2D.PrintFontSubsetDefault"/>).</summary>
    public int FontSubset;

    /// <summary>The resolution drawing that can't stay vector (effects, some blends) is made into pixels at.</summary>
    public float RasterDpi;

    /// <summary>The color space of the job (<see cref="Direct2D.ColorSpaceSrgb"/>).</summary>
    public int ColorSpace;
}

/// <summary>A Direct2D device (<c>ID2D1Device</c>: IUnknown's 3, ID2D1Resource's GetFactory, then its own).</summary>
internal unsafe struct ID2D1Device
{
    /// <summary>A device context drawing with this device, which the caller owns (options 0).</summary>
    public int CreateDeviceContext(int options, ID2D1DeviceContext** context) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1Device*, int, ID2D1DeviceContext**, int>)Com.Slot(ref this, 4))(Com.This(ref this), options, context);

    /// <summary>
    /// A print control sending pages to <paramref name="target"/>, a print job's document package, which the caller
    /// owns; <paramref name="imagingFactory"/> (an <c>IWICImagingFactory</c>) encodes what is made into pixels.
    /// </summary>
    public int CreatePrintControl(void* imagingFactory, IPrintDocumentPackageTarget* target, D2D1PrintControlProperties* properties, ID2D1PrintControl** control) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1Device*, void*, IPrintDocumentPackageTarget*, D2D1PrintControlProperties*, ID2D1PrintControl**, int>)Com.Slot(ref this, 5))(Com.This(ref this), imagingFactory, target, properties, control);
}

/// <summary>
/// A Direct2D device context (<c>ID2D1DeviceContext</c>): <c>ID2D1RenderTarget</c>'s methods first (slots 4 to 56),
/// then its own; the slots as d2d1.h and d2d1_1.h declare them.
/// </summary>
internal unsafe struct ID2D1DeviceContext
{
    /// <summary>The transform drawing goes through, from its coordinates to the target's device-independent pixels.</summary>
    public void SetTransform(D2D1Matrix3x2* transform) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1DeviceContext*, D2D1Matrix3x2*, void>)Com.Slot(ref this, 30))(Com.This(ref this), transform);

    /// <summary>Fills the target, within any clip, with <paramref name="color"/>.</summary>
    public void Clear(D2D1ColorF* color) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1DeviceContext*, D2D1ColorF*, void>)Com.Slot(ref this, 47))(Com.This(ref this), color);

    /// <summary>Starts drawing into the target.</summary>
    public void BeginDraw() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1DeviceContext*, void>)Com.Slot(ref this, 48))(Com.This(ref this));

    /// <summary>Ends drawing into the target; the first failure of the drawing since <see cref="BeginDraw"/>.</summary>
    public int EndDraw() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1DeviceContext*, ulong*, ulong*, int>)Com.Slot(ref this, 49))(Com.This(ref this), null, null);

    /// <summary>
    /// A bitmap of <paramref name="size"/> pixels as <paramref name="properties"/> say, its pixels from
    /// <paramref name="source"/> (rows <paramref name="pitch"/> bytes apart) or undefined where null, which the caller owns.
    /// </summary>
    public int CreateBitmap(D2D1SizeU size, void* source, uint pitch, D2D1BitmapProperties1* properties, ID2D1Bitmap1** bitmap) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1DeviceContext*, D2D1SizeU, void*, uint, D2D1BitmapProperties1*, ID2D1Bitmap1**, int>)Com.Slot(ref this, 57))(Com.This(ref this), size, source, pitch, properties, bitmap);

    /// <summary>A command list, which records what is drawn while it is the target, which the caller owns.</summary>
    public int CreateCommandList(ID2D1CommandList** list) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1DeviceContext*, ID2D1CommandList**, int>)Com.Slot(ref this, 67))(Com.This(ref this), list);

    /// <summary>What is drawn into (an image: a command list or a target bitmap); null for none, letting go of the last.</summary>
    public void SetTarget(void* image) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1DeviceContext*, void*, void>)Com.Slot(ref this, 74))(Com.This(ref this), image);
}

/// <summary>
/// A Direct2D bitmap (<c>ID2D1Bitmap1</c>: IUnknown's 3, ID2D1Resource's GetFactory, ID2D1Bitmap's 4 to 10, then its
/// own), drawn into or read back.
/// </summary>
internal unsafe struct ID2D1Bitmap1
{
    /// <summary>Copies all of <paramref name="source"/>'s pixels, the same size and format, to the bitmap's top left.</summary>
    public int CopyFromBitmap(ID2D1Bitmap1* source) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1Bitmap1*, void*, ID2D1Bitmap1*, void*, int>)Com.Slot(ref this, 8))(Com.This(ref this), null, source, null);

    /// <summary>Maps the pixels of a bitmap made to be read by the processor (<see cref="Direct2D.BitmapOptionsCpuRead"/>) into memory.</summary>
    public int Map(uint options, D2D1MappedRect* mapped) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1Bitmap1*, uint, D2D1MappedRect*, int>)Com.Slot(ref this, 14))(Com.This(ref this), options, mapped);

    /// <summary>Ends <see cref="Map"/>: the memory is no longer the bitmap's.</summary>
    public int Unmap() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1Bitmap1*, int>)Com.Slot(ref this, 15))(Com.This(ref this));
}

/// <summary>Drawing recorded to be played back (<c>ID2D1CommandList</c>): here one page of a print.</summary>
internal unsafe struct ID2D1CommandList
{
    /// <summary>Ends the recording: the list can be played back, and nothing more drawn into it.</summary>
    public int Close() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1CommandList*, int>)Com.Slot(ref this, 5))(Com.This(ref this));
}

/// <summary>Turns command lists into a print job's pages (<c>ID2D1PrintControl</c>).</summary>
internal unsafe struct ID2D1PrintControl
{
    /// <summary>
    /// Adds a page of <paramref name="pageSize"/> (device-independent pixels, the paper's whole size) drawn by
    /// <paramref name="list"/>, closed; the page's print ticket is the job's where <paramref name="pageTicket"/> is null.
    /// </summary>
    public int AddPage(ID2D1CommandList* list, D2D1SizeF pageSize, IStream* pageTicket) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1PrintControl*, ID2D1CommandList*, D2D1SizeF, IStream*, ulong*, ulong*, int>)Com.Slot(ref this, 3))(Com.This(ref this), list, pageSize, pageTicket, null, null);

    /// <summary>Ends the job: its last page goes to the document package, which then closes.</summary>
    public int Close() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1PrintControl*, int>)Com.Slot(ref this, 4))(Com.This(ref this));
}
