using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// The text services framework (TSF, <c>msctf.idl</c> and <c>TextStor.idl</c>): the thread's manager of input methods,
/// its documents and their contexts, the compositions input methods make in them, and what a text store (the app's
/// side, <c>ITextStoreACP</c>) exchanges with it. Slots and values are those of the Windows SDK's IDL (10.0.26100).
/// </summary>
internal static class TextServices
{
    public static readonly Guid CLSID_TF_ThreadMgr = new(0x529A9E6B, 0x6587, 0x4F23, 0xAB, 0x9E, 0x9C, 0x7D, 0x68, 0x3E, 0x3C, 0x50);

    /// <summary>A context's compartment that, set to 1, keeps the keyboard's input methods out of it (<c>GUID_COMPARTMENT_KEYBOARD_DISABLED</c>).</summary>
    public static readonly Guid GUID_COMPARTMENT_KEYBOARD_DISABLED = new(0x71A5B253, 0x1951, 0x466B, 0x9F, 0xBC, 0x9C, 0x88, 0x08, 0xFA, 0x84, 0xF2);

    /// <summary>A context's compartment that, set to 1, says the context has no text for the input methods (<c>GUID_COMPARTMENT_EMPTYCONTEXT</c>).</summary>
    public static readonly Guid GUID_COMPARTMENT_EMPTYCONTEXT = new(0xD7487DBF, 0x804E, 0x41C5, 0x89, 0x4D, 0xAD, 0x96, 0xFD, 0x4E, 0xEA, 0x13);

    public static readonly Guid CLSID_TF_CategoryMgr = new(0xA4B544A1, 0x438D, 0x4B41, 0x93, 0x25, 0x86, 0x95, 0x23, 0xE2, 0xD6, 0xC7);

    public static readonly Guid CLSID_TF_DisplayAttributeMgr = new(0x3CE74DE4, 0x53D3, 0x4D74, 0x8B, 0x83, 0x43, 0x1B, 0x38, 0x28, 0xBA, 0x53);

    /// <summary>
    /// The property of composed text saying how it is to look (<c>GUID_PROP_ATTRIBUTE</c>): its value an atom, for the id
    /// of a display attribute (<see cref="ITfDisplayAttributeInfo"/>), which also says what the text is to the input method.
    /// </summary>
    public static readonly Guid GUID_PROP_ATTRIBUTE = new(0x34B45670, 0x7526, 0x11D2, 0xA1, 0x47, 0x00, 0x10, 0x5A, 0x27, 0x99, 0xB5);

    public static readonly Guid IID_ITextStoreACPSink = new(0x22D44C94, 0xA419, 0x4542, 0xA2, 0x72, 0xAE, 0x26, 0x09, 0x3E, 0xCE, 0xCF);

    // TS_E_* and TS_S_ASYNC: MAKE_HRESULT(severity, FACILITY_ITF, code).
    public const int TS_E_INVALIDPOS = unchecked((int)0x80040200);
    public const int TS_E_NOLOCK = unchecked((int)0x80040201);
    public const int TS_E_NOOBJECT = unchecked((int)0x80040202);
    public const int TS_E_NOLAYOUT = unchecked((int)0x80040206);
    public const int TS_E_INVALIDPOINT = unchecked((int)0x80040207);
    public const int TS_E_SYNCHRONOUS = unchecked((int)0x80040208);
    public const int TS_E_READONLY = unchecked((int)0x80040209);
    public const int TS_S_ASYNC = 0x00040300;

    /// <summary>A sink already advised (<c>CONNECT_E_ADVISELIMIT</c>).</summary>
    public const int CONNECT_E_ADVISELIMIT = unchecked((int)0x80040201);

    /// <summary>No such sink advised (<c>CONNECT_E_NOCONNECTION</c>).</summary>
    public const int CONNECT_E_NOCONNECTION = unchecked((int)0x80040200);

    // What the sink is told of (dwMask of AdviseSink).
    public const uint TS_AS_TEXT_CHANGE = 0x01;
    public const uint TS_AS_SEL_CHANGE = 0x02;
    public const uint TS_AS_LAYOUT_CHANGE = 0x04;
    public const uint TS_AS_ATTR_CHANGE = 0x08;
    public const uint TS_AS_STATUS_CHANGE = 0x10;

