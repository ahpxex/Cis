using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// The view's text input: the view is the <c>NSTextInputClient</c> AppKit's input methods talk to, and passes what
/// they do on to the active <see cref="ITextInputClient"/>.
/// </summary>
/// <remarks>
/// <para>
/// The view offers an input context only while an editable that takes text is active, so that elsewhere keys go to
/// the key bindings alone and input methods don't start composing where nothing can be typed. A password keeps the
/// context with only Roman input sources allowed (no input method helps with a secret, dead keys still compose), and
/// guards the keyboard while the window has it.
/// </para>
/// <para>
/// Menu key equivalents (Command+C) come before <c>keyDown:</c>: the view gives them to the handler first, in
/// <c>performKeyEquivalent:</c>, and a key it leaves that no menu item takes reaches <c>keyDown:</c> without going to
/// the handler again.
/// </para>
/// </remarks>
internal sealed partial class MacView : ITextInputHost
{
    private TextInputRouter? _router;
    private TextInputChanges _pendingTextInputChanges;
    private bool _secureInput;
    // The key event the handler already had as a key equivalent, told apart from a later event at the same address
    // by its time and key.
    private nint _equivalentEvent;
    private double _equivalentTime;
    private nint _equivalentKeyCode;

    /// <summary>The editable text input goes to, while it is active.</summary>
    internal ITextInputClient? TextInput { get; private set; }

    internal TextInputOptions TextInputOptions { get; private set; }

    private TextInputRouter Router => _router ??= new TextInputRouter(this);

    /// <summary>Whether the view offers AppKit an input context (its <c>inputContext</c>): only to an editable that takes text.</summary>
    internal bool WantsInputContext => !_closed && TextInput is not null && !TextInputOptions.IsReadOnly;

    public void SetTextInput(ITextInputClient? client, TextInputOptions options = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        options = client is null ? default : options;
        if (ReferenceEquals(client, TextInput) && options == TextInputOptions) return;
        using var pool = AutoreleasePool.Push();
        // The input method drops what it was composing for the editable before.
        if (WantsInputContext && InputContext() is var previous && previous != 0) Msg.SendVoid(previous, Sel.Get("discardMarkedText"));
        TextInput = client;
        TextInputOptions = options;
        _pendingTextInputChanges = TextInputChanges.None;
        UpdateSecureInput();
        if (WantsInputContext && InputContext() is var context && context != 0)
        {
            var password = options.Kind == TextInputKind.Password;
            var roman = password
                ? Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObject:"),
                    Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSAllRomanInputSourcesLocaleIdentifier"))
                : 0;
            Msg.SendVoid(context, Sel.Get("setAllowedInputSourceLocales:"), roman);
        }
    }

