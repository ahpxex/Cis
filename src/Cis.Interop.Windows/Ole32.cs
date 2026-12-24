using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// OLE (<c>ole32.dll</c>): the apartment's OLE state, drag and drop, and the clipboard as data objects. A thread uses
/// these between <see cref="OleInitialize"/> and <see cref="OleUninitialize"/>, in a single-threaded apartment.
/// </summary>
internal static unsafe partial class Ole32
{
    /// <summary>Initializes COM (a single-threaded apartment) and OLE on the calling thread; FALSE_RESULT (S_FALSE) if it already was.</summary>
    [LibraryImport("ole32.dll")]
    public static partial int OleInitialize(nint reserved);

    [LibraryImport("ole32.dll")]
    public static partial void OleUninitialize();

    /// <summary>Makes <paramref name="dropTarget"/> (an <c>IDropTarget</c>, which OLE holds a reference to) the window's.</summary>
    [LibraryImport("ole32.dll")]
    public static partial int RegisterDragDrop(nint hwnd, void* dropTarget);

    [LibraryImport("ole32.dll")]
    public static partial int RevokeDragDrop(nint hwnd);

    /// <summary>
    /// Runs a drag of <paramref name="dataObject"/> until it is dropped or given up, asking <paramref name="dropSource"/>
    /// whether to go on; answers with DRAGDROP_S_DROP or DRAGDROP_S_CANCEL, and in <paramref name="effect"/> what the
    /// drop did.
    /// </summary>
    [LibraryImport("ole32.dll")]
    public static partial int DoDragDrop(void* dataObject, void* dropSource, uint okEffects, uint* effect);

    /// <summary>A new object of class <paramref name="clsid"/>, queried for <paramref name="iid"/>, which the caller owns.</summary>
    [LibraryImport("ole32.dll")]
    public static partial int CoCreateInstance(Guid* clsid, void* outer, uint context, Guid* iid, void** obj);

    public const uint CLSCTX_INPROC_SERVER = 0x1;

    /// <summary>
    /// A stream over memory that grows as it is written (<paramref name="memory"/> 0 for new memory), which the caller
    /// owns; with <paramref name="deleteOnRelease"/> the memory is freed as the stream is.
    /// </summary>
    [LibraryImport("ole32.dll")]
    public static partial int CreateStreamOnHGlobal(nint memory, int deleteOnRelease, IStream** stream);

    /// <summary>Frees what <paramref name="medium"/> holds, as its owner said (its <c>pUnkForRelease</c>, or by its kind).</summary>
    [LibraryImport("ole32.dll")]
    public static partial void ReleaseStgMedium(STGMEDIUM* medium);

    /// <summary>The clipboard as a data object, which the caller owns.</summary>
    [LibraryImport("ole32.dll")]
    public static partial int OleGetClipboard(IDataObject** dataObject);

    /// <summary>Puts <paramref name="dataObject"/> on the clipboard (OLE holds a reference until something else is), or with null empties it.</summary>
    [LibraryImport("ole32.dll")]
    public static partial int OleSetClipboard(void* dataObject);

    /// <summary>Renders every format of the data object this process put on the clipboard and lets go of it: what it offered stays after the process.</summary>
    [LibraryImport("ole32.dll")]
    public static partial int OleFlushClipboard();

    /// <summary>NOERROR (S_OK) if <paramref name="dataObject"/> is the one on the clipboard.</summary>
    [LibraryImport("ole32.dll")]
    public static partial int OleIsCurrentClipboard(void* dataObject);

    [LibraryImport("ole32.dll")]
    public static partial void* CoTaskMemAlloc(nuint size);

    [LibraryImport("ole32.dll")]
    public static partial void CoTaskMemFree(void* memory);

    /// <summary>Frees what a property's value holds (its string), and empties it.</summary>
    [LibraryImport("ole32.dll")]
    public static partial int PropVariantClear(Taskbar.PROPVARIANT* value);

    /// <summary>S_OK, by its other name (the style rules read an S_ prefix as a static field's).</summary>
    public const int NOERROR = 0;

    /// <summary>S_FALSE: succeeded, but answering no (or, from a read, at the end).</summary>
    public const int FALSE_RESULT = 1;
    public const int E_NOTIMPL = unchecked((int)0x80004001);
    public const int E_NOINTERFACE = unchecked((int)0x80004002);
    public const int E_POINTER = unchecked((int)0x80004003);
    public const int E_FAIL = unchecked((int)0x80004005);
    public const int E_UNEXPECTED = unchecked((int)0x8000FFFF);

    /// <summary>An index past the end of a collection (<c>E_BOUNDS</c>).</summary>
    public const int E_BOUNDS = unchecked((int)0x8000000B);
    public const int E_INVALIDARG = unchecked((int)0x80070057);
    public const int E_OUTOFMEMORY = unchecked((int)0x8007000E);
    public const int DV_E_FORMATETC = unchecked((int)0x80040064);
    public const int DV_E_TYMED = unchecked((int)0x80040069);
    public const int DV_E_DVASPECT = unchecked((int)0x8004006B);
    public const int OLE_E_ADVISENOTSUPPORTED = unchecked((int)0x80040003);
    public const int DATA_S_SAMEFORMATETC = 0x00040130;
    public const int DRAGDROP_S_DROP = 0x00040100;
    public const int DRAGDROP_S_CANCEL = 0x00040101;
    public const int DRAGDROP_S_USEDEFAULTCURSORS = 0x00040102;
    public const int CLIPBRD_E_CANT_OPEN = unchecked((int)0x800401D0);