    // Locks.
    public const uint TS_LF_SYNC = 0x1;
    public const uint TS_LF_READ = 0x2;
    public const uint TS_LF_READWRITE = 0x6;

    // A document's state (TS_STATUS).
    public const uint TS_SD_READONLY = 0x001;
    public const uint TS_SS_NOHIDDENTEXT = 0x008;
    public const uint TS_SS_MULTILINE = 0x080;

    // InsertTextAtSelection.
    public const uint TS_IAS_NOQUERY = 0x1;
    public const uint TS_IAS_QUERYONLY = 0x2;

    public const uint TS_DEFAULT_SELECTION = 0xFFFFFFFF;

    // TsActiveSelEnd, TsLayoutCode, TsRunType.
    public const int TS_AE_END = 2;
    public const int TS_LC_CHANGE = 1;
    public const int TS_RT_PLAIN = 0;

    // ITfDocumentMgr::Pop.
    public const uint TF_POPF_ALL = 0x1;

    // Edit sessions.
    public const uint TF_ES_SYNC = 0x1;
    public const uint TF_ES_READ = 0x2;
    public const uint TF_ES_READWRITE = 0x6;

    // ITfInsertAtSelection.
    public const uint TF_IAS_QUERYONLY = 0x2;

    // TfAnchor.
    public const int TF_ANCHOR_START = 0;
    public const int TF_ANCHOR_END = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct TS_STATUS
    {
        public uint dwDynamicFlags;
        public uint dwStaticFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TS_TEXTCHANGE
    {
        public int acpStart;
        public int acpOldEnd;
        public int acpNewEnd;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TS_SELECTION_ACP
    {
        public int acpStart;
        public int acpEnd;
        public int ase;
        public int fInterimChar;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct TS_RUNINFO
    {
        public uint uCount;
        public int type;
    }

    /// <summary>
    /// The attribute of a document's text saying what it is (<c>GUID_PROP_INPUTSCOPE</c>): its value an
    /// <c>ITfInputScope</c>, which input methods and the touch keyboard read.
    /// </summary>
    public static readonly Guid GUID_PROP_INPUTSCOPE = new(0x1713dd5a, 0x68e7, 0x4a5b, 0x9a, 0xf6, 0x59, 0x2a, 0x59, 0x5c, 0x77, 0x8d);

    // Input scopes (InputScope), as ITfInputScope gives them.
    public const int IS_DEFAULT = 0;
    public const int IS_URL = 1;
    public const int IS_EMAIL_SMTPEMAILADDRESS = 5;
    public const int IS_NUMBER = 29;
    public const int IS_PASSWORD = 31;
    public const int IS_TELEPHONE_FULLTELEPHONENUMBER = 32;
    public const int IS_SEARCH = 50;

    /// <summary>An attribute's value (<c>TS_ATTRVAL</c>: its id, an overlap id and a VARIANT): the store's only one is its input scope.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct TS_ATTRVAL
    {
        public Guid idAttr;
        public uint dwOverlapId;
        public Variant varValue;
    }

    /// <summary>A VARIANT, as compartments hold an integer in one (<c>VT_I4</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Variant
    {
        public ushort vt;
        public ushort reserved1;
        public ushort reserved2;
        public ushort reserved3;
        public nint value;
        public nint value2;

        public const ushort VT_I4 = 3;
        public const ushort VT_UNKNOWN = 13;

        public static Variant Int32(int value) => new() { vt = VT_I4, value = value };
    }

    // What composed text is to its input method (TF_DA_ATTR_INFO): the clause it converts, converted already or not yet, or another converted already.
    public const int TF_ATTR_TARGET_CONVERTED = 1;
    public const int TF_ATTR_CONVERTED = 2;
    public const int TF_ATTR_TARGET_NOTCONVERTED = 3;

    /// <summary>A color of a display attribute: none, a system color's index or an RGB value.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct TF_DA_COLOR
    {
        public int type;
        public uint value;
    }

    /// <summary>How composed text is to look, and what it is to the input method (<c>TF_DISPLAYATTRIBUTE</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct TF_DISPLAYATTRIBUTE
    {
        public TF_DA_COLOR crText;
        public TF_DA_COLOR crBk;
        public int lsStyle;
        public int fBoldLine;
        public TF_DA_COLOR crLine;
        public int bAttr;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct TF_SELECTION
    {
        public ITfRange* range;
        public int ase;
        public int fInterimChar;
    }
}

/// <summary>The thread's manager of the text services (<c>ITfThreadMgr</c>): activated once per UI thread.</summary>
internal unsafe struct ITfThreadMgr
{
    public static readonly Guid IID = new(0xAA80E801, 0x2021, 0x11D2, 0x93, 0xE0, 0x00, 0x60, 0xB0, 0x67, 0xB8, 0x6E);

    /// <summary>Starts the text services on the calling thread for this client, whose id it gives.</summary>
    public int Activate(uint* clientId) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfThreadMgr*, uint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), clientId);

    public int Deactivate() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfThreadMgr*, int>)Com.Slot(ref this, 4))(Com.This(ref this));

