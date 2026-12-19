using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// Direct2D (<c>d2d1.dll</c>), as far as printing uses it: a device over a Direct3D device, a device context that
/// records into a command list, and the print control that turns each page's command list into a page of the print
/// job (d2d1_1.h). Cis draws with its own renderers; Direct2D is here because it is what the system's PDF renderer
/// draws into and what turns drawing into a printer's pages.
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

    /// <summary>Starts drawing into the target.</summary>
    public void BeginDraw() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1DeviceContext*, void>)Com.Slot(ref this, 48))(Com.This(ref this));

    /// <summary>Ends drawing into the target; the first failure of the drawing since <see cref="BeginDraw"/>.</summary>
    public int EndDraw() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1DeviceContext*, ulong*, ulong*, int>)Com.Slot(ref this, 49))(Com.This(ref this), null, null);

    /// <summary>A command list, which records what is drawn while it is the target, which the caller owns.</summary>
    public int CreateCommandList(ID2D1CommandList** list) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1DeviceContext*, ID2D1CommandList**, int>)Com.Slot(ref this, 67))(Com.This(ref this), list);

    /// <summary>What is drawn into (an image: here a command list); null for none, letting go of the last.</summary>
    public void SetTarget(void* image) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ID2D1DeviceContext*, void*, void>)Com.Slot(ref this, 74))(Com.This(ref this), image);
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
