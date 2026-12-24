using System.Numerics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// Input sent to the view by automation, as AppKit events given to the window (<c>-[NSWindow sendEvent:]</c>), so they
/// meet its hit testing, key routing, input context and key bindings as the system's own do; and captures of the
/// frames its renderer drew.
/// </summary>
/// <remarks>
/// <para>
/// An app need not be active to be driven: macOS doesn't activate an app while the user works in another (or the
/// screen is locked), and automation shouldn't take the keyboard from the user anyway. So the events go to the window
/// whether or not it is key, and the keyboard is the view's by <see cref="InputFocus.Held"/> focus when AppKit hasn't
/// given it. Keys then take the route <c>-[NSApplication sendEvent:]</c> gives them in a key window: a Command or
/// Control key is first a key equivalent of the window's views, then of the main menu, and only then a
/// <c>keyDown:</c>. The main menu's own matching sends its actions to the key window's responders, of which a window
/// that isn't key has none, so the view finds the item and sends its action along its own window's responder chain,
/// as AppKit would if the window were key.
/// </para>
/// <para>
/// What the handler throws while it takes this input takes the platform's failure path, as from the system's own
/// input: it never comes out of these calls, so what does is the view refusing the input.
/// </para>
/// <para>
/// Two things go to the view directly instead of through the window. A move with no button down: AppKit sends the
/// window's moves to its tracking areas only while the app is active, so the move is given to the window with
/// <c>acceptsMouseMovedEvents</c> on for the moment, which hands it to the first responder (the view), and the view
/// takes it once whichever way it comes. A scroll: AppKit makes a wheel's event for the pointer on the screen, not for
/// a point in a window, so the event (made by CoreGraphics, which gives it AppKit's deltas, units and modifiers) goes
/// to the view with the position asked for; the view fills its window, so the window's hit testing would find it too.
/// </para>
/// </remarks>
internal sealed partial class MacView : IViewInput, IViewCapture
{
    // Whether AppKit made the window key, and whether the view holds the keyboard for automation without that.
    private bool _keyWindow;
    private bool _heldFocus;

    // The buttons automation holds down.
    private PointerButtons _sentButtons;

    // Whether a mouse event automation sent is being dispatched, which a drag starts from within the app.
    private bool _sendingMouse;

    internal bool IsSendingMouse => _sendingMouse;

    // The event automation is sending, while AppKit dispatches it, and what became of it there.
    private nint _sentEvent;
    private bool _sentReached;
    private bool _sentPassedOn;
    private bool _sentUsed;

    public InputFocus Focus => _closed ? InputFocus.None : _keyWindow ? InputFocus.Platform : _heldFocus ? InputFocus.Held : InputFocus.None;