    public int CreateDocumentMgr(ITfDocumentMgr** document) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfThreadMgr*, ITfDocumentMgr**, int>)Com.Slot(ref this, 5))(Com.This(ref this), document);

    /// <summary>The document with the keyboard's focus, if any.</summary>
    public int GetFocus(ITfDocumentMgr** document) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfThreadMgr*, ITfDocumentMgr**, int>)Com.Slot(ref this, 7))(Com.This(ref this), document);

    /// <summary>Gives <paramref name="document"/> the keyboard's focus now (the window it is associated with has the keyboard).</summary>
    public int SetFocus(ITfDocumentMgr* document) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfThreadMgr*, ITfDocumentMgr*, int>)Com.Slot(ref this, 8))(Com.This(ref this), document);

    /// <summary>
    /// Makes <paramref name="document"/> the one with focus whenever <paramref name="hwnd"/> has the keyboard (and now,
    /// if it has); null for none, which keeps the input methods out of the window. The one before comes back owned.
    /// </summary>
    public int AssociateFocus(nint hwnd, ITfDocumentMgr* document, ITfDocumentMgr** previous) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfThreadMgr*, nint, ITfDocumentMgr*, ITfDocumentMgr**, int>)Com.Slot(ref this, 9))(Com.This(ref this), hwnd, document, previous);
}

/// <summary>A document (<c>ITfDocumentMgr</c>): a stack of contexts, the top one's text being what input methods edit.</summary>
internal unsafe struct ITfDocumentMgr
{
    /// <summary>A context over the text store <paramref name="store"/> (an <c>ITextStoreACP</c>), which the system holds a reference to.</summary>
    public int CreateContext(uint clientId, uint flags, void* store, ITfContext** context, uint* editCookie) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfDocumentMgr*, uint, uint, void*, ITfContext**, uint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), clientId, flags, store, context, editCookie);

    public int Push(ITfContext* context) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfDocumentMgr*, ITfContext*, int>)Com.Slot(ref this, 4))(Com.This(ref this), context);

    public int Pop(uint flags) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfDocumentMgr*, uint, int>)Com.Slot(ref this, 5))(Com.This(ref this), flags);

    public int GetTop(ITfContext** context) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfDocumentMgr*, ITfContext**, int>)Com.Slot(ref this, 6))(Com.This(ref this), context);
}

/// <summary>A context (<c>ITfContext</c>): a text store as the text services see it.</summary>
internal unsafe struct ITfContext
{
    public static readonly Guid IID_ITfInsertAtSelection = new(0x55CE16BA, 0x3014, 0x41C1, 0x9C, 0xEB, 0xFA, 0xDE, 0x14, 0x46, 0xAC, 0x6C);
    public static readonly Guid IID_ITfContextComposition = new(0xD40C8AAE, 0xAC92, 0x4FC7, 0x9A, 0x11, 0x0E, 0xE0, 0xE2, 0x3A, 0xA3, 0x9B);
    public static readonly Guid IID_ITfContextOwnerCompositionServices = new(0x86462810, 0x593B, 0x4916, 0x97, 0x64, 0x19, 0xC0, 0x8E, 0x9C, 0xE1, 0x10);
    public static readonly Guid IID_ITfCompartmentMgr = new(0x7DCF57AC, 0x18AD, 0x438B, 0x82, 0x4D, 0x97, 0x9B, 0xFF, 0xB7, 0x4B, 0x7C);

