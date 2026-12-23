using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.TextServices;

namespace Cis.Platform.Windows;

/// <summary>
/// A view's text store (<c>ITextStoreACP</c>): the editable with the view's focus as the text services read and edit
/// it, in UTF-16 offsets of its whole text, and what the view's context hears of the compositions input methods make
/// in it (<c>ITfContextOwnerCompositionSink</c>) and of their edit sessions' ends (<c>ITfTextEditSink</c>).
/// </summary>
/// <remarks>
/// <para>
/// The store keeps no copy of the text: every read goes to the <see cref="ITextInputClient"/>, and every edit is made
/// through it before the call returns, as its contract asks. TSF reads and edits only under a lock it asks for
/// (<see cref="RequestLock"/>), granted at once when none is held; one asked for while one is held is granted after it,
/// unless it had to be granted at once (<c>TS_E_SYNCHRONOUS</c>). What the app changes meanwhile, and a different
/// editable taking the focus, is told to TSF once the lock is let go, as it may not be told during one.
/// </para>
/// <para>
/// Text an input method inserts with no composition is committed (<see cref="ITextInputClient.CommitText"/>). While a
/// composition is under way (from <see cref="OnStartComposition"/> to <see cref="OnEndComposition"/>) its edits make
/// the client's composition instead: the text from the composition's start to its end, with the edit in it. A
/// composition started over text already there (reconversion) marks that text as the composition. When the input
/// method moves the composition's ends (committing a clause), the text left inside is marked as the composition. A
/// read-only editable and a password take no composition. A password's window isn't given the store's document at all
/// but the one with the keyboard's input methods off (<see cref="WinTextServices.Disabled"/>): only plain keys type
/// into it, as characters.
/// </para>
/// <para>
/// A client's selection in a composition is the clause being converted (<see cref="ITextInputClient.SetComposition"/>),
/// but an input method here selects only a caret and says which clause that is in the text's display attributes. They
/// are read as each of its edit sessions ends: while there is such a clause the client selects it, and TSF is still
/// given the caret the input method put.
/// </para>
/// <para>
/// Each edit is told back as the range it replaced and the length the client's text changed by, which also holds
/// when the client folds line breaks out of single-line text (<see cref="TextInputOptions.ToSingleLine"/>).
/// </para>
/// </remarks>
[GeneratedComClass]
internal sealed unsafe partial class WinTextStore : ITextStoreACP, ITfContextOwnerCompositionSink, ITfTextEditSink
{
    // The one view TSF is told of.
    private const uint ViewCookie = 1;

    private static readonly Guid s_iidUnknown = new(0x00000000, 0x0000, 0x0000, 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46);

    private readonly WinTextServices _services;
    private readonly WinView _view;
    private ITfDocumentMgr* _document;
    private ITfContext* _context;
    private ITextStoreACPSink* _sink;
    private uint _sinkMask;
    // The lock TSF holds (TS_LF_READ or TS_LF_READWRITE), 0 for none, and the one asked for meanwhile.
    private uint _lock;
    private uint _queued;
    private ITextInputClient? _client;
    private TextInputOptions _options;
    // What the text is, for the text services (GUID_PROP_INPUTSCOPE), and whether they asked for it since it was last given.
    private readonly WinInputScope _inputScope = new();
    private bool _inputScopeAsked;
    // The text's length as TSF last heard it.
    private int _knownLength;
    // Whether an input method's composition is under way in the context.
    private bool _composing;
    // The input method's own selection, while the client's is the clause it converts.
    private TextRange? _caret;
    // What the context's edit sessions are told by (ITfSource).
    private uint _editCookie;
    // Whether the client is being edited for TSF: what it tells of that is TSF's own doing.
    private bool _applying;
    // Whether the app is ending the composition, which the client already did.
    private bool _ending;
    // What the app changed while a lock was held, and an editable given while one was.
    private TextInputChanges _deferred;
    private bool _swapDeferred;
    private ITextInputClient? _nextClient;
    private TextInputOptions _nextOptions;

    private WinTextStore(WinTextServices services, WinView view)
    {
        _services = services;
        _view = view;
    }

