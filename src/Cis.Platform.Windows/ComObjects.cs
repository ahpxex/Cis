using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

/// <summary>
/// The platform's own objects handed to the system as COM objects (a window's drop target, the text store, the
/// automation providers): their interfaces declared for the COM source generator, which makes the vtables and the
/// stubs at build time, without reflection, so they work trimmed and compiled ahead of time.
/// </summary>
/// <remarks>
/// <para>
/// Interface pointers the system passes in (a data object, a sink) are taken as raw pointers and called as the system's
/// objects are (<see cref="Com"/>), not wrapped in runtime-callable objects: what is held and released is explicit.
/// </para>
/// <para>
/// An exception never crosses into the system. One thrown inside a method is the app's failure, reported to the
/// platform (<see cref="WinPlatform.ReportFailure"/>), which stops the loop and has <c>Run</c> rethrow it, as for a
/// window message; the system is answered E_UNEXPECTED (<see cref="ComCallFailure"/>).
/// </para>
/// </remarks>
internal static unsafe class ComObjects
{
    /// <summary>
    /// A pointer to <paramref name="obj"/>'s <typeparamref name="T"/> interface, holding a reference the caller releases
    /// (<see cref="Com.Release{T}"/> on an <see cref="IUnknown"/>); while any is held, the object stays alive.
    /// </summary>
    public static void* InterfaceOf<T>(T obj)
        where T : class => ComInterfaceMarshaller<T>.ConvertToUnmanaged(obj);
}

/// <summary>
/// What the generated stubs do with an exception thrown inside a method of the platform's COM objects: report it as
/// the app's failure and answer E_UNEXPECTED.
/// </summary>
[CustomMarshaller(typeof(Exception), MarshalMode.UnmanagedToManagedOut, typeof(ComCallFailure))]
internal static class ComCallFailure
{
    public static int ConvertToUnmanaged(Exception exception)
    {
        WinPlatform.ReportFailure(exception);
        return Ole32.E_UNEXPECTED;
    }
}

/// <summary>A window's target for drags (<c>IDropTarget</c>): OLE calls it as a drag comes over the window, moves, leaves, and is dropped.</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("00000122-0000-0000-C000-000000000046")]
internal unsafe partial interface IDropTarget
{
    [PreserveSig]
    int DragEnter(IDataObject* dataObject, uint keyState, POINTL point, uint* effect);

    [PreserveSig]
    int DragOver(uint keyState, POINTL point, uint* effect);

    [PreserveSig]
    int DragLeave();

    [PreserveSig]
    int Drop(IDataObject* dataObject, uint keyState, POINTL point, uint* effect);
}

/// <summary>The source of a drag the app started (<c>IDropSource</c>): OLE asks it whether to go on, and which cursor to show.</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("00000121-0000-0000-C000-000000000046")]
internal partial interface IDropSource
{
    [PreserveSig]
    int QueryContinueDrag(int escapePressed, uint keyState);

    [PreserveSig]
    int GiveFeedback(uint effect);
}

/// <summary>What a file dialog tells as it goes (<c>IFileDialogEvents</c>): here, only that it showed its first folder, as it opens.</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("973510DB-7D7F-452B-8975-74A85828D354")]
internal unsafe partial interface IFileDialogEvents
{
    [PreserveSig]
    int OnFileOk(IFileDialog* dialog);

    [PreserveSig]
    int OnFolderChanging(IFileDialog* dialog, IShellItem* folder);

    [PreserveSig]
    int OnFolderChange(IFileDialog* dialog);

    [PreserveSig]
    int OnSelectionChange(IFileDialog* dialog);

    [PreserveSig]
    int OnShareViolation(IFileDialog* dialog, IShellItem* item, int* response);

    [PreserveSig]
    int OnTypeChange(IFileDialog* dialog);

    [PreserveSig]
    int OnOverwrite(IFileDialog* dialog, IShellItem* item, int* response);
}
