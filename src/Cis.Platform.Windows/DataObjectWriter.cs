using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

/// <summary>Formats rendered into global memory, for the clipboard and for the data objects drags carry.</summary>
internal static unsafe class DataObjectWriter
{
    /// <summary>
    /// A data object of the shell's holding <paramref name="formats"/> (see <see cref="DataFormats.Offer"/>), which the
    /// caller owns: the shell's, so that it can also carry a drag's image (<c>IDragSourceHelper</c>).
    /// </summary>
    public static IDataObject* Create(List<(ushort Format, byte[] Bytes)> formats)
    {
        IDataObject* data;
        var iid = IDataObject.IID;
        Com.ThrowIfFailed(Shell32.SHCreateDataObject(null, 0, null, null, &iid, (void**)&data), "SHCreateDataObject");
        try
        {
            foreach (var (format, bytes) in formats) Set(data, format, bytes);
        }
        catch
        {
            Com.Release(ref data);
            throw;
        }
        return data;
    }

    /// <summary>Puts <paramref name="bytes"/> in <paramref name="data"/> as <paramref name="format"/>, in global memory the object then owns.</summary>
    public static void Set(IDataObject* data, ushort format, ReadOnlySpan<byte> bytes)
    {
        var memory = Global(bytes);
        var wanted = FORMATETC.InGlobalMemory(format);
        var medium = new STGMEDIUM { tymed = Ole32.TYMED_HGLOBAL, handle = (void*)memory };
        var hr = data->SetData(&wanted, &medium, 1);
        if (hr < 0)
        {
            _ = Kernel32.GlobalFree(memory);
            Com.ThrowIfFailed(hr, $"IDataObject::SetData({DataFormats.Describe(format)})");
        }
    }

    /// <summary>A movable global memory block holding <paramref name="bytes"/>, which the caller hands on or frees.</summary>
    /// <remarks>
    /// The block's size (<c>GlobalSize</c>) is how much it holds, which is how a reader knows where the app's own data
    /// ends. Every format holds a byte at least (<see cref="ClipboardContent.Validate"/>): an empty block is a discarded
    /// one, which the clipboard refuses.
    /// </remarks>
    public static nint Global(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) throw new ArgumentException("A clipboard format holds a byte at least.", nameof(bytes));
        var memory = Kernel32.GlobalAlloc(Kernel32.GMEM_MOVEABLE, (nuint)bytes.Length);
        if (memory == 0) throw new IOException("The system had no global memory for the data.");
        var target = (byte*)Kernel32.GlobalLock(memory);
        bytes.CopyTo(new Span<byte>(target, bytes.Length));
        _ = Kernel32.GlobalUnlock(memory);
        return memory;
    }
}