    /// <summary>
    /// A store for <paramref name="view"/>, in a document of its own with one context over it; null if TSF wouldn't
    /// make them. The window is associated with the empty document until an editable is given.
    /// </summary>
    public static WinTextStore? Create(WinTextServices services, WinView view)
    {
        var store = new WinTextStore(services, view);
        ITfDocumentMgr* document = null;
        ITfContext* context = null;
        var unknown = ComObjects.InterfaceOf<ITextStoreACP>(store);
        try
        {
            uint cookie;
            if (services.Manager->CreateDocumentMgr(&document) < 0 || document is null) return null;
            if (document->CreateContext(services.ClientId, 0, unknown, &context, &cookie) < 0 || context is null) return null;
            if (document->Push(context) < 0) return null;
            store._document = document;
            store._context = context;
            document = null;
            context = null;
            store.ListenToEdits(unknown);
        }
        finally
        {
            Com.Release(ref context);
            Com.Release(ref document);
            var held = (IUnknown*)unknown;
            Com.Release(ref held);
        }
        services.Associate(view.Handle, null);
        return store;
    }

    /// <summary>Has the context tell the store of its edit sessions' ends; without it, the clause being converted isn't marked.</summary>
    private void ListenToEdits(void* self)
    {
        var iid = ITfContext.IID_ITfSource;
        ITfSource* source = null;
        if (((IUnknown*)_context)->QueryInterface(&iid, (void**)&source) < 0) return;
        var sink = typeof(ITfTextEditSink).GUID;
        uint cookie = 0;
        if (source->AdviseSink(&sink, self, &cookie) >= 0) _editCookie = cookie;
        Com.Release(ref source);
    }

    private void StopListening()
    {
        if (_editCookie == 0 || _context is null) return;
        var iid = ITfContext.IID_ITfSource;
        ITfSource* source = null;
        if (((IUnknown*)_context)->QueryInterface(&iid, (void**)&source) < 0) return;
        _ = source->UnadviseSink(_editCookie);
        _editCookie = 0;
        Com.Release(ref source);
    }

    /// <summary>The store's context, which input methods edit the text in.</summary>
    internal ITfContext* Context => _context;

    /// <summary>
    /// The editable with the view's focus (null for none) and what it takes: TSF hears its text replaced the old one's,
    /// and the window is associated with the store's document, or the empty one when nothing takes text.
    /// </summary>
    public void Attach(ITextInputClient? client, TextInputOptions options)
    {
        if (_lock != 0)
        {
            _swapDeferred = true;
            _nextClient = client;
            _nextOptions = options;
            return;
        }
        Swap(client, options);
    }

    private void Swap(ITextInputClient? client, TextInputOptions options)
    {
        var same = ReferenceEquals(client, _client) && options == _options;
        var kindChanged = options.Kind != _options.Kind;
        if (_composing && !ReferenceEquals(client, _client)) EndComposition();
        if (!ReferenceEquals(client, _client)) _caret = null;
        _client = client;
        _options = options;
        _inputScope.Kind = options.Kind;
        if (_document is null) return;
        // A password types as plain keys, with the input methods off (the disabled document); no editable has them off too.
        _services.Associate(_view.Handle, client is null ? null : options.Kind == TextInputKind.Password ? _services.Disabled : _document);
        if (same) return;
        TellTextChanged();
        if ((_sinkMask & TS_AS_SEL_CHANGE) != 0 && _sink is not null) _ = _sink->OnSelectionChange();
        if ((_sinkMask & TS_AS_STATUS_CHANGE) != 0 && _sink is not null) _ = _sink->OnStatusChange(0);
        if ((_sinkMask & TS_AS_LAYOUT_CHANGE) != 0 && _sink is not null) _ = _sink->OnLayoutChange(TS_LC_CHANGE, ViewCookie);
        // Another kind of text (an email address after a name): the input methods ask what it is again.
        if (kindChanged && (_sinkMask & TS_AS_ATTR_CHANGE) != 0 && _sink is not null)
        {
            var scope = GUID_PROP_INPUTSCOPE;
            _ = _sink->OnAttrsChange(0, _client?.Length ?? 0, 1, &scope);
        }
    }