    public InputFocus TakeFocus()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        ThrowIfPanelUp();
        if (_kind == WindowKind.Popup) throw new InvalidOperationException("A popup window never takes the keyboard: give it to its owner, which keys go to.");
        if (_keyWindow) return InputFocus.Platform;
        // The keyboard is one view's at a time.
        _platform.ReleaseHeldFocus(this);
        _heldFocus = true;
        AsCallback(UpdateFocus);
        return InputFocus.Held;
    }

    public void ReleaseFocus()
    {
        if (!_heldFocus) return;
        _heldFocus = false;
        AsCallback(UpdateFocus);
    }

    /// <summary>Tells the handler whether the view has the keyboard, from AppKit's key window or a hold.</summary>
    private void UpdateFocus()
    {
        // The keyboard is guarded exactly while the window really has it (see UpdateSecureInput), which can change
        // while the handler's focus doesn't: a hold that AppKit's focus replaces, or the other way round.
        UpdateSecureInput();
        var focused = !_closed && (_keyWindow || _heldFocus);
        if (focused == _focused) return;
        _focused = focused;
        _handler.OnFocusChanged(focused);
    }

    private void ThrowIfPanelUp()
    {
        if (IsDialogUp) throw new InvalidOperationException("A dialog of this window (a file dialog or an alert) is up: it has the keyboard and the mouse.");
    }

    /// <summary>The pointer passes through the window (<see cref="ViewOptions.IgnoresPointer"/>): the system gives it to what is under it.</summary>
    private void ThrowIfPointerPasses()
    {
        if (_ignoresPointer) throw new InvalidOperationException("The pointer passes through this view (ViewOptions.IgnoresPointer): send it to what is under it.");
    }

    // ---- the mouse -------------------------------------------------------------------------------------------

    public void SendMouse(PointerEventKind kind, Point position, PointerButtons button, KeyModifiers modifiers, int clickCount)
    {
        if (kind is not (PointerEventKind.Move or PointerEventKind.Down or PointerEventKind.Up))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "A mouse moves, or a button goes down or up.");
        var move = kind == PointerEventKind.Move;
        if (!move && button is not (PointerButtons.Primary or PointerButtons.Secondary))
            throw new ArgumentOutOfRangeException(nameof(button), button, "A mouse presses its primary or secondary button.");
        ObjectDisposedException.ThrowIf(_closed, this);
        ThrowIfPanelUp();
        ThrowIfPointerPasses();

        var buttons = kind switch
        {
            PointerEventKind.Down => _sentButtons | button,
            PointerEventKind.Up => _sentButtons & ~button,
            _ => _sentButtons,
        };
        var type = kind switch
        {
            PointerEventKind.Down => button == PointerButtons.Primary ? NS.EventTypeLeftMouseDown : NS.EventTypeRightMouseDown,
            PointerEventKind.Up => button == PointerButtons.Primary ? NS.EventTypeLeftMouseUp : NS.EventTypeRightMouseUp,
            _ => (buttons & PointerButtons.Primary) != 0 ? NS.EventTypeLeftMouseDragged
                : (buttons & PointerButtons.Secondary) != 0 ? NS.EventTypeRightMouseDragged
                : NS.EventTypeMouseMoved,
        };
        _sentButtons = buttons;

        // A drag the app started from automation's mouse has it, over whichever of the app's windows it is sent to.
        if (_platform.InAppDrag is { } drag)
        {
            AsCallback(() =>
            {
                if (kind == PointerEventKind.Move) drag.MoveTo(_handler, position, modifiers);
                else if (kind == PointerEventKind.Up && button == PointerButtons.Primary) drag.Release(_handler, position, modifiers);
                if (drag.IsEnded) _platform.InAppDrag = null;
            });
            return;
        }

        using var pool = AutoreleasePool.Push();
        var location = Msg.SendPoint(_view, Sel.Get("convertPoint:toView:"), new CGPoint(position.X, position.Y), 0);
        var windowNumber = Msg.Send(_window, Sel.Get("windowNumber"));
        var e = SyntheticEvents.Mouse(type, location, Flags(modifiers), windowNumber, move ? 0 : clickCount,
            buttons != PointerButtons.None ? 1 : 0);
        if (kind == PointerEventKind.Down && button == PointerButtons.Primary && (_overlaidTitleBar || _movesFromAnywhere) && clickCount != 2 &&
            _handler.HitTestWindow(position) == WindowRegion.TitleBar)
        {
            // The press moves the window: AppKit follows the drag until the button goes up, in a loop of its own that
            // this call wouldn't leave. The release goes first in the queue, so the drag ends where it began; the
            // release sent later finds the press over.
            var release = SyntheticEvents.Mouse(NS.EventTypeLeftMouseUp, location, Flags(modifiers), windowNumber, clickCount, 0);
            Msg.SendVoid(Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication")), Sel.Get("postEvent:atStart:"), release, true);
        }
        if (type != NS.EventTypeMouseMoved)
        {
            _sendingMouse = true;
            try
            {
                Msg.SendVoid(_window, Sel.Get("sendEvent:"), e);
            }
            finally
            {
                _sendingMouse = false;
            }
            return;
        }
        var accepted = Msg.SendBool(_window, Sel.Get("acceptsMouseMovedEvents"));
        _sentEvent = e;
        _sentReached = false;
        try
        {
            if (!accepted) Msg.SendVoid(_window, Sel.Get("setAcceptsMouseMovedEvents:"), true);
            Msg.SendVoid(_window, Sel.Get("sendEvent:"), e);
        }
        finally
        {
            if (!accepted) Msg.SendVoid(_window, Sel.Get("setAcceptsMouseMovedEvents:"), false);
            _sentEvent = 0;
        }
    }

    /// <summary>Whether a move should reach the pointer: an automation move once, however many ways AppKit delivers it.</summary>
    private bool TakeMove(nint e)
    {
        if (e != _sentEvent || e == 0) return true;
        if (_sentReached) return false;
        _sentReached = true;
        return true;
    }

    // ---- scrolling -------------------------------------------------------------------------------------------

    public void SendScroll(Point position, Vector2 delta, ScrollUnit unit, KeyModifiers modifiers)
    {
        if (unit is not (ScrollUnit.Logical or ScrollUnit.Line)) throw new ArgumentOutOfRangeException(nameof(unit), unit, "A wheel scrolls by points or lines.");
        ObjectDisposedException.ThrowIf(_closed, this);
        ThrowIfPanelUp();
        ThrowIfPointerPasses();
        using var pool = AutoreleasePool.Push();
        // AppKit's deltas move the content; the platform's move the viewport.
        var e = SyntheticEvents.ScrollWheel(unit == ScrollUnit.Line, -delta.X, -delta.Y, Flags(modifiers));
        var scroll = EventTranslation.Scroll(e, position);
        AsCallback(() => _handler.OnScroll(scroll));
    }

    // ---- the keyboard ----------------------------------------------------------------------------------------

    public bool SendKey(KeyEventKind kind, Key key, KeyModifiers modifiers)
    {
        if (kind is not (KeyEventKind.Down or KeyEventKind.Up)) throw new ArgumentOutOfRangeException(nameof(kind), kind, "A key goes down or up.");
        ObjectDisposedException.ThrowIf(_closed, this);
        if (Focus == InputFocus.None) throw new InvalidOperationException("Keys go to the view that has the keyboard: take it with TakeFocus first.");
        // Escape gives up a drag the app started from automation's mouse, as it gives up AppKit's.
        if (kind == KeyEventKind.Down && key == Key.Escape && _platform.InAppDrag is { } drag)
        {
            _platform.InAppDrag = null;
            AsCallback(drag.Cancel);
            return true;
        }
        using var pool = AutoreleasePool.Push();
        var windowNumber = Msg.Send(_window, Sel.Get("windowNumber"));
        var (modifier, deviceFlag) = KeyCodes.ModifierOf(key);
        if (modifier != KeyModifiers.None)
        {
            // A modifier key: its event says which modifiers are held after it.
            var held = kind == KeyEventKind.Down ? Flags(modifiers | modifier) | deviceFlag : Flags(modifiers & ~modifier);
            return Dispatch(SyntheticEvents.Key(NS.EventTypeFlagsChanged, (ushort)KeyCodes.CodeOf(key), held, "", "", windowNumber), held);
        }
        if (key is Key.CapsLock or Key.Fn) throw new ArgumentException($"{key} changes the keyboard's state; automation doesn't press it.", nameof(key));

        var type = kind == KeyEventKind.Down ? NS.EventTypeKeyDown : NS.EventTypeKeyUp;
        var flags = Flags(modifiers);
        nint e;
        if (KeyCodes.FixedCharacters(key, out var characters, out var keyFlags))
        {
            // Shift turns Tab into a back tab, which the key bindings know by its own character.
            if (key == Key.Tab && (modifiers & KeyModifiers.Shift) != 0) characters = "\u0019";
            flags |= keyFlags;
            e = SyntheticEvents.Key(type, (ushort)KeyCodes.CodeOf(key), flags, characters, characters, windowNumber);
        }
        else
        {
            if (key is >= Key.Numpad0 and <= Key.NumpadComma) flags |= NS.ModifierNumericPad;
            e = SyntheticEvents.KeyFromLayout(type, SyntheticEvents.CodeInLayout(key, windowNumber), flags, windowNumber);
        }
        return Dispatch(e, flags);
    }

    /// <summary>Gives a key event to the window as the application gives it to a key window, and says whether it was used.</summary>
    private bool Dispatch(nint e, nint flags)
    {
        _sentEvent = e;
        _sentReached = _sentPassedOn = _sentUsed = false;
        try
        {
            var type = Msg.Send(e, Sel.Get("type"));
            if (type == NS.EventTypeKeyDown && (flags & (NS.ModifierCommand | NS.ModifierControl)) != 0)
            {
                if (Msg.SendBool(_window, Sel.Get("performKeyEquivalent:"), e)) return true;
                if (!_closed && PerformMenuKeyEquivalent(e, flags)) return true;
                if (_closed) return false;
            }
            // A page takes its keys in processes of its own, and answers later whether it used one.
            var toPage = PageWithKeyboard is not null;
            Msg.SendVoid(_window, Sel.Get("sendEvent:"), e);
            if (toPage) return true;
            // A key down is used unless it went on up the responder chain, or never reached the view.
            return type == NS.EventTypeKeyDown ? _sentReached && !_sentPassedOn : _sentUsed;
        }
        finally
        {
            _sentEvent = 0;
        }
    }

    /// <summary>The view had the key being sent, in <c>keyDown:</c> or as a key equivalent.</summary>
    private void SentKeyReached(nint e)
    {
        if (e == _sentEvent && e != 0) _sentReached = true;
    }

    /// <summary>The view passed the key being sent up the responder chain: nothing used it.</summary>
    private void SentKeyPassedOn(nint e)
    {
        if (e == _sentEvent && e != 0) _sentPassedOn = true;
    }

    /// <summary>The handler had a key up or modifier key being sent, and used it or not.</summary>
    private void SentKeyHandled(nint e, bool used)
    {
        if (e == _sentEvent && e != 0) _sentUsed |= used;
    }

    /// <summary>
    /// Finds the main menu's item <paramref name="e"/> is the shortcut of and, if a responder of this window (or the
    /// application) takes its action and the item is enabled for it, sends the action there.
    /// </summary>
    private bool PerformMenuKeyEquivalent(nint e, nint flags)
    {
        var app = Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication"));
        var menu = Msg.Send(app, Sel.Get("mainMenu"));
        if (menu == 0) return false;
        var characters = NSString.ToManaged(Msg.Send(e, Sel.Get("charactersIgnoringModifiers"))).ToLowerInvariant();
        if (characters.Length == 0) return false;
        var item = FindKeyEquivalent(menu, characters, flags & (NS.ModifierShift | NS.ModifierControl | NS.ModifierOption | NS.ModifierCommand));
        if (item == 0) return false;
        var action = Msg.Send(item, Sel.Get("action"));
        if (action == 0) return false;
        var target = Msg.Send(item, Sel.Get("target"));
        if (target == 0) target = ResponderFor(app, action);
        // No responder takes it: AppKit's menu would have the item disabled and leave the key alone.
        if (target == 0) return false;
        if (Msg.SendBool(target, Sel.Get("respondsToSelector:"), Sel.Get("validateMenuItem:")) &&
            !Msg.SendBool(target, Sel.Get("validateMenuItem:"), item))
        {
            return false;
        }
        return Msg.SendBool(app, Sel.Get("sendAction:to:from:"), action, target, item);
    }

    /// <summary>The menu item, in <paramref name="menu"/> or its submenus, whose shortcut is these characters and modifiers.</summary>
    private static nint FindKeyEquivalent(nint menu, string characters, nint modifiers)
    {
        var count = Msg.Send(menu, Sel.Get("numberOfItems"));
        for (nint i = 0; i < count; i++)
        {
            var item = Msg.Send(menu, Sel.Get("itemAtIndex:"), i);
            if (Msg.SendBool(item, Sel.Get("isHidden"))) continue;
            var submenu = Msg.Send(item, Sel.Get("submenu"));
            if (submenu != 0)
            {
                var found = FindKeyEquivalent(submenu, characters, modifiers);
                if (found != 0) return found;
                continue;
            }
            var equivalent = NSString.ToManaged(Msg.Send(item, Sel.Get("keyEquivalent")));
            if (equivalent.Length == 0) continue;
            var mask = Msg.Send(item, Sel.Get("keyEquivalentModifierMask"));
            // An upper-case shortcut includes Shift (Command+Shift+Z for "Z").
            var lower = equivalent.ToLowerInvariant();
            if (lower != equivalent) mask |= NS.ModifierShift;
            if (lower == characters && mask == modifiers) return item;
        }
        return 0;
    }

    /// <summary>
    /// The first of this window's responders that takes <paramref name="action"/>, then its delegate, the application
    /// and its delegate: where AppKit sends a menu item's action without a target, starting from this window.
    /// </summary>
    private nint ResponderFor(nint app, nint action)
    {
        var responds = Sel.Get("respondsToSelector:");
        for (var responder = Msg.Send(_window, Sel.Get("firstResponder")); responder != 0; responder = Msg.Send(responder, Sel.Get("nextResponder")))
        {
            if (Msg.SendBool(responder, responds, action)) return responder;
        }
        foreach (var candidate in (ReadOnlySpan<nint>)[Msg.Send(_window, Sel.Get("delegate")), app, Msg.Send(app, Sel.Get("delegate"))])
        {
            if (candidate != 0 && Msg.SendBool(candidate, responds, action)) return candidate;
        }
        return 0;
    }

    // ---- text ------------------------------------------------------------------------------------------------

    public void SendText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ObjectDisposedException.ThrowIf(_closed, this);
        if (Focus == InputFocus.None) throw new InvalidOperationException("Text goes to the view that has the keyboard: take it with TakeFocus first.");
        if (TextInput is null) throw new InvalidOperationException("No text input is active: focus an element that takes text first.");
        using var pool = AutoreleasePool.Push();
        // What an input method calls to commit text, replacing the selection.
        Msg.SendVoid(_view, Sel.Get("insertText:replacementRange:"), NSString.Create(text), NSRange.Empty);
    }

    /// <summary>AppKit's modifier flags for <paramref name="modifiers"/>, with the left key's device flag of each, as a real keyboard sets them.</summary>
    private static nint Flags(KeyModifiers modifiers)
    {
        nint flags = 0;
        if ((modifiers & KeyModifiers.Shift) != 0) flags |= NS.ModifierShift | NS.DeviceLeftShift;
        if ((modifiers & KeyModifiers.Control) != 0) flags |= NS.ModifierControl | NS.DeviceLeftControl;
        if ((modifiers & KeyModifiers.Alt) != 0) flags |= NS.ModifierOption | NS.DeviceLeftOption;
        if ((modifiers & KeyModifiers.Meta) != 0) flags |= NS.ModifierCommand | NS.DeviceLeftCommand;
        return flags;
    }

    // ---- capture ---------------------------------------------------------------------------------------------

    public void DrawFrame()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        // Drawn even while hidden: the renderer draws into its own image, which captures read, and shows it when it
        // can. Both scenes are free once the render thread is idle.
        _loop.WaitIdle();
        AsCallback(() => ProduceFrame(TimeSpan.FromSeconds(CoreAnimation.CACurrentMediaTime()) + _refreshInterval, synchronous: false));
        UpdateDisplayLink();
    }

    public Task<CapturedFrame> CaptureAsync()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_frameRequested || Interlocked.Read(ref _produced) == 0)
        {
            DrawFrame();
            if (_closed) throw new InvalidOperationException("The window closed while drawing the frame to capture.");
        }
        return _loop.CaptureAsync();
    }

    /// <summary>
    /// Runs handler code as AppKit's callbacks run it: what it throws takes the platform's failure path (it is
    /// reported, and the event loop stops) instead of coming out to the automation that called.
    /// </summary>
    private static void AsCallback(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}
