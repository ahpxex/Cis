using System.Runtime.CompilerServices;

namespace Cis.Interop.Windows;

/// <summary>
/// Calling system COM objects. Each interface is an empty struct, used only through a pointer to the object
/// (<c>ID3D11Device*</c>), whose memory starts with its vtable's address; its methods call the vtable's slots by
/// function pointer, so a call allocates nothing and needs no marshalling, which the renderer's per-frame calls rely on.
/// </summary>
/// <remarks>
/// <para>
/// Ownership is explicit, as with the Objective-C objects of the Apple backends: a method or function that gives an
/// object through an out pointer gives a reference the caller owns and must <see cref="Release{T}"/>. Nothing is left
/// to the garbage collector, so a GPU resource is let go when its owner says, not when a finalizer runs.
/// </para>
/// <para>
/// Slots are called with the member-function variant of the platform's convention (<c>Stdcall, MemberFunction</c>):
/// COM methods are C++ member functions, which return a struct through a hidden pointer after <c>this</c> where a free
/// function would return it in registers. It matters only for methods that return a struct, but each call says it.
/// </para>
/// <para>
/// The slot numbers follow the interfaces' declaration order in the Windows SDK headers, inherited methods first. Our
/// own objects given to the system (UI Automation providers, text stores, drop targets) are another matter: those use
/// the COM source generator (<c>GeneratedComClass</c>).
/// </para>
/// </remarks>
internal static unsafe class Com
{
    /// <summary>Releases the reference <paramref name="obj"/> holds, if any, and clears it.</summary>
    public static void Release<T>(ref T* obj)
        where T : unmanaged
    {
        var held = obj;
        obj = null;
        if (held is not null) _ = ((IUnknown*)held)->Release();
    }

    /// <summary>
    /// <paramref name="obj"/>'s interface <paramref name="iid"/>, a reference the caller owns, or null where the object
    /// has none (as an older Windows' lacks a later version of an interface).
    /// </summary>
    public static TResult* Query<T, TResult>(T* obj, Guid iid)
        where T : unmanaged
        where TResult : unmanaged
    {
        void* found = null;
        return ((IUnknown*)obj)->QueryInterface(&iid, &found) >= 0 ? (TResult*)found : null;
    }

    /// <summary>
    /// Throws if <paramref name="hr"/> is a failure, naming <paramref name="call"/> and the code: the message says
    /// what failed even when no one catches it to explain.
    /// </summary>
    public static void ThrowIfFailed(int hr, string call)
    {
        if (hr < 0) throw Failure(hr, call);
    }

    /// <summary>The exception for <paramref name="call"/> having failed with <paramref name="hr"/>.</summary>
    public static WindowsException Failure(int hr, string call) => new($"{call} failed: 0x{hr:X8}{Describe(hr)}.", hr);

    private static string Describe(int hr) => (uint)hr switch
    {
        0x80004005 => " (E_FAIL)",
        0x80070057 => " (E_INVALIDARG)",
        0x8007000E => " (E_OUTOFMEMORY)",
        0x80004002 => " (E_NOINTERFACE)",
        0x887A0001 => " (DXGI_ERROR_INVALID_CALL)",
        0x887A0002 => " (DXGI_ERROR_NOT_FOUND)",
        0x887A0004 => " (DXGI_ERROR_UNSUPPORTED)",
        0x887A0005 => " (DXGI_ERROR_DEVICE_REMOVED)",
        0x887A0006 => " (DXGI_ERROR_DEVICE_HUNG)",
        0x887A0007 => " (DXGI_ERROR_DEVICE_RESET)",
        0x887A0020 => " (DXGI_ERROR_DRIVER_INTERNAL_ERROR)",
        0x887A0022 => " (DXGI_ERROR_NOT_CURRENTLY_AVAILABLE)",
        _ => "",
    };

    /// <summary>The address of slot <paramref name="slot"/> of the vtable of the object <paramref name="self"/> is.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void* Slot<T>(ref T self, int slot)
        where T : unmanaged => (*(void***)Unsafe.AsPointer(ref self))[slot];

    /// <summary>The object <paramref name="self"/> is, as a pointer: interface structs exist only in native memory.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static T* This<T>(ref T self)
        where T : unmanaged => (T*)Unsafe.AsPointer(ref self);
}

/// <summary>A Windows call failed: the exception's <see cref="Exception.HResult"/> is the code it failed with.</summary>
internal sealed class WindowsException : Exception
{
    public WindowsException()
    {
    }

    public WindowsException(string message)
        : base(message)
    {
    }

    public WindowsException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public WindowsException(string message, int hr)
        : base(message) => HResult = hr;
}

/// <summary>Every COM object's first three slots: its other interfaces, and its reference count.</summary>
internal unsafe struct IUnknown
{
    public int QueryInterface(Guid* iid, void** obj) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IUnknown*, Guid*, void**, int>)Com.Slot(ref this, 0))(Com.This(ref this), iid, obj);

    public uint AddRef() => ((delegate* unmanaged[Stdcall, MemberFunction]<IUnknown*, uint>)Com.Slot(ref this, 1))(Com.This(ref this));

    public uint Release() => ((delegate* unmanaged[Stdcall, MemberFunction]<IUnknown*, uint>)Com.Slot(ref this, 2))(Com.This(ref this));
}

/// <summary>A blob of bytes the system gives: compiled shader code, or the compiler's messages (ID3DBlob).</summary>
internal unsafe struct ID3DBlob
{
    public void* GetBufferPointer() => ((delegate* unmanaged[Stdcall, MemberFunction]<ID3DBlob*, void*>)Com.Slot(ref this, 3))(Com.This(ref this));

    public nuint GetBufferSize() => ((delegate* unmanaged[Stdcall, MemberFunction]<ID3DBlob*, nuint>)Com.Slot(ref this, 4))(Com.This(ref this));

    /// <summary>The bytes, valid while the blob is held.</summary>
    public ReadOnlySpan<byte> Bytes => new(GetBufferPointer(), checked((int)GetBufferSize()));
}
