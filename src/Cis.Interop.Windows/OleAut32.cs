using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// OLE Automation's arrays and strings (<c>oleauto.h</c>): the one-dimensional <c>SAFEARRAY</c>s and <c>BSTR</c>s that
/// UI Automation's providers hand back.
/// </summary>
internal static unsafe partial class OleAut32
{
    // VARENUM values of the elements an array holds.
    public const ushort VT_EMPTY = 0;
    public const ushort VT_I4 = 3;
    public const ushort VT_R8 = 5;
    public const ushort VT_BSTR = 8;
    public const ushort VT_BOOL = 11;
    public const ushort VT_UNKNOWN = 13;
    public const ushort VT_ARRAY = 0x2000;

    /// <summary>A one-dimensional array of <paramref name="count"/> elements of type <paramref name="vt"/>, from index <paramref name="lowerBound"/>; null when out of memory.</summary>
    [LibraryImport("oleaut32.dll")]
    public static partial void* SafeArrayCreateVector(ushort vt, int lowerBound, uint count);

    /// <summary>Locks the array and gives its elements' memory, until <see cref="SafeArrayUnaccessData"/>.</summary>
    [LibraryImport("oleaut32.dll")]
    public static partial int SafeArrayAccessData(void* array, void** data);

    [LibraryImport("oleaut32.dll")]
    public static partial int SafeArrayUnaccessData(void* array);

    /// <summary>Stores an element at <paramref name="index"/>: an interface pointer is AddRef'd, a <c>BSTR</c> copied.</summary>
    [LibraryImport("oleaut32.dll")]
    public static partial int SafeArrayPutElement(void* array, int* index, void* value);

    /// <summary>Copies the element at <paramref name="index"/> out: an interface pointer AddRef'd, a <c>BSTR</c> copied.</summary>
    [LibraryImport("oleaut32.dll")]
    public static partial int SafeArrayGetElement(void* array, int* index, void* value);

    [LibraryImport("oleaut32.dll")]
    public static partial int SafeArrayGetLBound(void* array, uint dimension, int* bound);

    [LibraryImport("oleaut32.dll")]
    public static partial int SafeArrayGetUBound(void* array, uint dimension, int* bound);

    /// <summary>Frees the array and what its elements hold (releasing interfaces, freeing strings).</summary>
    [LibraryImport("oleaut32.dll")]
    public static partial int SafeArrayDestroy(void* array);

    [LibraryImport("oleaut32.dll")]
    public static partial char* SysAllocStringLen(char* text, uint length);

    [LibraryImport("oleaut32.dll")]
    public static partial void SysFreeString(char* text);

    [LibraryImport("oleaut32.dll")]
    public static partial uint SysStringLen(char* text);

    /// <summary>A <c>BSTR</c> holding <paramref name="text"/>, which the receiver frees; null when out of memory.</summary>
    public static char* AllocString(ReadOnlySpan<char> text)
    {
        fixed (char* chars = text) return SysAllocStringLen(chars, (uint)text.Length);
    }

    /// <summary>The text of a <c>BSTR</c> (empty for null).</summary>
    public static string ReadString(char* text) => text is null ? "" : new string(text, 0, (int)SysStringLen(text));

    /// <summary>
    /// A one-dimensional array of <c>int</c>s holding <paramref name="values"/>, which the receiver destroys; throws when
    /// out of memory.
    /// </summary>
    public static void* IntArray(ReadOnlySpan<int> values)
    {
        var array = CreateVector(VT_I4, values.Length);
        CopyIn(array, values);
        return array;
    }

    /// <summary>A one-dimensional array of <c>double</c>s holding <paramref name="values"/>, which the receiver destroys.</summary>
    public static void* DoubleArray(ReadOnlySpan<double> values)
    {
        var array = CreateVector(VT_R8, values.Length);
        CopyIn(array, values);
        return array;
    }

    /// <summary>
    /// A one-dimensional array of interface pointers (<c>VT_UNKNOWN</c>), each AddRef'd as it is stored, which the
    /// receiver destroys; the references the caller holds stay the caller's.
    /// </summary>
    public static void* UnknownArray(ReadOnlySpan<nint> interfaces)
    {
        var array = CreateVector(VT_UNKNOWN, interfaces.Length);
        for (var i = 0; i < interfaces.Length; i++)
        {
            var index = i;
            var hr = SafeArrayPutElement(array, &index, (void*)interfaces[i]);
            if (hr < 0)
            {
                _ = SafeArrayDestroy(array);
                Com.ThrowIfFailed(hr, "SafeArrayPutElement");
            }
        }
        return array;
    }

    /// <summary>A one-dimensional array of <paramref name="count"/> elements of type <paramref name="vt"/> from index 0; throws when out of memory.</summary>
    private static void* CreateVector(ushort vt, int count)
    {
        var array = SafeArrayCreateVector(vt, 0, (uint)count);
        return array is not null ? array : throw Com.Failure(Ole32.E_OUTOFMEMORY, "SafeArrayCreateVector");
    }

    private static void CopyIn<T>(void* array, ReadOnlySpan<T> values)
        where T : unmanaged
    {
        if (values.Length == 0) return;
        void* data;
        var hr = SafeArrayAccessData(array, &data);
        if (hr < 0)
        {
            _ = SafeArrayDestroy(array);
            Com.ThrowIfFailed(hr, "SafeArrayAccessData");
        }
        values.CopyTo(new Span<T>(data, values.Length));
        _ = SafeArrayUnaccessData(array);
    }

    /// <summary>The <c>int</c>s of a one-dimensional array of them.</summary>
    public static int[] ReadIntArray(void* array) => ReadArray<int>(array);

    /// <summary>The <c>double</c>s of a one-dimensional array of them.</summary>
    public static double[] ReadDoubleArray(void* array) => ReadArray<double>(array);

    private static T[] ReadArray<T>(void* array)
        where T : unmanaged
    {
        if (array is null) return [];
        int lower, upper;
        Com.ThrowIfFailed(SafeArrayGetLBound(array, 1, &lower), "SafeArrayGetLBound");
        Com.ThrowIfFailed(SafeArrayGetUBound(array, 1, &upper), "SafeArrayGetUBound");
        var values = new T[upper - lower + 1];
        if (values.Length == 0) return values;
        void* data;
        Com.ThrowIfFailed(SafeArrayAccessData(array, &data), "SafeArrayAccessData");
        new ReadOnlySpan<T>(data, values.Length).CopyTo(values);
        _ = SafeArrayUnaccessData(array);
        return values;
    }
}
