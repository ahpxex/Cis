using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

/// <summary>
/// The text services framework (TSF) on the UI thread: its thread manager, activated for the platform as a client, a
/// document with no text, which the windows are given while nothing in them takes text, and a document with the
/// keyboard's input methods turned off, which they are given while a password has the focus.
/// </summary>
/// <remarks>
/// <para>
/// TSF is how input methods edit text on Windows: they read the editable through a text store (one per view,
/// <see cref="WinTextStore"/>), compose inside the text itself and place their candidates beside it. Each view's
/// document is associated with its window (<c>AssociateFocus</c>), so TSF gives it the keyboard as the window gets
/// it. A window whose focus takes no text is associated with the empty document, which turns the input methods off
/// there, as Chromium does: no composition window floats over an app that would drop what it commits. A password's
/// window is associated with the disabled document instead (also Chromium's way): a context over no text store whose
/// compartments say its keyboard is disabled and it is empty, so input methods stay out and plain keys type into the
/// password as characters. Turning the compartment on in the store's own context is not enough: Microsoft Pinyin went
/// on taking the keys there, and with the composition refused, dropped them.
/// </para>
/// <para>
/// Where TSF can't be started (<see cref="Start"/> answers null) the views type as before: the characters the system
/// makes of keys (<c>WM_CHAR</c>), with the input methods' own windows composing.
/// </para>
/// </remarks>
internal sealed unsafe class WinTextServices : IDisposable
{
    private ITfThreadMgr* _manager;
    private ITfDocumentMgr* _empty;
    private ITfDocumentMgr* _disabled;
    private ITfContext* _disabledContext;

    private WinTextServices(ITfThreadMgr* manager, uint clientId)
    {
        _manager = manager;
        ClientId = clientId;
    }

    /// <summary>The id TSF gave the platform as its client, which its contexts and compartments are made with.</summary>
    public uint ClientId { get; }

    public ITfThreadMgr* Manager => _manager;

    /// <summary>The document with no context, which a window is associated with while nothing in it takes text.</summary>
    public ITfDocumentMgr* Empty => _empty;

    /// <summary>The document whose context has the keyboard's input methods off, which a window is associated with while a password has its focus.</summary>
    public ITfDocumentMgr* Disabled => _disabled;

    /// <summary>The disabled document's context (for tests).</summary>
    internal ITfContext* DisabledContext => _disabledContext;

    /// <summary>Starts TSF on the calling thread (the UI thread, an apartment OLE initialized); null where it can't be.</summary>
    public static WinTextServices? Start()
    {
        var clsid = TextServices.CLSID_TF_ThreadMgr;
        var iid = ITfThreadMgr.IID;
        ITfThreadMgr* manager = null;
        if (Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, (void**)&manager) < 0 || manager is null) return null;
        uint clientId = 0;
        if (manager->Activate(&clientId) < 0)
        {
            Com.Release(ref manager);
            return null;
        }
        var services = new WinTextServices(manager, clientId);
        if (!services.MakeDocuments())
        {
            services.Dispose();
            return null;
        }
        return services;
    }

    /// <summary>Makes the empty document, and the disabled one with its context, its compartments set.</summary>
    private bool MakeDocuments()
    {
        ITfDocumentMgr* empty = null;
        ITfDocumentMgr* disabled = null;
        _ = _manager->CreateDocumentMgr(&empty);
        _empty = empty;
        _ = _manager->CreateDocumentMgr(&disabled);
        _disabled = disabled;
        if (empty is null || disabled is null) return false;
        uint cookie;
        ITfContext* context = null;
        if (disabled->CreateContext(ClientId, 0, null, &context, &cookie) < 0 || context is null) return false;
        _disabledContext = context;
        var keyboardDisabled = TextServices.GUID_COMPARTMENT_KEYBOARD_DISABLED;
        var emptyContext = TextServices.GUID_COMPARTMENT_EMPTYCONTEXT;
        if (!SetCompartment(context, &keyboardDisabled, 1) || !SetCompartment(context, &emptyContext, 1)) return false;
        return disabled->Push(context) >= 0;
    }

    /// <summary>Sets <paramref name="context"/>'s compartment <paramref name="id"/> to <paramref name="value"/>.</summary>
    private bool SetCompartment(ITfContext* context, Guid* id, int value)
    {
        var iid = ITfContext.IID_ITfCompartmentMgr;
        ITfCompartmentMgr* compartments = null;
        ITfCompartment* compartment = null;
        try
        {
            if (((IUnknown*)context)->QueryInterface(&iid, (void**)&compartments) < 0 || compartments->GetCompartment(id, &compartment) < 0) return false;
            var variant = TextServices.Variant.Int32(value);
            return compartment->SetValue(ClientId, &variant) >= 0;
        }
        finally
        {
            Com.Release(ref compartment);
            Com.Release(ref compartments);
        }
    }

    /// <summary>
    /// Makes <paramref name="document"/> (null for <see cref="Empty"/>) the one TSF gives the keyboard whenever
    /// <paramref name="window"/> has it, and gives it the keyboard now if the window has it.
    /// </summary>
    public void Associate(nint window, ITfDocumentMgr* document)
    {
        if (_manager is null) return;
        var chosen = document is null ? _empty : document;
        ITfDocumentMgr* previous = null;
        _ = _manager->AssociateFocus(window, chosen, &previous);
        Com.Release(ref previous);
        if (User32.GetFocus() == window) _ = _manager->SetFocus(chosen);
    }

    /// <summary>Lets go of <paramref name="window"/>: no document is associated with it any more.</summary>
    public void Dissociate(nint window)
    {
        if (_manager is null) return;
        ITfDocumentMgr* previous = null;
        _ = _manager->AssociateFocus(window, null, &previous);
        Com.Release(ref previous);
    }

    /// <summary>Stops TSF on the thread, once the views' documents are gone.</summary>
    public void Dispose()
    {
        if (_manager is null) return;
        if (_disabled is not null) _ = _disabled->Pop(TextServices.TF_POPF_ALL);
        Com.Release(ref _disabledContext);
        Com.Release(ref _disabled);
        Com.Release(ref _empty);
        _ = _manager->Deactivate();
        Com.Release(ref _manager);
    }
}
