using System.Numerics;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>Input sent to the view by automation (<see cref="IViewInput"/>), taking the routes the system's own input takes.</summary>
/// <remarks>
/// <para>
/// The input goes into the same handling as the window's messages, not through the system's input queue
/// (<c>SendInput</c> would move the user's own pointer and type into whatever window has the keyboard). So it carries
/// its own modifiers and time instead of the thread's key state and the message's: a key goes to the handler, then
/// to the text input client as the editing command the PC key bindings make of it, and a key nothing used types the
/// characters the active layout gives it with those modifiers, as <c>TranslateMessage</c> would make of it (none
/// with Alt alone, which makes the window menu's mnemonics, or with the Windows key, whose combinations the shell
/// takes).
/// </para>
/// <para>
/// An app need not be in front to be driven: Windows doesn't let a background process take the foreground, and
/// automation shouldn't take the keyboard from what the user is doing anyway. So the keyboard is the view's by
/// <see cref="InputFocus.Held"/> focus when Windows hasn't given it. Presses don't capture the mouse (the user's
/// mouse is not the one pressing): the view keeps the buttons down until automation releases them.
/// </para>
/// <para>
/// What the handler throws while it takes this input takes the platform's failure path, as from the system's own
/// input: it never comes out of these calls. Once the app failed, input reaches nothing, as the system's doesn't.
/// </para>
/// <para>
/// Input at a web page goes to its engine by its own automation (<see cref="WinWebView.SendMouse"/>), but for shortcuts,
/// which are the handler's first as when the user presses them there.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinView : IViewInput
{
    // Whether the view holds the keyboard for automation without Windows' focus.
    private bool _heldFocus;
    // Whether automation's primary button went down on the title bar, which the system takes, until it goes up.
    private bool _automationPressOnTitleBar;

    public InputFocus Focus => _closed ? InputFocus.None : _keyboard ? InputFocus.Platform : _heldFocus ? InputFocus.Held : InputFocus.None;

    public InputFocus TakeFocus()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        ThrowIfDialogUp();
        if (_kind == WindowKind.Popup) throw new InvalidOperationException("A popup window never takes the keyboard: give it to its owner, which keys go to.");
        if (_keyboard) return InputFocus.Platform;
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
        if (kind != PointerEventKind.Move && button is not (PointerButtons.Primary or PointerButtons.Secondary))
            throw new ArgumentOutOfRangeException(nameof(button), button, "A mouse presses its primary or secondary button.");
        ObjectDisposedException.ThrowIf(_closed, this);
        ThrowIfDialogUp();
        ThrowIfPointerPasses();
        if (_platform.Failed) return;
        var time = WinClock.Now;
        AsCallback(() =>
        {
            // A drag the app started from automation's mouse has it, over whichever of the app's windows it is sent to.
            if (_platform.InAppDrag is { } drag)
            {
                FollowInAppDrag(drag, kind, position, button, modifiers);
                return;
            }
            if (TakesAsTitleBar(kind, position, button, clickCount)) return;
            _lastPointer = position;
            if (SendMouseToPage(kind, position, button, modifiers, Math.Max(clickCount, 1), time)) return;
            if (kind == PointerEventKind.Up)
            {
                _pointer.Released(button, position, PointerType.Mouse, modifiers, time, Math.Max(clickCount, 1));
                return;
            }
            if (!_pointer.IsHovering) _pointer.Entered(position, modifiers, time);
            // A press or move of the primary button may start a drag (StartDrag), one within the app.
            var dragFrom = kind == PointerEventKind.Down ? button == PointerButtons.Primary : (_pointer.Buttons & PointerButtons.Primary) != 0;
            if (dragFrom) BeginInAppDragFrom();
            var handled = false;
            try
            {
                if (kind == PointerEventKind.Move) _pointer.Moved(position, PointerType.Mouse, modifiers, 0, time);
                else _pointer.Pressed(button, position, PointerType.Mouse, modifiers, 0, time, Math.Max(clickCount, 1));
                handled = true;
            }
            finally
            {
                if (dragFrom) EndInAppDragFrom(time, handled);
            }
        });
    }

    /// <summary>
    /// Whether the system takes automation's mouse as it takes the user's on the title bar the handler says is there
    /// (<see cref="IViewHandler.HitTestWindow"/>): a press of the primary button there, and its release, aren't
    /// delivered, nor are moves between them, as the system would move the window then; a second click there maximizes
    /// or restores the window, as Windows does.
    /// </summary>
    private bool TakesAsTitleBar(PointerEventKind kind, Point position, PointerButtons button, int clickCount)
    {
        if (_automationPressOnTitleBar)
        {
            if (kind == PointerEventKind.Up && button == PointerButtons.Primary) _automationPressOnTitleBar = false;
            return kind != PointerEventKind.Down || button == PointerButtons.Primary;
        }
        if (kind != PointerEventKind.Down || button != PointerButtons.Primary || !AsksWhereItMoves) return false;
        var scale = Scale;
        var point = new POINT { X = (int)MathF.Round(position.X * scale), Y = (int)MathF.Round(position.Y * scale) };
        _ = ClientToScreen(Handle, &point);
        if (HitTestAt(point) != HTCAPTION) return false;
        _automationPressOnTitleBar = true;
        if (clickCount == 2 && OwnsCaption && (_abilities & (WindowAbilities.Maximize | WindowAbilities.Resize)) == (WindowAbilities.Maximize | WindowAbilities.Resize))
        {
            _ = SendMessageW(Handle, WM_SYSCOMMAND, IsZoomed(Handle) != 0 ? SC_RESTORE : SC_MAXIMIZE, 0);
        }
        return true;
    }

    // ---- scrolling -------------------------------------------------------------------------------------------

    public void SendScroll(Point position, Vector2 delta, ScrollUnit unit, KeyModifiers modifiers)
    {
        if (unit is not (ScrollUnit.Logical or ScrollUnit.Line)) throw new ArgumentOutOfRangeException(nameof(unit), unit, "A wheel scrolls by points or lines.");
        ObjectDisposedException.ThrowIf(_closed, this);
        ThrowIfDialogUp();
        ThrowIfPointerPasses();
        if (_platform.Failed) return;
        if (PageAt(position) is { } page)
        {
            // A notch of the wheel, three lines, is 100 points in a page.
            page.SendScroll(position, unit == ScrollUnit.Line ? delta * (100f / 3) : delta, modifiers);
            return;
        }
        var scroll = new ScrollEvent(position, delta, unit, GesturePhase.None, false, modifiers, WinClock.Now);
        AsCallback(() => _handler.OnScroll(scroll));
    }

    // ---- the keyboard ----------------------------------------------------------------------------------------

    public bool SendKey(KeyEventKind kind, Key key, KeyModifiers modifiers)
    {
        if (kind is not (KeyEventKind.Down or KeyEventKind.Up)) throw new ArgumentOutOfRangeException(nameof(kind), kind, "A key goes down or up.");
        ObjectDisposedException.ThrowIf(_closed, this);
        if (Focus == InputFocus.None) throw new InvalidOperationException("Keys go to the view that has the keyboard: take it with TakeFocus first.");
        if (key is Key.CapsLock or Key.NumLock or Key.ScrollLock)
            throw new ArgumentException($"{key} changes the keyboard's state; automation doesn't press it.", nameof(key));
        var layout = GetKeyboardLayout(0);
        if (!KeyCodes.Locate(key, layout, out var physical, out var scanCode, out var virtualKey))
            throw new ArgumentException($"The active keyboard layout has no key that means {key}.", nameof(key));
        if (_platform.Failed) return false;

        // A modifier key changes the modifiers held, as its own message finds them: down with it, up without.
        var modifier = ModifierOf(physical);
        if (modifier != KeyModifiers.None) modifiers = kind == KeyEventKind.Down ? modifiers | modifier : modifiers & ~modifier;
        var e = new KeyEvent(kind, key, physical, modifiers, false, WinClock.Now);
        var used = false;
        AsCallback(() =>
        {
            // Escape gives up a drag the app started from automation's mouse, as it gives up the system's.
            if (kind == KeyEventKind.Down && key == Key.Escape && _platform.InAppDrag is { } drag)
            {
                drag.Cancel();
                _platform.InAppDrag = null;
                used = true;
                return;
            }
            if (PageWithKeyboard is { } page)
            {
                used = true;
                if (IsShortcut(key, modifiers) && _handler.OnKey(e)) return;
                page.SendKey(kind, key, physical, modifiers, virtualKey, modifier == KeyModifiers.None ? CharactersOf(virtualKey, scanCode, modifiers, layout) : null);
                return;
            }
            if (kind == KeyEventKind.Up)
            {
                used = _handler.OnKey(e);
                return;
            }
            _highSurrogate = '\0';
            used = _handler.OnKey(e) || (!_closed && (PerformBinding(e) || ToggleFullScreenByKey(e)));
            if (used || _closed || modifier != KeyModifiers.None || _textInput is not { } client || _textInputOptions.IsReadOnly) return;
            if (CharactersOf(virtualKey, scanCode, modifiers, layout) is not { } text) return;
            client.CommitText(text);
            used = true;
        });
        return used;
    }

    private static KeyModifiers ModifierOf(Key physical) => physical switch
    {
        Key.ShiftLeft or Key.ShiftRight => KeyModifiers.Shift,
        Key.ControlLeft or Key.ControlRight => KeyModifiers.Control,
        Key.AltLeft or Key.AltRight => KeyModifiers.Alt,
        Key.MetaLeft or Key.MetaRight => KeyModifiers.Meta,
        _ => KeyModifiers.None,
    };

    /// <summary>
    /// The text the layout makes of the key with <paramref name="modifiers"/> held, as its character messages would have
    /// it, or null for none: never control characters (Enter, Tab, Ctrl plus a letter), nothing for a dead key alone, and
    /// nothing with Alt alone or the Windows key held. Ctrl and Alt together are AltGr's characters.
    /// </summary>
    private static string? CharactersOf(int virtualKey, int scanCode, KeyModifiers modifiers, nint layout)
    {
        var control = (modifiers & KeyModifiers.Control) != 0;
        var alt = (modifiers & KeyModifiers.Alt) != 0;
        if ((alt && !control) || (modifiers & KeyModifiers.Meta) != 0) return null;

        var state = stackalloc byte[256];
        new Span<byte>(state, 256).Clear();
        if ((modifiers & KeyModifiers.Shift) != 0) state[VK_SHIFT] = state[VK_LSHIFT] = 0x80;
        if (control) state[VK_CONTROL] = state[VK_LCONTROL] = 0x80;
        if (alt) state[VK_MENU] = state[VK_LMENU] = 0x80;
        var buffer = stackalloc char[8];
        // The flag leaves a dead key the user pressed pending: the user's next key still combines with it.
        var count = ToUnicodeEx((uint)virtualKey, (uint)(scanCode & 0xFF), state, buffer, 8, TOUNICODE_NO_STATE_CHANGE, layout);
        // Negative: a dead key, which types nothing until the next.
        if (count <= 0) return null;
        var text = new ReadOnlySpan<char>(buffer, Math.Min(count, 8));
        foreach (var c in text)
        {
            if (char.IsControl(c)) return null;
        }
        return text.ToString();
    }

    // ---- text ------------------------------------------------------------------------------------------------

    public void SendText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ObjectDisposedException.ThrowIf(_closed, this);
        if (Focus == InputFocus.None) throw new InvalidOperationException("Text goes to the view that has the keyboard: take it with TakeFocus first.");
        if (PageWithKeyboard is { } page)
        {
            if (!_platform.Failed) page.SendText(text);
            return;
        }
        if (_textInput is not { } client) throw new InvalidOperationException("No text input is active: focus an element that takes text first.");
        if (_platform.Failed || _textInputOptions.IsReadOnly) return;
        AsCallback(() => client.CommitText(text));
    }

    /// <summary>
    /// Runs handler code as the window procedure runs it: what it throws takes the platform's failure path (it is
    /// reported, and the message loop stops) instead of coming out to the automation that called.
    /// </summary>
    private static void AsCallback(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            WinPlatform.ReportFailure(ex);
        }
    }
}
