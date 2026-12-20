using Cis.Interop.Linux;

namespace Cis.Platform.Linux.WindowTests;

/// <summary>
/// An input method for the compositor's first seat (<c>zwp_input_method_v2</c>), on a Wayland connection of its own:
/// what the compositor gives text input to while one runs, standing in for the user's (fcitx5, IBus). It doesn't grab
/// the keyboard, so keys still go to the window; it reads what the window tells of its editable, as the compositor
/// hands it over at each <c>done</c>, and sends compositions, commits and deletions.
/// </summary>
internal sealed unsafe class FakeInputMethod : IDisposable, WlRegistry.IEvents, ZwpInputMethodV2.IEvents
{
    private nint _display;
    private nint _registry;
    private nint _seat;
    private nint _manager;
    private nint _inputMethod;
    private uint _dones;
    private bool _unavailable;
    // What the compositor sent since the last done.
    private bool? _pendingActive;
    private (string Text, uint Cursor, uint Anchor)? _pendingSurrounding;
    private ZwpTextInputV3.ChangeCause _pendingCause;
    private (ZwpTextInputV3.ContentHint, ZwpTextInputV3.ContentPurpose) _pendingType;

    private FakeInputMethod()
    {
    }

    /// <summary>Whether a text input is on, as of the last done.</summary>
    public bool IsActive { get; private set; }

    /// <summary>The text around the caret, as of the last done; null when none was sent since the text input came on.</summary>
    public string? Surrounding { get; private set; }

    /// <summary>The caret's and the anchor's UTF-8 offsets in <see cref="Surrounding"/>.</summary>
    public (uint Cursor, uint Anchor) Caret { get; private set; }

    /// <summary>Why the text last changed.</summary>
    public ZwpTextInputV3.ChangeCause Cause { get; private set; }

    /// <summary>What the text is.</summary>
    public (ZwpTextInputV3.ContentHint Hint, ZwpTextInputV3.ContentPurpose Purpose) ContentType { get; private set; }

    /// <summary>Connects and becomes the first seat's input method; null, saying why, where the compositor has no input methods or the seat already has one.</summary>
    public static FakeInputMethod? Create(out string? missing)
    {
        var method = new FakeInputMethod();
        method._display = WaylandClient.wl_display_connect(null);
        if (method._display == 0)
        {
            missing = "no Wayland compositor to connect to";
            return null;
        }
        method._registry = WlDisplay.GetRegistry(method._display);
        WlRegistry.Listen(method._registry, method);
        _ = WaylandClient.wl_display_roundtrip(method._display);
        missing = method._seat == 0 ? "no seat" : method._manager == 0 ? "no input methods (zwp_input_method_manager_v2)" : null;
        if (missing is not null)
        {
            method.Dispose();
            return null;
        }
        method._inputMethod = ZwpInputMethodManagerV2.GetInputMethod(method._manager, method._seat);
        ZwpInputMethodV2.Listen(method._inputMethod, method);
        _ = WaylandClient.wl_display_roundtrip(method._display);
        if (method._unavailable)
        {
            missing = "the seat already has an input method";
            method.Dispose();
            return null;
        }
        return method;
    }

    void WlRegistry.IEvents.Global(nint proxy, uint name, string? @interface, uint version)
    {
        switch (@interface)
        {
            case "wl_seat" when _seat == 0:
                _seat = WlRegistry.Bind(proxy, name, WlSeat.Interface, 1);
                break;
            case "zwp_input_method_manager_v2":
                _manager = WlRegistry.Bind(proxy, name, ZwpInputMethodManagerV2.Interface, 1);
                break;
        }
    }

    void ZwpInputMethodV2.IEvents.Activate(nint proxy)
    {
        // Activating resets the state the text input had.
        _pendingActive = true;
        _pendingSurrounding = null;
    }

    void ZwpInputMethodV2.IEvents.Deactivate(nint proxy) => _pendingActive = false;

    void ZwpInputMethodV2.IEvents.SurroundingText(nint proxy, string? text, uint cursor, uint anchor) =>
        _pendingSurrounding = (text ?? "", cursor, anchor);

    void ZwpInputMethodV2.IEvents.TextChangeCause(nint proxy, ZwpTextInputV3.ChangeCause cause) => _pendingCause = cause;

    void ZwpInputMethodV2.IEvents.ContentType(nint proxy, ZwpTextInputV3.ContentHint hint, ZwpTextInputV3.ContentPurpose purpose) =>
        _pendingType = (hint, purpose);

    void ZwpInputMethodV2.IEvents.Done(nint proxy)
    {
        _dones++;
        if (_pendingActive is { } active)
        {
            IsActive = active;
            if (active) Surrounding = null;
        }
        if (_pendingSurrounding is { } surrounding)
        {
            Surrounding = surrounding.Text;
            Caret = (surrounding.Cursor, surrounding.Anchor);
        }
        Cause = _pendingCause;
        ContentType = _pendingType;
        _pendingActive = null;
        _pendingSurrounding = null;
    }

    void ZwpInputMethodV2.IEvents.Unavailable(nint proxy) => _unavailable = true;

    /// <summary>Reads what the compositor sent meanwhile.</summary>
    public void Dispatch()
    {
        if (WaylandClient.wl_display_roundtrip(_display) < 0) throw new InvalidOperationException("The input method's connection broke.");
    }

    /// <summary>
    /// Sends a batch: text around the caret to delete (UTF-8 bytes before and after it), text to commit and a
    /// composition (null for none) with the caret's UTF-8 offsets in it; the window applies it all at once.
    /// </summary>
    public void Send(string? commit = null, string? preedit = null, int cursorBegin = 0, int cursorEnd = 0, uint deleteBefore = 0, uint deleteAfter = 0)
    {
        if (deleteBefore != 0 || deleteAfter != 0) ZwpInputMethodV2.DeleteSurroundingText(_inputMethod, deleteBefore, deleteAfter);
        if (commit is not null) ZwpInputMethodV2.CommitString(_inputMethod, commit);
        if (preedit is not null) ZwpInputMethodV2.SetPreeditString(_inputMethod, preedit, cursorBegin, cursorEnd);
        ZwpInputMethodV2.Commit(_inputMethod, _dones);
        if (WaylandClient.wl_display_flush(_display) < 0) throw new InvalidOperationException("The input method's connection broke.");
    }

    public void Dispose()
    {
        if (_display == 0) return;
        if (_inputMethod != 0) ZwpInputMethodV2.Destroy(_inputMethod);
        _ = WaylandClient.wl_display_flush(_display);
        WaylandClient.wl_display_disconnect(_display);
        _display = 0;
    }
}