    /// <summary>What the app changed in the editable without TSF, told to it (once any lock is let go).</summary>
    public void Changed(TextInputChanges changes)
    {
        if (_applying) changes &= ~(TextInputChanges.Text | TextInputChanges.Selection);
        if (changes == TextInputChanges.None) return;
        // The app's selection now, not the input method's.
        if ((changes & (TextInputChanges.Text | TextInputChanges.Selection | TextInputChanges.CompositionEnded)) != 0) _caret = null;
        if (_lock != 0)
        {
            _deferred |= changes;
            return;
        }
        if ((changes & TextInputChanges.CompositionEnded) != 0 && _composing) EndComposition();
        if ((changes & TextInputChanges.Text) != 0) TellTextChanged();
        if (_sink is null) return;
        if ((changes & TextInputChanges.Selection) != 0 && (_sinkMask & TS_AS_SEL_CHANGE) != 0) _ = _sink->OnSelectionChange();
        if ((changes & TextInputChanges.Geometry) != 0 && (_sinkMask & TS_AS_LAYOUT_CHANGE) != 0) _ = _sink->OnLayoutChange(TS_LC_CHANGE, ViewCookie);
    }

    /// <summary>The view is going: its document leaves TSF, and the window is associated with none.</summary>
    public void Close()
    {
        _client = null;
        StopListening();
        _services.Dissociate(_view.Handle);
        if (_document is not null) _ = _document->Pop(TF_POPF_ALL);
        Com.Release(ref _context);
        Com.Release(ref _document);
        Com.Release(ref _sink);
    }

    /// <summary>Tells TSF the whole text was replaced: it reads again what it needs.</summary>
    private void TellTextChanged()
    {
        var length = _client?.Length ?? 0;
        var change = new TS_TEXTCHANGE { acpStart = 0, acpOldEnd = _knownLength, acpNewEnd = length };
        _knownLength = length;
        if (_sink is not null && (_sinkMask & TS_AS_TEXT_CHANGE) != 0) _ = _sink->OnTextChange(0, &change);
    }

    /// <summary>Ends the input method's composition for the app, whose client already ended its own.</summary>
    private void EndComposition()
    {
        _composing = false;
        if (_context is null) return;
        var iid = ITfContext.IID_ITfContextOwnerCompositionServices;
        ITfContextComposition* services = null;
        if (((IUnknown*)_context)->QueryInterface(&iid, (void**)&services) < 0) return;
        _ending = true;
        try
        {
            _ = services->TerminateComposition(null);
        }
        finally
        {
            _ending = false;
            Com.Release(ref services);
        }
    }

    private bool CanRead => (_lock & TS_LF_READ) != 0;

    private bool CanWrite => (_lock & TS_LF_READWRITE) == TS_LF_READWRITE;

    private bool IsWritable => _client is not null && !_options.IsReadOnly;

    /// <summary>The selection as the input method made it, which the client's isn't while that is the clause being converted.</summary>
    private TextRange Selected => _caret ?? _client?.Selection ?? default;

    private string Fold(string text) => _options.IsMultiline ? text : TextInputOptions.ToSingleLine(text);

    /// <summary>
    /// Replaces <paramref name="start"/> to <paramref name="end"/> with <paramref name="text"/> in the client, as a
    /// composition's edit while one is under way, else as committed text; what changed, for TSF.
    /// </summary>
    private TS_TEXTCHANGE Edit(int start, int end, string text)
    {
        var client = _client!;
        var before = client.Length;
        _caret = null;
        _applying = true;
        try
        {
            if (_composing) Compose(client, start, end, Fold(text));
            else client.CommitText(Fold(text), new TextRange(start, end));
        }
        finally
        {
            _applying = false;
        }
        var after = client.Length;
        _knownLength = after;
        return new TS_TEXTCHANGE { acpStart = start, acpOldEnd = end, acpNewEnd = Math.Max(start, end + after - before) };
    }

    /// <summary>An edit while a composition is under way: the composition becomes its text with the edit made in it.</summary>
    private static void Compose(ITextInputClient client, int start, int end, string text)
    {
        // With no text composed yet, the composition starts where the edit is.
        var composition = client.Composition ?? new TextRange(start, start);
        if (start <= composition.End && end >= composition.Start)
        {
            var from = Math.Min(composition.Start, start);
            var to = Math.Max(composition.End, end);
            var composed = client.GetText(new TextRange(from, start)) + text + client.GetText(new TextRange(end, to));
            var caret = start - from + text.Length;
            client.SetComposition(composed, new TextRange(caret, caret), new TextRange(from, to));
            return;
        }
        // An edit beside the composition (an input method correcting text before it): made as committed text, and the
        // composition marked again where the edit moved it.
        var kept = client.GetText(composition);
        client.FinishComposition();
        client.CommitText(text, new TextRange(start, end));
        var shift = end <= composition.Start ? text.Length - (end - start) : 0;
        client.SetComposition(kept, new TextRange(kept.Length, kept.Length), new TextRange(composition.Start + shift, composition.End + shift));
    }