    public void NotifyTextInputChanged(TextInputChanges changes)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (TextInput is null) throw new InvalidOperationException("Text input changes are only told while text input is active.");
        _pendingTextInputChanges |= changes;
        if (!Router.IsBusy) FlushTextInputChanges();
    }

    /// <summary>The window is closing: text input ends with it, and the keyboard is no longer guarded.</summary>
    private void EndTextInput()
    {
        TextInput = null;
        TextInputOptions = default;
        _pendingTextInputChanges = TextInputChanges.None;
        UpdateSecureInput();
    }

    /// <summary>Guards the keyboard exactly while a password is active in the window that AppKit gave the keyboard.</summary>
    private void UpdateSecureInput()
    {
        // Not over a hold (see InputFocus.Held): the guard is system-wide, and would cut off what the user types in
        // the app that really has the keyboard.
        var secure = !_closed && _keyWindow && TextInput is not null && TextInputOptions.Kind == TextInputKind.Password;
        if (secure == _secureInput) return;
        if (secure)
        {
            // Counted system-wide: only an enabling that took (noErr) is balanced later; one that didn't is tried again.
            _secureInput = Native.EnableSecureEventInput() == 0;
        }
        else
        {
            _ = Native.DisableSecureEventInput();
            _secureInput = false;
        }
    }

    /// <summary>The view's own input context (NSView makes one for a text input client), whatever it offers AppKit.</summary>
    private nint InputContext() => Msg.SendSuper(_view, CocoaClasses.View.SuperClass, Sel.Get("inputContext"));

    // ---- keys --------------------------------------------------------------------------------------------------

    /// <summary><c>keyDown:</c>.</summary>
    internal void OnKeyDown(nint e)
    {
        SentKeyReached(e);
        var delivered = TakeKeyEquivalent(e);
        if (TextInput is null || _closed)
        {
            if (delivered || !OnKey(e, KeyEventKind.Down)) PassOn(e);
            return;
        }
        using var pool = AutoreleasePool.Push();
        Router.KeyDown(e, delivered);
    }

    /// <summary><c>performKeyEquivalent:</c>: the handler has the key before the menus; returns whether it used it.</summary>
    internal bool OnKeyEquivalent(nint e)
    {
        if (_closed || Msg.Send(e, Sel.Get("type")) != NS.EventTypeKeyDown) return false;
        // AppKit may offer one event more than once: the handler has it once.
        if (IsKeyEquivalent(e)) return false;
        _equivalentEvent = e;
        _equivalentTime = Msg.SendDouble(e, Sel.Get("timestamp"));
        _equivalentKeyCode = Msg.Send(e, Sel.Get("keyCode"));
        SentKeyReached(e);
        return OnKey(e, KeyEventKind.Down);
    }

    private bool IsKeyEquivalent(nint e) =>
        _equivalentEvent != 0 && e == _equivalentEvent && Msg.SendDouble(e, Sel.Get("timestamp")) == _equivalentTime &&
        Msg.Send(e, Sel.Get("keyCode")) == _equivalentKeyCode;

    private bool TakeKeyEquivalent(nint e)
    {
        if (!IsKeyEquivalent(e)) return false;
        _equivalentEvent = 0;
        return true;
    }

    ITextInputClient? ITextInputHost.Client => _closed ? null : TextInput;

    TextInputOptions ITextInputHost.Options => TextInputOptions;

    bool ITextInputHost.Interpret(nint keyEvent)
    {
        if (WantsInputContext && InputContext() is var context && context != 0) return Msg.SendBool(context, Sel.Get("handleEvent:"), keyEvent);
        // Read-only: the key bindings alone, without an input method.
        Msg.SendVoid(_view, Sel.Get("interpretKeyEvents:"), Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObject:"), keyEvent));
        return false;
    }

    bool ITextInputHost.DeliverKey(nint keyEvent) => OnKey(keyEvent, KeyEventKind.Down);

    void ITextInputHost.PassOn(nint keyEvent) => PassOn(keyEvent);

    private void PassOn(nint e)
    {
        SentKeyPassedOn(e);
        Msg.SendSuperVoid(_view, CocoaClasses.View.SuperClass, Sel.Get("keyDown:"), e);
    }

    /// <summary>Tells the input method what the app changed: to drop its composition, and to read the text and its place again.</summary>
    public void FlushTextInputChanges()
    {
        var changes = _pendingTextInputChanges;
        _pendingTextInputChanges = TextInputChanges.None;
        if (changes == TextInputChanges.None || !WantsInputContext || InputContext() is not (var context and not 0)) return;
        using var pool = AutoreleasePool.Push();
        if ((changes & TextInputChanges.CompositionEnded) != 0) Msg.SendVoid(context, Sel.Get("discardMarkedText"));
        // Systems from macOS 15.4 also hear of a moved selection and of text that scrolled; older ones only read
        // coordinates again. On macOS 26.6, hearing of the selection makes AppKit ask the view where the selected text
        // is (unionRectInVisibleSelectedRange, whether or not the view answers it) and schedule its writing tools'
        // affordance there; hearing of a scroll does nothing yet.
        if ((changes & (TextInputChanges.Text | TextInputChanges.Selection)) != 0) SendIfImplemented(context, "textInputClientDidUpdateSelection");
        if ((changes & TextInputChanges.Geometry) != 0) SendIfImplemented(context, "textInputClientDidScroll");
        Msg.SendVoid(context, Sel.Get("invalidateCharacterCoordinates"));

        static void SendIfImplemented(nint context, string name)
        {
            var selector = Sel.Get(name);
            if (Msg.SendBool(context, Sel.Get("respondsToSelector:"), selector)) Msg.SendVoid(context, selector);
        }
    }

    // ---- NSTextInputClient -------------------------------------------------------------------------------------

    internal void InsertText(nint text, NSRange replacement)
    {
        if (_closed) return;
        Router.InsertText(NSString.ToManaged(text), replacement);
    }

    internal void SetMarkedText(nint text, NSRange selection, NSRange replacement)
    {
        if (_closed) return;
        Router.SetMarkedText(NSString.ToManaged(text), selection, replacement);
    }

    internal void UnmarkText()
    {
        if (!_closed) Router.UnmarkText();
    }

    internal void DoCommand(nint selector)
    {
        if (!_closed) Router.DoCommand(Sel.GetName(selector));
    }

    internal NSRange SelectedRange() => TextInputRouter.ToNSRange(_closed ? null : TextInput?.Selection);

    internal NSRange MarkedRange() => TextInputRouter.ToNSRange(_closed ? null : TextInput?.Composition);

    internal bool HasMarkedText() => !_closed && TextInput?.Composition is not null;

    /// <summary><c>attributedSubstringForProposedRange:actualRange:</c>: the text in a range (cut to the text), autoreleased.</summary>
    internal unsafe nint AttributedSubstring(NSRange proposed, NSRange* actual)
    {
        if (_closed || TextInput is not { } client || TextInputRouter.ToTextRange(proposed, client.Length) is not { } range)
        {
            if (actual != null) *actual = NSRange.Empty;
            return 0;
        }
        if (actual != null) *actual = TextInputRouter.ToNSRange(range);
        var attributed = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSAttributedString"), Sel.Get("alloc")), Sel.Get("initWithString:"),
            NSString.Create(client.GetText(range)));
        return ObjCRuntime.objc_autorelease(attributed);
    }

    /// <summary>
    /// <c>firstRectForCharacterRange:actualRange:</c>: where a range is drawn, on the screen (AppKit's, y up), for the
    /// input method's candidate window.
    /// </summary>
    internal unsafe CGRect FirstRect(NSRange proposed, NSRange* actual)
    {
        if (_closed || TextInput is not { } client)
        {
            if (actual != null) *actual = NSRange.Empty;
            return default;
        }
        var range = TextInputRouter.ToTextRange(proposed, client.Length) ?? client.Selection;
        if (actual != null) *actual = TextInputRouter.ToNSRange(range);
        return ToScreen(client.GetBounds(range));
    }

    /// <summary>
    /// <c>unionRectInVisibleSelectedRange</c>: where all of the selection is drawn (the caret when there is none), on
    /// the screen; it may reach past <see cref="DocumentVisibleRect"/>. Nothing without an editable.
    /// </summary>
    internal CGRect UnionRectInVisibleSelectedRange() =>
        _closed || TextInput is not { } client ? default : ToScreen(client.GetUnionBounds(client.Selection));

    /// <summary>
    /// <c>documentVisibleRect</c>: where the editable's text can show, on the screen and within the view's visible
    /// part. Without an editable, the view's visible part, which is what AppKit takes when a view doesn't answer.
    /// </summary>
    internal CGRect DocumentVisibleRect()
    {
        if (_closed) return default;
        var visible = Msg.SendRect(_view, Sel.Get("visibleRect"));
        var area = new Rect((float)visible.X, (float)visible.Y, (float)visible.Width, (float)visible.Height);
        return ToScreen(TextInput is { } client ? area.Intersect(client.VisibleBounds) : area);
    }

    /// <summary>A rectangle in the view (logical units, y down) on the screen (AppKit's, y up).</summary>
    private CGRect ToScreen(Rect bounds)
    {
        // The view is flipped: through the window's coordinates to the screen's.
        var inWindow = Msg.SendRect(_view, Sel.Get("convertRect:toView:"), new CGRect(bounds.X, bounds.Y, bounds.Width, bounds.Height), 0);
        return Msg.SendRect(_window, Sel.Get("convertRectToScreen:"), inWindow);
    }

    /// <summary><c>characterIndexForPoint:</c>: the offset at a point on the screen, or NSNotFound.</summary>
    internal nuint CharacterIndex(CGPoint screen)
    {
        if (_closed || TextInput is not { } client) return NSRange.NotFound;
        var inWindow = Msg.SendPoint(_window, Sel.Get("convertPointFromScreen:"), screen);
        var inView = Msg.SendPoint(_view, Sel.Get("convertPoint:fromView:"), inWindow, 0);
        return client.GetOffsetAt(new Point((float)inView.X, (float)inView.Y)) is { } offset ? (nuint)offset : NSRange.NotFound;
    }

    // ---- the Edit menu -------------------------------------------------------------------------------------------

    /// <summary>
    /// An Edit menu item chosen (Copy, Paste, Undo...): the editable's command while text input is active, else the
    /// handler's to do on what it shows (<see cref="IViewHandler.OnEditCommand"/>).
    /// </summary>
    internal void PerformEditAction(TextCommandKind kind)
    {
        if (_closed) return;
        if (TextInput is not null)
        {
            if (TextInputOptions.Allows(kind)) Router.Perform(new TextInputCommand(kind));
        }
        else if (EditCommands.Of(kind) is { } command)
        {
            _ = _handler.OnEditCommand(command, perform: true);
        }
    }

    /// <summary>
    /// Whether an Edit menu item is enabled: the editable allows the command while text input is active, else the
    /// handler takes it.
    /// </summary>
    internal bool CanPerformEditAction(TextCommandKind kind)
    {
        if (_closed) return false;
        if (TextInput is not null) return TextInputOptions.Allows(kind);
        return EditCommands.Of(kind) is { } command && _handler.OnEditCommand(command, perform: false);
    }
}