    public const uint DROPEFFECT_NONE = 0;
    public const uint DROPEFFECT_COPY = 1;
    public const uint DROPEFFECT_MOVE = 2;
    public const uint DROPEFFECT_LINK = 4;

    // A drag's key state is the mouse messages' (User32's MK_*), but for this bit, which is X button 1 there.
    public const uint MK_ALT = 0x0020;

    public const uint DVASPECT_CONTENT = 1;
    public const uint TYMED_HGLOBAL = 1;
    public const uint TYMED_ISTREAM = 4;
    public const uint TYMED_ISTORAGE = 8;
}

/// <summary>A format a data object offers or is asked for: the clipboard format, its aspect and the media it comes on.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FORMATETC
{
    public ushort cfFormat;
    public void* ptd;
    public uint dwAspect;
    public int lindex;
    public uint tymed;

    /// <summary>The whole content (<c>DVASPECT_CONTENT</c>, every part) of <paramref name="format"/> in global memory.</summary>
    public static FORMATETC InGlobalMemory(ushort format) =>
        new() { cfFormat = format, dwAspect = Ole32.DVASPECT_CONTENT, lindex = -1, tymed = Ole32.TYMED_HGLOBAL };
}

/// <summary>Where a data object put what was asked for (<c>STGMEDIUM</c>): global memory, a stream, a storage.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct STGMEDIUM
{
    public uint tymed;
    // A union of the handle or interface pointer, by tymed.
    public void* handle;
    public void* pUnkForRelease;
}

/// <summary>A point in screen pixels, as drag and drop gives it.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct POINTL
{
    public int x;
    public int y;
}

/// <summary>Data another app (or the clipboard) offers in formats (<c>IDataObject</c>), called as the system's objects are.</summary>
internal unsafe struct IDataObject
{
    public static readonly Guid IID = new(0x0000010e, 0x0000, 0x0000, 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46);

    public int GetData(FORMATETC* format, STGMEDIUM* medium) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataObject*, FORMATETC*, STGMEDIUM*, int>)Com.Slot(ref this, 3))(Com.This(ref this), format, medium);

    /// <summary>Gives the object <paramref name="medium"/> for <paramref name="format"/>; with <paramref name="release"/> true it owns the medium from then on, if it succeeds.</summary>
    public int SetData(FORMATETC* format, STGMEDIUM* medium, int release) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataObject*, FORMATETC*, STGMEDIUM*, int, int>)Com.Slot(ref this, 7))(Com.This(ref this), format, medium, release);

    public int QueryGetData(FORMATETC* format) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataObject*, FORMATETC*, int>)Com.Slot(ref this, 5))(Com.This(ref this), format);

    public int EnumFormatEtc(uint direction, IEnumFORMATETC** formats) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IDataObject*, uint, IEnumFORMATETC**, int>)Com.Slot(ref this, 8))(Com.This(ref this), direction, formats);

    public const uint DATADIR_GET = 1;
}

/// <summary>The formats a data object offers, one after another (<c>IEnumFORMATETC</c>).</summary>
internal unsafe struct IEnumFORMATETC
{
    public int Next(uint count, FORMATETC* formats, uint* fetched) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IEnumFORMATETC*, uint, FORMATETC*, uint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), count, formats, fetched);
}

/// <summary>A stream of bytes (<c>IStream</c>), as a data object may hand a format on, or a print job takes its ticket in.</summary>
internal unsafe struct IStream
{
    public static readonly Guid IID = new(0x0000000C, 0x0000, 0x0000, 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46);

    // objidl.h: STREAM_SEEK.
    public const uint STREAM_SEEK_SET = 0;
    public const uint STREAM_SEEK_END = 2;

    /// <summary>Reads up to <paramref name="count"/> bytes; FALSE_RESULT (S_FALSE, or fewer read) at the end.</summary>
    public int Read(void* buffer, uint count, uint* read) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IStream*, void*, uint, uint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), buffer, count, read);

    /// <summary>Moves to <paramref name="offset"/> from where <paramref name="origin"/> says (<c>STREAM_SEEK_*</c>); the new position in <paramref name="position"/>, if not null.</summary>
    public int Seek(long offset, uint origin, ulong* position) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IStream*, long, uint, ulong*, int>)Com.Slot(ref this, 5))(Com.This(ref this), offset, origin, position);

    /// <summary>The stream's bytes from its start, read whole; leaves it at its end.</summary>
    public byte[] ReadAll()
    {
        ulong length;
        Com.ThrowIfFailed(Seek(0, STREAM_SEEK_END, &length), "IStream::Seek");
        Com.ThrowIfFailed(Seek(0, STREAM_SEEK_SET, null), "IStream::Seek");
        var bytes = new byte[checked((int)length)];
        var done = 0;
        while (done < bytes.Length)
        {
            uint read;
            fixed (byte* at = &bytes[done])
            {
                Com.ThrowIfFailed(Read(at, (uint)(bytes.Length - done), &read), "IStream::Read");
            }
            if (read == 0) throw new WindowsException("IStream::Read ended before the stream's length.");
            done += (int)read;
        }
        return bytes;
    }
}
