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

/// <summary>
/// What a file operation tells as it goes (<c>IFileOperationProgressSink</c>): here, before an item is deleted whether
/// it goes to the Recycle Bin, and after, where it is there (<see cref="WinShell"/>).
/// </summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2")]
internal unsafe partial interface IFileOperationProgressSink
{
    [PreserveSig]
    int StartOperations();

    [PreserveSig]
    int FinishOperations(int result);

    [PreserveSig]
    int PreRenameItem(uint flags, IShellItem* item, char* newName);

    [PreserveSig]
    int PostRenameItem(uint flags, IShellItem* item, char* newName, int result, IShellItem* created);

    [PreserveSig]
    int PreMoveItem(uint flags, IShellItem* item, IShellItem* destination, char* newName);

    [PreserveSig]
    int PostMoveItem(uint flags, IShellItem* item, IShellItem* destination, char* newName, int result, IShellItem* created);

    [PreserveSig]
    int PreCopyItem(uint flags, IShellItem* item, IShellItem* destination, char* newName);

    [PreserveSig]
    int PostCopyItem(uint flags, IShellItem* item, IShellItem* destination, char* newName, int result, IShellItem* created);

    [PreserveSig]
    int PreDeleteItem(uint flags, IShellItem* item);

    [PreserveSig]
    int PostDeleteItem(uint flags, IShellItem* item, int result, IShellItem* created);

    [PreserveSig]
    int PreNewItem(uint flags, IShellItem* destination, char* newName);

    [PreserveSig]
    int PostNewItem(uint flags, IShellItem* destination, char* newName, char* template, uint attributes, int result, IShellItem* created);

    [PreserveSig]
    int UpdateProgress(uint total, uint done);

    [PreserveSig]
    int ResetTimer();

    [PreserveSig]
    int PauseTimer();

    [PreserveSig]
    int ResumeTimer();
}

/// <summary>
/// A text store (<c>ITextStoreACP</c>, slots in <c>TextStor.idl</c>'s order): the editable with focus as the text
/// services read and edit it, in offsets (<see cref="WinTextStore"/>).
/// </summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("28888FE3-C2A0-483A-A3EA-8CB1CE51FF3D")]
internal unsafe partial interface ITextStoreACP
{
    [PreserveSig]
    int AdviseSink(Guid* iid, void* sink, uint mask);

    [PreserveSig]
    int UnadviseSink(void* sink);

    [PreserveSig]
    int RequestLock(uint flags, int* sessionResult);

    [PreserveSig]
    int GetStatus(TextServices.TS_STATUS* status);

    [PreserveSig]
    int QueryInsert(int testStart, int testEnd, uint count, int* resultStart, int* resultEnd);

    [PreserveSig]
    int GetSelection(uint index, uint count, TextServices.TS_SELECTION_ACP* selection, uint* fetched);

    [PreserveSig]
    int SetSelection(uint count, TextServices.TS_SELECTION_ACP* selection);

    [PreserveSig]
    int GetText(int start, int end, char* plain, uint plainWanted, uint* plainGiven, TextServices.TS_RUNINFO* runs, uint runsWanted, uint* runsGiven, int* next);

    [PreserveSig]
    int SetText(uint flags, int start, int end, char* text, uint count, TextServices.TS_TEXTCHANGE* change);

    [PreserveSig]
    int GetFormattedText(int start, int end, void** dataObject);

    [PreserveSig]
    int GetEmbedded(int position, Guid* service, Guid* iid, void** embedded);

    [PreserveSig]
    int QueryInsertEmbedded(Guid* service, void* format, int* insertable);

    [PreserveSig]
    int InsertEmbedded(uint flags, int start, int end, void* dataObject, TextServices.TS_TEXTCHANGE* change);

    [PreserveSig]
    int InsertTextAtSelection(uint flags, char* text, uint count, int* start, int* end, TextServices.TS_TEXTCHANGE* change);

    [PreserveSig]
    int InsertEmbeddedAtSelection(uint flags, void* dataObject, int* start, int* end, TextServices.TS_TEXTCHANGE* change);

    [PreserveSig]
    int RequestSupportedAttrs(uint flags, uint filterCount, Guid* filter);

    [PreserveSig]
    int RequestAttrsAtPosition(int position, uint filterCount, Guid* filter, uint flags);

    [PreserveSig]
    int RequestAttrsTransitioningAtPosition(int position, uint filterCount, Guid* filter, uint flags);

    [PreserveSig]
    int FindNextAttrTransition(int start, int halt, uint filterCount, Guid* filter, uint flags, int* next, int* found, int* foundOffset);

    [PreserveSig]
    int RetrieveRequestedAttrs(uint count, TextServices.TS_ATTRVAL* values, uint* fetched);

    [PreserveSig]
    int GetEndACP(int* end);

    [PreserveSig]
    int GetActiveView(uint* view);

    [PreserveSig]
    int GetACPFromPoint(uint view, User32.POINT* screen, uint flags, int* offset);

    [PreserveSig]
    int GetTextExt(uint view, int start, int end, User32.RECT* bounds, int* clipped);

    [PreserveSig]
    int GetScreenExt(uint view, User32.RECT* bounds);

    [PreserveSig]
    int GetWnd(uint view, nint* hwnd);
}

/// <summary>
/// What a context's owner hears of the compositions in it (<c>ITfContextOwnerCompositionSink</c>): the text services
/// find it on the text store.
/// </summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("5F20AA40-B57A-4F34-96AB-3576F377CC79")]
internal unsafe partial interface ITfContextOwnerCompositionSink
{
    [PreserveSig]
    int OnStartComposition(ITfCompositionView* composition, int* ok);

    [PreserveSig]
    int OnUpdateComposition(ITfCompositionView* composition, ITfRange* newRange);

    [PreserveSig]
    int OnEndComposition(ITfCompositionView* composition);
}

/// <summary>
/// What hears each edit session's end on a context (<c>ITfTextEditSink</c>), with a cookie to read what it left.
/// </summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("8127D409-CCD3-4683-967A-B43D5B482BF7")]
internal unsafe partial interface ITfTextEditSink
{
    [PreserveSig]
    int OnEndEdit(ITfContext* context, uint readCookie, void* record);
}

/// <summary>
/// What a document's text is (<c>ITfInputScope</c>), the value of its <c>GUID_PROP_INPUTSCOPE</c> attribute: input
/// methods and the touch keyboard read it to choose their mode and layout.
/// </summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("fde1eaee-6924-4cdf-91e7-da38cff5559d")]
internal unsafe partial interface ITfInputScope
{
    [PreserveSig]
    int GetInputScopes(int** scopes, uint* count);

    [PreserveSig]
    int GetPhrase(void*** phrases, uint* count);

    [PreserveSig]
    int GetRegularExpression(void** expression);

    [PreserveSig]
    int GetSRGS(void** srgs);

    [PreserveSig]
    int GetXML(void** xml);
}