    /// <summary>Marks the client's text in <paramref name="range"/> as the composition, keeping its selection where it can.</summary>
    private void MarkComposition(TextRange range)
    {
        var client = _client!;
        var text = client.GetText(range);
        var selection = Selected;
        _caret = null;
        var start = Math.Clamp(selection.Start - range.Start, 0, text.Length);
        var end = Math.Clamp(selection.End - range.Start, start, text.Length);
        _applying = true;
        try
        {
            if (client.Composition is not null) client.FinishComposition();
            client.SetComposition(text, new TextRange(start, end), range);
        }
        finally
        {
            _applying = false;
        }
    }

    private bool IsRange(int start, int end) => _client is { } client && start >= 0 && start <= end && end <= client.Length;

    // ---- ITextStoreACP ------------------------------------------------------------------------------------------

    public int AdviseSink(Guid* iid, void* sink, uint mask)
    {
        if (iid is null || sink is null) return Ole32.E_INVALIDARG;
        if (*iid != IID_ITextStoreACPSink) return Ole32.E_INVALIDARG;
        if (_sink is not null)
        {
            if (!SameObject(sink, _sink)) return CONNECT_E_ADVISELIMIT;
            _sinkMask = mask;
            return Ole32.NOERROR;
        }
        var sinkIid = IID_ITextStoreACPSink;
        ITextStoreACPSink* advised = null;
        if (((IUnknown*)sink)->QueryInterface(&sinkIid, (void**)&advised) < 0) return Ole32.E_NOINTERFACE;
        _sink = advised;
        _sinkMask = mask;
        return Ole32.NOERROR;
    }

    public int UnadviseSink(void* sink)
    {
        if (_sink is null || sink is null || !SameObject(sink, _sink)) return CONNECT_E_NOCONNECTION;
        Com.Release(ref _sink);
        _sinkMask = 0;
        return Ole32.NOERROR;
    }

    /// <summary>Whether two interface pointers are one object (their IUnknown is the same).</summary>
    private static bool SameObject(void* a, void* b)
    {
        var iid = s_iidUnknown;
        IUnknown* first = null;
        IUnknown* second = null;
        try
        {
            return ((IUnknown*)a)->QueryInterface(&iid, (void**)&first) >= 0 && ((IUnknown*)b)->QueryInterface(&iid, (void**)&second) >= 0 && first == second;
        }
        finally
        {
            Com.Release(ref first);
            Com.Release(ref second);
        }
    }

    public int RequestLock(uint flags, int* sessionResult)
    {
        if (sessionResult is null) return Ole32.E_INVALIDARG;
        if (_sink is null) return Ole32.E_UNEXPECTED;
        var wanted = flags & TS_LF_READWRITE;
        if (_lock != 0)
        {
            if ((flags & TS_LF_SYNC) != 0)
            {
                *sessionResult = TS_E_SYNCHRONOUS;
                return Ole32.NOERROR;
            }
            _queued |= wanted;
            *sessionResult = TS_S_ASYNC;
            return Ole32.NOERROR;
        }
        *sessionResult = Grant(wanted);
        while (_queued != 0 && _sink is not null)
        {
            var queued = _queued;
            _queued = 0;
            _ = Grant(queued);
        }
        TellDeferred();
        return Ole32.NOERROR;
    }

    private int Grant(uint flags)
    {
        _lock = flags;
        try
        {
            return _sink->OnLockGranted(flags);
        }
        finally
        {
            _lock = 0;
        }
    }

    /// <summary>What came while a lock was held, now that none is.</summary>
    private void TellDeferred()
    {
        if (_swapDeferred)
        {
            _swapDeferred = false;
            var client = _nextClient;
            _nextClient = null;
            Swap(client, _nextOptions);
        }
        var changes = _deferred;
        _deferred = TextInputChanges.None;
        if (changes != TextInputChanges.None) Changed(changes);
    }

    public int GetStatus(TS_STATUS* status)
    {
        if (status is null) return Ole32.E_INVALIDARG;
        status->dwDynamicFlags = IsWritable ? 0 : TS_SD_READONLY;
        status->dwStaticFlags = TS_SS_NOHIDDENTEXT | (_options.IsMultiline ? TS_SS_MULTILINE : 0);
        return Ole32.NOERROR;
    }