    public static readonly Guid IID_ITfSource = new(0x4EA48A35, 0x60AE, 0x446F, 0x8F, 0xD6, 0xE6, 0xA8, 0xD8, 0x24, 0x59, 0xF7);

    /// <summary>Runs <paramref name="session"/> (an <c>ITfEditSession</c>) under the store's lock, as an input method edits.</summary>
    public int RequestEditSession(uint clientId, void* session, uint flags, int* sessionResult) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfContext*, uint, void*, uint, int*, int>)Com.Slot(ref this, 3))(Com.This(ref this), clientId, session, flags, sessionResult);

    public int GetSelection(uint editCookie, uint index, uint count, TextServices.TF_SELECTION* selection, uint* fetched) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfContext*, uint, uint, uint, TextServices.TF_SELECTION*, uint*, int>)Com.Slot(ref this, 5))(Com.This(ref this), editCookie, index, count, selection, fetched);

    public int SetSelection(uint editCookie, uint count, TextServices.TF_SELECTION* selection) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfContext*, uint, uint, TextServices.TF_SELECTION*, int>)Com.Slot(ref this, 6))(Com.This(ref this), editCookie, count, selection);

    /// <summary>The context's one view (<c>GetActiveView</c>), where its text is shown.</summary>
    public int GetActiveView(ITfContextView** view) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfContext*, ITfContextView**, int>)Com.Slot(ref this, 9))(Com.This(ref this), view);

    /// <summary>What <paramref name="id"/> says of parts of the context's text (<see cref="TextServices.GUID_PROP_ATTRIBUTE"/>).</summary>
    public int GetProperty(Guid* id, ITfProperty** property) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfContext*, Guid*, ITfProperty**, int>)Com.Slot(ref this, 12))(Com.This(ref this), id, property);
}

/// <summary>What an object tells its sinks (<c>ITfSource</c>).</summary>
internal unsafe struct ITfSource
{
    /// <summary>Tells <paramref name="sink"/>, by its interface <paramref name="iid"/>, until <see cref="UnadviseSink"/>; the system holds a reference to it.</summary>
    public int AdviseSink(Guid* iid, void* sink, uint* cookie) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfSource*, Guid*, void*, uint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), iid, sink, cookie);

    public int UnadviseSink(uint cookie) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfSource*, uint, int>)Com.Slot(ref this, 4))(Com.This(ref this), cookie);
}

/// <summary>A property of a context's text (<c>ITfProperty</c>, after the <c>ITfReadOnlyProperty</c> it extends): a value for each part that has one.</summary>
internal unsafe struct ITfProperty
{
    /// <summary>The parts of the text with a value, within <paramref name="target"/> (null for all of it).</summary>
    public int EnumRanges(uint editCookie, IEnumTfRanges** ranges, ITfRange* target) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfProperty*, uint, IEnumTfRanges**, ITfRange*, int>)Com.Slot(ref this, 4))(Com.This(ref this), editCookie, ranges, target);

    public int GetValue(uint editCookie, ITfRange* range, TextServices.Variant* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfProperty*, uint, ITfRange*, TextServices.Variant*, int>)Com.Slot(ref this, 5))(Com.This(ref this), editCookie, range, value);

    /// <summary>Gives <paramref name="range"/> a value, as the input method that composes it does.</summary>
    public int SetValue(uint editCookie, ITfRange* range, TextServices.Variant* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfProperty*, uint, ITfRange*, TextServices.Variant*, int>)Com.Slot(ref this, 9))(Com.This(ref this), editCookie, range, value);

    public int Clear(uint editCookie, ITfRange* range) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfProperty*, uint, ITfRange*, int>)Com.Slot(ref this, 10))(Com.This(ref this), editCookie, range);
}

