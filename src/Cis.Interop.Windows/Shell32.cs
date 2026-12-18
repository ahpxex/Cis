using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// The shell (<c>shell32.dll</c>): its data objects, which hold formats set on them, and its drag image helper, which
/// shows a drag's image as it moves over windows that ask it to (Explorer's, and Cis's).
/// </summary>
internal static unsafe partial class Shell32
{
    /// <summary>
    /// A new data object of the shell's, empty but for what <see cref="IDataObject.SetData"/> puts in it, queried for
    /// <paramref name="iid"/>; the caller owns it. With no folder and items it holds no shell items of its own.
    /// </summary>
    [LibraryImport("shell32.dll")]
    public static partial int SHCreateDataObject(void* folder, uint count, void* items, void* inner, Guid* iid, void** dataObject);

    /// <summary>The shell's drag image helper (<c>CLSID_DragDropHelper</c>): a source's <see cref="IDragSourceHelper"/> and a target's <see cref="IDropTargetHelper"/>.</summary>
    public static readonly Guid CLSID_DragDropHelper = new(0x4657278A, 0x411B, 0x11D2, 0x83, 0x9A, 0x00, 0xC0, 0x4F, 0xD9, 0x18, 0xD0);

    /// <summary>A drag's image as a source gives it: a 32-bit premultiplied bitmap the helper then owns, and where the pointer is in it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SHDRAGIMAGE
    {
        public int cx;
        public int cy;
        public int offsetX;
        public int offsetY;
        public nint hbmpDragImage;
        public uint crColorKey;
    }

    /// <summary>No color is transparent: the bitmap's alpha says what is.</summary>
    public const uint CLR_NONE = 0xFFFFFFFF;

    /// <summary>What the helper's drag window takes to show the image set on the data object anew (<c>DDWM_UPDATEWINDOW</c>).</summary>
    public const uint DDWM_UPDATEWINDOW = 0x0400 + 3;
}

/// <summary>A drag source's side of the shell's drag image helper: puts the drag's image on its data object.</summary>
internal unsafe struct IDragSourceHelper
{
    public static readonly Guid IID = new(0xDE5BF786, 0x477A, 0x11D2, 0x83, 0x9D, 0x00, 0xC0, 0x4F, 0xD9, 0x18, 0xD0);

    /// <summary>Stores <paramref name="image"/> on <paramref name="dataObject"/>; the helper owns the bitmap if it succeeds.</summary>
    public int InitializeFromBitmap(Shell32.SHDRAGIMAGE* image, IDataObject* dataObject) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDragSourceHelper*, Shell32.SHDRAGIMAGE*, IDataObject*, int>)Com.Slot(ref this, 3))(Com.This(ref this), image, dataObject);
}

/// <summary>A drop target's side of the shell's drag image helper: shows the drag's image over the target's window.</summary>
internal unsafe struct IDropTargetHelper
{
    public static readonly Guid IID = new(0x4657278B, 0x411B, 0x11D2, 0x83, 0x9A, 0x00, 0xC0, 0x4F, 0xD9, 0x18, 0xD0);

    public int DragEnter(nint hwnd, IDataObject* dataObject, User32.POINT* point, uint effect) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDropTargetHelper*, nint, IDataObject*, User32.POINT*, uint, int>)Com.Slot(ref this, 3))(Com.This(ref this), hwnd, dataObject, point, effect);

    public int DragLeave() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDropTargetHelper*, int>)Com.Slot(ref this, 4))(Com.This(ref this));

    public int DragOver(User32.POINT* point, uint effect) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDropTargetHelper*, User32.POINT*, uint, int>)Com.Slot(ref this, 5))(Com.This(ref this), point, effect);

    public int Drop(IDataObject* dataObject, User32.POINT* point, uint effect) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDropTargetHelper*, IDataObject*, User32.POINT*, uint, int>)Com.Slot(ref this, 6))(Com.This(ref this), dataObject, point, effect);
}