    public int QueryInsert(int testStart, int testEnd, uint count, int* resultStart, int* resultEnd)
    {
        if (resultStart is null || resultEnd is null) return Ole32.E_INVALIDARG;
        if (!IsRange(testStart, testEnd)) return Ole32.E_INVALIDARG;
        *resultStart = testStart;
        *resultEnd = testEnd;
        return Ole32.NOERROR;
    }

    public int GetSelection(uint index, uint count, TS_SELECTION_ACP* selection, uint* fetched)
    {
        if (fetched is null || (count > 0 && selection is null)) return Ole32.E_INVALIDARG;
        *fetched = 0;
        if (!CanRead) return TS_E_NOLOCK;
        if (index != 0 && index != TS_DEFAULT_SELECTION) return Ole32.E_INVALIDARG;
        if (count == 0 || _client is null) return Ole32.NOERROR;
        var range = Selected;
        *selection = new TS_SELECTION_ACP { acpStart = range.Start, acpEnd = range.End, ase = TS_AE_END };
        *fetched = 1;
        return Ole32.NOERROR;
    }

    public int SetSelection(uint count, TS_SELECTION_ACP* selection)
    {
        if (count != 1 || selection is null) return Ole32.E_INVALIDARG;
        if (!CanWrite) return TS_E_NOLOCK;
        if (!IsRange(selection->acpStart, selection->acpEnd)) return TS_E_INVALIDPOS;
        _caret = null;
        Select(_client!, new TextRange(selection->acpStart, selection->acpEnd));
        return Ole32.NOERROR;
    }

    private void Select(ITextInputClient client, TextRange selection)
    {
        _applying = true;
        try
        {
            client.SetSelection(selection);
        }
        finally
        {
            _applying = false;
        }
    }

    public int GetText(int start, int end, char* plain, uint plainWanted, uint* plainGiven, TS_RUNINFO* runs, uint runsWanted, uint* runsGiven, int* next)
    {
        if (plainGiven is null || runsGiven is null || next is null || (plainWanted > 0 && plain is null) || (runsWanted > 0 && runs is null)) return Ole32.E_INVALIDARG;
        *plainGiven = 0;
        *runsGiven = 0;
        if (!CanRead) return TS_E_NOLOCK;
        var length = _client?.Length ?? 0;
        var stop = end == -1 ? length : end;
        if (_client is not { } client || !IsRange(start, stop)) return TS_E_INVALIDPOS;
        var count = plainWanted > 0 ? Math.Min(stop - start, (int)Math.Min(plainWanted, int.MaxValue)) : stop - start;
        if (plainWanted > 0 && count > 0)
        {
            var text = client.GetText(new TextRange(start, start + count));
            count = Math.Min(count, text.Length);
            text.AsSpan(0, count).CopyTo(new Span<char>(plain, count));
            *plainGiven = (uint)count;
        }
        if (runsWanted > 0 && count > 0)
        {
            runs[0] = new TS_RUNINFO { uCount = (uint)count, type = TS_RT_PLAIN };
            *runsGiven = 1;
        }
        *next = start + count;
        return Ole32.NOERROR;
    }

    public int SetText(uint flags, int start, int end, char* text, uint count, TS_TEXTCHANGE* change)
    {
        if (change is null || (count > 0 && text is null)) return Ole32.E_INVALIDARG;
        if (!CanWrite) return TS_E_NOLOCK;
        if (!IsWritable) return TS_E_READONLY;
        if (!IsRange(start, end)) return TS_E_INVALIDPOS;
        *change = Edit(start, end, new string(text, 0, (int)count));
        return Ole32.NOERROR;
    }

    public int GetFormattedText(int start, int end, void** dataObject) => Ole32.E_NOTIMPL;

    public int GetEmbedded(int position, Guid* service, Guid* iid, void** embedded) => Ole32.E_NOTIMPL;

    public int QueryInsertEmbedded(Guid* service, void* format, int* insertable)
    {
        if (insertable is null) return Ole32.E_INVALIDARG;
        *insertable = 0;
        return Ole32.NOERROR;
    }

    public int InsertEmbedded(uint flags, int start, int end, void* dataObject, TS_TEXTCHANGE* change) => Ole32.E_NOTIMPL;