/// <summary>Ranges, one after another (<c>IEnumTfRanges</c>).</summary>
internal unsafe struct IEnumTfRanges
{
    /// <summary>The next one, owned; false after the last.</summary>
    public bool Next(ITfRange** range)
    {
        uint fetched = 0;
        return ((delegate* unmanaged[Stdcall, MemberFunction]<IEnumTfRanges*, uint, ITfRange**, uint*, int>)Com.Slot(ref this, 4))(Com.This(ref this), 1, range, &fetched) >= 0
            && fetched == 1;
    }
}

/// <summary>The text services' categories (<c>ITfCategoryMgr</c>), which also give ids short atoms.</summary>
internal unsafe struct ITfCategoryMgr
{
    public static readonly Guid IID = new(0xC3ACEFB5, 0xF69D, 0x4905, 0x93, 0x8F, 0xFC, 0xAD, 0xCF, 0x4B, 0xE8, 0x30);

    /// <summary>The atom that stands for <paramref name="id"/>.</summary>
    public int RegisterGuid(Guid* id, uint* atom) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfCategoryMgr*, Guid*, uint*, int>)Com.Slot(ref this, 14))(Com.This(ref this), id, atom);

    /// <summary>The id <paramref name="atom"/> stands for.</summary>
    public int GetGuid(uint atom, Guid* id) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfCategoryMgr*, uint, Guid*, int>)Com.Slot(ref this, 15))(Com.This(ref this), atom, id);
}

/// <summary>The display attributes the input methods register (<c>ITfDisplayAttributeMgr</c>).</summary>
internal unsafe struct ITfDisplayAttributeMgr
{
    public static readonly Guid IID = new(0x8DED7393, 0x5DB1, 0x475C, 0x9E, 0x71, 0xA3, 0x91, 0x11, 0xB0, 0xFF, 0x67);

    public int EnumDisplayAttributeInfo(IEnumTfDisplayAttributeInfo** attributes) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfDisplayAttributeMgr*, IEnumTfDisplayAttributeInfo**, int>)Com.Slot(ref this, 4))(Com.This(ref this), attributes);

    /// <summary>The attribute <paramref name="id"/>, owned, and the input method it is of.</summary>
    public int GetDisplayAttributeInfo(Guid* id, ITfDisplayAttributeInfo** info, Guid* owner) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfDisplayAttributeMgr*, Guid*, ITfDisplayAttributeInfo**, Guid*, int>)Com.Slot(ref this, 5))(Com.This(ref this), id, info, owner);
}

/// <summary>Display attributes, one after another (<c>IEnumTfDisplayAttributeInfo</c>).</summary>
internal unsafe struct IEnumTfDisplayAttributeInfo
{
    /// <summary>The next one, owned; false after the last.</summary>
    public bool Next(ITfDisplayAttributeInfo** info)
    {
        uint fetched = 0;
        return ((delegate* unmanaged[Stdcall, MemberFunction]<IEnumTfDisplayAttributeInfo*, uint, ITfDisplayAttributeInfo**, uint*, int>)Com.Slot(ref this, 4))(Com.This(ref this), 1, info, &fetched) >= 0
            && fetched == 1;
    }
}

/// <summary>One display attribute (<c>ITfDisplayAttributeInfo</c>).</summary>
internal unsafe struct ITfDisplayAttributeInfo
{
    public int GetGuid(Guid* id) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfDisplayAttributeInfo*, Guid*, int>)Com.Slot(ref this, 3))(Com.This(ref this), id);

    public int GetAttributeInfo(TextServices.TF_DISPLAYATTRIBUTE* attribute) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfDisplayAttributeInfo*, TextServices.TF_DISPLAYATTRIBUTE*, int>)Com.Slot(ref this, 5))(Com.This(ref this), attribute);
}

/// <summary>A range of a context's text (<c>ITfRange</c>, and <c>ITfRangeACP</c> after it, which says it in offsets).</summary>
internal unsafe struct ITfRange
{
    public static readonly Guid IID_ITfRangeACP = new(0x057A6296, 0x029B, 0x4154, 0xB7, 0x9A, 0x0D, 0x46, 0x1D, 0x4E, 0xA9, 0x4C);