    public int InsertTextAtSelection(uint flags, char* text, uint count, int* start, int* end, TS_TEXTCHANGE* change)
    {
        if (count > 0 && text is null) return Ole32.E_INVALIDARG;
        if ((flags & TS_IAS_QUERYONLY) != 0)
        {
            if (!CanRead) return TS_E_NOLOCK;
            if (start is null || end is null) return Ole32.E_INVALIDARG;
            var selection = Selected;
            *start = selection.Start;
            *end = selection.End;
            return Ole32.NOERROR;
        }
        if (!CanWrite) return TS_E_NOLOCK;
        if (!IsWritable) return TS_E_READONLY;
        if (change is null || ((flags & TS_IAS_NOQUERY) == 0 && (start is null || end is null))) return Ole32.E_INVALIDARG;
        var at = Selected;
        var made = Edit(at.Start, at.End, new string(text, 0, (int)count));
        *change = made;
        if ((flags & TS_IAS_NOQUERY) == 0)
        {
            *start = made.acpStart;
            *end = made.acpNewEnd;
        }
        return Ole32.NOERROR;
    }

    public int InsertEmbeddedAtSelection(uint flags, void* dataObject, int* start, int* end, TS_TEXTCHANGE* change) => Ole32.E_NOTIMPL;

    // Of the attributes TSF asks of, the text has one: what it is (GUID_PROP_INPUTSCOPE), the whole text's. Asked for,
    // whether as the document's or at a position, it comes with the next retrieval; the others (fonts, reading
    // direction) are not supported, and none come.
    public int RequestSupportedAttrs(uint flags, uint filterCount, Guid* filter) => AskForAttributes(filterCount, filter);

    public int RequestAttrsAtPosition(int position, uint filterCount, Guid* filter, uint flags) => AskForAttributes(filterCount, filter);

    private int AskForAttributes(uint filterCount, Guid* filter)
    {
        if (filterCount > 0 && filter is null) return Ole32.E_INVALIDARG;
        for (var i = 0u; i < filterCount; i++)
        {
            if (filter[i] == GUID_PROP_INPUTSCOPE) _inputScopeAsked = true;
        }
        return Ole32.NOERROR;
    }

    public int RequestAttrsTransitioningAtPosition(int position, uint filterCount, Guid* filter, uint flags) => Ole32.NOERROR;

    public int FindNextAttrTransition(int start, int halt, uint filterCount, Guid* filter, uint flags, int* next, int* found, int* foundOffset)
    {
        if (next is null || found is null || foundOffset is null) return Ole32.E_INVALIDARG;
        *next = halt;
        *found = 0;
        *foundOffset = 0;
        return Ole32.NOERROR;
    }

    public int RetrieveRequestedAttrs(uint count, TS_ATTRVAL* values, uint* fetched)
    {
        if (fetched is null) return Ole32.E_INVALIDARG;
        *fetched = 0;
        if (!_inputScopeAsked || count == 0) return Ole32.NOERROR;
        if (values is null) return Ole32.E_INVALIDARG;
        _inputScopeAsked = false;
        // The caller owns the reference the VARIANT holds, and releases it (VariantClear).
        values[0] = new TS_ATTRVAL
        {
            idAttr = GUID_PROP_INPUTSCOPE,
            dwOverlapId = 0,
            varValue = new Variant { vt = Variant.VT_UNKNOWN, value = (nint)ComInterfaceMarshaller<ITfInputScope>.ConvertToUnmanaged(_inputScope) },
        };
        *fetched = 1;
        return Ole32.NOERROR;
    }

    public int GetEndACP(int* end)
    {
        if (end is null) return Ole32.E_INVALIDARG;
        if (!CanRead) return TS_E_NOLOCK;
        *end = _client?.Length ?? 0;
        return Ole32.NOERROR;
    }

    public int GetActiveView(uint* view)
    {
        if (view is null) return Ole32.E_INVALIDARG;
        *view = ViewCookie;
        return Ole32.NOERROR;
    }

    public int GetACPFromPoint(uint view, User32.POINT* screen, uint flags, int* offset)
    {
        if (screen is null || offset is null) return Ole32.E_INVALIDARG;
        if (!CanRead) return TS_E_NOLOCK;
        if (_client is not { } client) return TS_E_INVALIDPOINT;
        var point = *screen;
        if (User32.ScreenToClient(_view.Handle, &point) == 0) return Ole32.E_FAIL;
        var scale = _view.Scale;
        if (client.GetOffsetAt(new Point(point.X / scale, point.Y / scale)) is not { } at) return TS_E_INVALIDPOINT;
        *offset = at;
        return Ole32.NOERROR;
    }