    public int GetText(uint editCookie, uint flags, char* text, uint max, uint* count) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfRange*, uint, uint, char*, uint, uint*, int>)Com.Slot(ref this, 3))(Com.This(ref this), editCookie, flags, text, max, count);

    public int SetText(uint editCookie, uint flags, char* text, int count) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfRange*, uint, uint, char*, int, int>)Com.Slot(ref this, 4))(Com.This(ref this), editCookie, flags, text, count);

    /// <summary>Moves the start by up to <paramref name="count"/> characters (negative toward the text's start).</summary>
    public int ShiftStart(uint editCookie, int count, int* moved, void* halt) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfRange*, uint, int, int*, void*, int>)Com.Slot(ref this, 8))(Com.This(ref this), editCookie, count, moved, halt);

    public int ShiftEnd(uint editCookie, int count, int* moved, void* halt) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfRange*, uint, int, int*, void*, int>)Com.Slot(ref this, 9))(Com.This(ref this), editCookie, count, moved, halt);

    /// <summary>Makes the range empty at its start or end (<see cref="TextServices.TF_ANCHOR_START"/>).</summary>
    public int Collapse(uint editCookie, int anchor) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfRange*, uint, int, int>)Com.Slot(ref this, 15))(Com.This(ref this), editCookie, anchor);

    public int Clone(ITfRange** clone) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfRange*, ITfRange**, int>)Com.Slot(ref this, 23))(Com.This(ref this), clone);

    /// <summary>Where the range starts and how long it is, in offsets (<c>ITfRangeACP::GetExtent</c>, after ITfRange's 22 methods); the range must be an <c>ITfRangeACP</c>.</summary>
    public int GetExtent(int* start, int* length) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfRange*, int*, int*, int>)Com.Slot(ref this, 25))(Com.This(ref this), start, length);

    /// <summary>
    /// Where <paramref name="range"/> starts and how long it is, in offsets: asked of its <c>ITfRangeACP</c>; false if it
    /// has none or can't say.
    /// </summary>
    public static bool Extent(ITfRange* range, out int start, out int length)
    {
        start = length = 0;
        if (range is null) return false;
        var iid = IID_ITfRangeACP;
        ITfRange* acp = null;
        if (((IUnknown*)range)->QueryInterface(&iid, (void**)&acp) < 0) return false;
        try
        {
            int s, l;
            if (acp->GetExtent(&s, &l) < 0) return false;
            start = s;
            length = l;
            return true;
        }
        finally
        {
            Com.Release(ref acp);
        }
    }
}

/// <summary>A composition as the context's owner sees it (<c>ITfCompositionView</c>).</summary>
internal unsafe struct ITfCompositionView
{
    public int GetRange(ITfRange** range) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfCompositionView*, ITfRange**, int>)Com.Slot(ref this, 4))(Com.This(ref this), range);

    /// <summary>Where the composition is, in offsets; false if it can't say.</summary>
    public bool Extent(out int start, out int length)
    {
        ITfRange* range = null;
        start = length = 0;
        if (GetRange(&range) < 0) return false;
        try
        {
            return ITfRange.Extent(range, out start, out length);
        }
        finally
        {
            Com.Release(ref range);
        }
    }
}

/// <summary>
/// A context's compositions (<c>ITfContextComposition</c>, and <c>ITfContextOwnerCompositionServices</c> after it,
/// whose one method ends one for the context's owner).
/// </summary>
internal unsafe struct ITfContextComposition
{
    /// <summary>Starts a composition over <paramref name="range"/>, as an input method does (in an edit session, with its cookie).</summary>
    public int StartComposition(uint editCookie, ITfRange* range, void* sink, ITfComposition** composition) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfContextComposition*, uint, ITfRange*, void*, ITfComposition**, int>)Com.Slot(ref this, 3))(Com.This(ref this), editCookie, range, sink, composition);

    /// <summary>Ends <paramref name="composition"/> (null for every one) for the context's owner (<c>TerminateComposition</c>).</summary>
    public int TerminateComposition(ITfCompositionView* composition) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfContextComposition*, ITfCompositionView*, int>)Com.Slot(ref this, 7))(Com.This(ref this), composition);
}

/// <summary>A composition as the input method that started it holds it (<c>ITfComposition</c>).</summary>
internal unsafe struct ITfComposition
{
    public int GetRange(ITfRange** range) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfComposition*, ITfRange**, int>)Com.Slot(ref this, 3))(Com.This(ref this), range);

    /// <summary>Moves the composition's start to <paramref name="newStart"/>'s: what it leaves behind is committed.</summary>
    public int ShiftStart(uint editCookie, ITfRange* newStart) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfComposition*, uint, ITfRange*, int>)Com.Slot(ref this, 4))(Com.This(ref this), editCookie, newStart);

    public int EndComposition(uint editCookie) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfComposition*, uint, int>)Com.Slot(ref this, 6))(Com.This(ref this), editCookie);
}

/// <summary>Inserting at a context's selection (<c>ITfInsertAtSelection</c>), as an input method types.</summary>
internal unsafe struct ITfInsertAtSelection
{
    public int InsertTextAtSelection(uint editCookie, uint flags, char* text, int count, ITfRange** range) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfInsertAtSelection*, uint, uint, char*, int, ITfRange**, int>)Com.Slot(ref this, 3))(Com.This(ref this), editCookie, flags, text, count, range);
}

/// <summary>An object's compartments (<c>ITfCompartmentMgr</c>): named values the text services read.</summary>
internal unsafe struct ITfCompartmentMgr
{
    public int GetCompartment(Guid* id, ITfCompartment** compartment) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfCompartmentMgr*, Guid*, ITfCompartment**, int>)Com.Slot(ref this, 3))(Com.This(ref this), id, compartment);
}

/// <summary>A compartment (<c>ITfCompartment</c>): one value.</summary>
internal unsafe struct ITfCompartment
{
    public int SetValue(uint clientId, TextServices.Variant* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfCompartment*, uint, TextServices.Variant*, int>)Com.Slot(ref this, 3))(Com.This(ref this), clientId, value);

    public int GetValue(TextServices.Variant* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfCompartment*, TextServices.Variant*, int>)Com.Slot(ref this, 4))(Com.This(ref this), value);
}

/// <summary>What the text services listen with to a text store (<c>ITextStoreACPSink</c>): told what changed without them, and given the lock.</summary>
internal unsafe struct ITextStoreACPSink
{
    public int OnTextChange(uint flags, TextServices.TS_TEXTCHANGE* change) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITextStoreACPSink*, uint, TextServices.TS_TEXTCHANGE*, int>)Com.Slot(ref this, 3))(Com.This(ref this), flags, change);

    public int OnSelectionChange() =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITextStoreACPSink*, int>)Com.Slot(ref this, 4))(Com.This(ref this));

    public int OnLayoutChange(int code, uint view) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITextStoreACPSink*, int, uint, int>)Com.Slot(ref this, 5))(Com.This(ref this), code, view);

    public int OnStatusChange(uint flags) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITextStoreACPSink*, uint, int>)Com.Slot(ref this, 6))(Com.This(ref this), flags);

    /// <summary>The attributes <paramref name="attributes"/> of the text from <paramref name="start"/> to <paramref name="end"/> changed (<c>OnAttrsChange</c>).</summary>
    public int OnAttrsChange(int start, int end, uint count, Guid* attributes) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITextStoreACPSink*, int, int, uint, Guid*, int>)Com.Slot(ref this, 7))(Com.This(ref this), start, end, count, attributes);

    /// <summary>Gives the text services the lock they asked for (<c>RequestLock</c>): they read and edit the store inside this call.</summary>
    public int OnLockGranted(uint flags) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITextStoreACPSink*, uint, int>)Com.Slot(ref this, 8))(Com.This(ref this), flags);
}

/// <summary>Where a context's text is shown (<c>ITfContextView</c>), as input methods place their candidates by it.</summary>
internal unsafe struct ITfContextView
{
    /// <summary>Where <paramref name="range"/> is shown on the screen, in pixels, and whether some of it is cut off.</summary>
    public int GetTextExt(uint editCookie, ITfRange* range, User32.RECT* bounds, int* clipped) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<ITfContextView*, uint, ITfRange*, User32.RECT*, int*, int>)Com.Slot(ref this, 4))(Com.This(ref this), editCookie, range, bounds, clipped);
}