    public int GetTextExt(uint view, int start, int end, User32.RECT* bounds, int* clipped)
    {
        if (bounds is null || clipped is null) return Ole32.E_INVALIDARG;
        if (!CanRead) return TS_E_NOLOCK;
        if (_client is not { } client || !IsRange(start, end)) return TS_E_INVALIDPOS;
        var rect = client.GetBounds(new TextRange(start, end));
        var visible = client.VisibleBounds;
        *bounds = ToScreen(rect);
        *clipped = rect.Intersect(visible) == rect ? 0 : 1;
        return Ole32.NOERROR;
    }

    public int GetScreenExt(uint view, User32.RECT* bounds)
    {
        if (bounds is null) return Ole32.E_INVALIDARG;
        *bounds = ToScreen(_client?.VisibleBounds ?? default);
        return Ole32.NOERROR;
    }

    public int GetWnd(uint view, nint* hwnd)
    {
        if (hwnd is null) return Ole32.E_INVALIDARG;
        *hwnd = _view.Handle;
        return Ole32.NOERROR;
    }

    /// <summary>A rectangle in the view's logical units on the screen, in pixels, as TSF places candidates by it.</summary>
    private User32.RECT ToScreen(Rect rect)
    {
        var scale = _view.Scale;
        var origin = new User32.POINT { X = 0, Y = 0 };
        _ = User32.ClientToScreen(_view.Handle, &origin);
        return new User32.RECT
        {
            Left = origin.X + (int)MathF.Floor(rect.X * scale),
            Top = origin.Y + (int)MathF.Floor(rect.Y * scale),
            Right = origin.X + (int)MathF.Ceiling(rect.Right * scale),
            Bottom = origin.Y + (int)MathF.Ceiling(rect.Bottom * scale),
        };
    }

    // ---- ITfContextOwnerCompositionSink -------------------------------------------------------------------------

    public int OnStartComposition(ITfCompositionView* composition, int* ok)
    {
        if (ok is null) return Ole32.E_INVALIDARG;
        if (!IsWritable || _options.Kind == TextInputKind.Password)
        {
            *ok = 0;
            return Ole32.NOERROR;
        }
        *ok = 1;
        _composing = true;
        // A composition over text already there (reconversion) takes that text back as composed.
        if (composition is not null && composition->Extent(out var start, out var length) && length > 0 && IsRange(start, start + length))
            MarkComposition(new TextRange(start, start + length));
        return Ole32.NOERROR;
    }

    public int OnUpdateComposition(ITfCompositionView* composition, ITfRange* newRange)
    {
        if (!_composing || _client is not { } client || newRange is null) return Ole32.NOERROR;
        if (!ITfRange.Extent(newRange, out var start, out var length) || !IsRange(start, start + length)) return Ole32.NOERROR;
        var range = new TextRange(start, start + length);
        if (client.Composition == range) return Ole32.NOERROR;
        if (length == 0)
        {
            // All of it committed: nothing is composed until the input method edits again.
            if (client.Composition is not null) Finish(client);
            return Ole32.NOERROR;
        }
        MarkComposition(range);
        return Ole32.NOERROR;
    }

    public int OnEndComposition(ITfCompositionView* composition)
    {
        if (!_composing && !_ending) return Ole32.NOERROR;
        _composing = false;
        if (!_ending && _client is { } client && client.Composition is not null) Finish(client);
        return Ole32.NOERROR;
    }

    // ---- ITfTextEditSink ----------------------------------------------------------------------------------------

    public int OnEndEdit(ITfContext* context, uint readCookie, void* record)
    {
        if (!_composing || context is null || _client is not { Composition: { } composition } client) return Ole32.NOERROR;
        if (_services.TargetClause(context, readCookie) is { } clause && Math.Max(clause.Start, composition.Start) < Math.Min(clause.End, composition.End))
        {
            var shown = new TextRange(Math.Max(clause.Start, composition.Start), Math.Min(clause.End, composition.End));
            _caret ??= client.Selection;
            if (client.Selection != shown) Select(client, shown);
        }
        else if (_caret is { } caret)
        {
            _caret = null;
            Select(client, caret);
        }
        return Ole32.NOERROR;
    }

    private void Finish(ITextInputClient client)
    {
        _caret = null;
        _applying = true;
        try
        {
            client.FinishComposition();
        }
        finally
        {
            _applying = false;
        }
    }
}
