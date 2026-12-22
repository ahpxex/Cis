using System.Numerics;

namespace Cis.Platform.Linux;

/// <summary>Input sent to the view by automation (<see cref="IViewInput"/>), taking the routes the seat's own input takes.</summary>
/// <remarks>
/// <para>
/// The input goes into the same handling as the seat's events, not through the compositor: a client can't make input
/// on Wayland, which keeps one app from driving another (tests drive the compositor's own virtual devices instead). So
/// it carries its own modifiers and time: a key goes to the handler, then to the text input client as the editing
/// command the PC key bindings make of it, and a key nothing used types what the keymap gives it with those modifiers
/// (nothing with Control, Alt or the logo key).
/// </para>
/// <para>
/// The keyboard is the view's by <see cref="InputFocus.Held"/> focus when the compositor hasn't given it: automation
/// doesn't take it from what the user is doing. Keys are found in the keymap of the seat's keyboard, or where no seat
/// has a keyboard, the default one.
/// </para>
/// <para>
/// A drag the app starts from automation's press or move of the primary button follows automation's mouse within the
/// app (<see cref="InAppDrag"/>), not the compositor's pointer; Escape gives it up.
/// </para>
/// <para>
/// What the handler throws while it takes this input takes the platform's failure path, as from the seat's own input:
/// it never comes out of these calls. Once the app failed, input reaches nothing.
/// </para>
/// </remarks>
internal sealed partial class LinuxView : IViewInput
{
    // Whether the view holds the keyboard for automation without the compositor's.
    private bool _heldFocus;
    // Which press in a row automation's last was, for its release.
    private int _automationClicks;

    public InputFocus Focus => _closed ? InputFocus.None : _keyboard ? InputFocus.Platform : _heldFocus ? InputFocus.Held : InputFocus.None;

    public InputFocus TakeFocus()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (Kind == WindowKind.Popup) throw new InvalidOperationException("A popup window never takes the keyboard: its owner keeps it.");
        if (_keyboard) return InputFocus.Platform;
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

    public void SendMouse(PointerEventKind kind, Point position, PointerButtons button, KeyModifiers modifiers, int clickCount)
    {
        if (kind is not (PointerEventKind.Move or PointerEventKind.Down or PointerEventKind.Up))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "A mouse moves, or a button goes down or up.");
        if (kind != PointerEventKind.Move && button is not (PointerButtons.Primary or PointerButtons.Secondary))
            throw new ArgumentOutOfRangeException(nameof(button), button, "A mouse presses its primary or secondary button.");
        ObjectDisposedException.ThrowIf(_closed, this);
        ThrowIfPointerPassesThrough();
        if (_platform.Failed) return;
        var time = LinuxClock.Now;
        AsCallback(() =>
        {
            // A drag the app started from automation's mouse has it, over whichever of the app's windows it is sent to.
            if (_platform.InAppDrag is { } drag)
            {
                FollowInAppDrag(drag, kind, position, button, modifiers);
                return;
            }
            if (kind == PointerEventKind.Up)
            {
                _pointer.Released(button, position, PointerType.Mouse, modifiers, time, Math.Max(clickCount, _automationClicks));
                return;
            }
            // A press or move of the primary button may start a drag (StartDrag), one within the app.
            var dragFrom = kind == PointerEventKind.Down ? button == PointerButtons.Primary : (_pointer.Buttons & PointerButtons.Primary) != 0;
            if (dragFrom) BeginInAppDragFrom();
            var handled = false;
            try
            {
                if (kind == PointerEventKind.Move)
                {
                    _pointer.Moved(position, PointerType.Mouse, modifiers, 0, time);
                }
                else
                {
                    _automationClicks = Math.Max(clickCount, 1);
                    _pointer.Pressed(button, position, PointerType.Mouse, modifiers, 0, time, _automationClicks);
                }
                handled = true;
            }
            finally
            {
                if (dragFrom) EndInAppDragFrom(time, handled);
            }
        });
    }

    public void SendScroll(Point position, Vector2 delta, ScrollUnit unit, KeyModifiers modifiers)
    {
        if (unit is not (ScrollUnit.Logical or ScrollUnit.Line)) throw new ArgumentOutOfRangeException(nameof(unit), unit, "A wheel scrolls by points or lines.");
        ObjectDisposedException.ThrowIf(_closed, this);
        ThrowIfPointerPassesThrough();
        if (_platform.Failed) return;
        var scroll = new ScrollEvent(position, delta, unit, GesturePhase.None, false, modifiers, LinuxClock.Now);
        AsCallback(() => _handler.OnScroll(scroll));
    }

    private void ThrowIfPointerPassesThrough()
    {
        if (_ignoresPointer) throw new InvalidOperationException("The pointer passes through this view (ViewOptions.IgnoresPointer): send it to what is under it.");
    }

    public bool SendKey(KeyEventKind kind, Key key, KeyModifiers modifiers)
    {
        if (kind is not (KeyEventKind.Down or KeyEventKind.Up)) throw new ArgumentOutOfRangeException(nameof(kind), kind, "A key goes down or up.");
        ObjectDisposedException.ThrowIf(_closed, this);
        if (Focus == InputFocus.None) throw new InvalidOperationException("Keys go to the view that has the keyboard: take it with TakeFocus first.");
        if (key is Key.CapsLock or Key.NumLock or Key.ScrollLock)
            throw new ArgumentException($"{key} changes the keyboard's state; automation doesn't press it.", nameof(key));
        if (_wayland.KeyboardFor(this) is not { } keyboard)
            throw new InvalidOperationException("No keymap to find keys in: the compositor sent none and libxkbcommon has no default.");
        if (!keyboard.Locate(key, out var physical, out var code))
            throw new ArgumentException($"The active keyboard layout has no key that means {key}.", nameof(key));
        if (_platform.Failed) return false;

        // A modifier key changes the modifiers held, as the keymap's state would: down with it, up without.
        var modifier = ModifierOf(physical);
        if (modifier != KeyModifiers.None) modifiers = kind == KeyEventKind.Down ? modifiers | modifier : modifiers & ~modifier;
        var e = new KeyEvent(kind, key, physical, modifiers, false, LinuxClock.Now);
        var used = false;
        AsCallback(() =>
        {
            // Escape gives up a drag the app started from automation's mouse, as it gives up the compositor's.
            if (kind == KeyEventKind.Down && key == Key.Escape && _platform.InAppDrag is { } drag)
            {
                drag.Cancel();
                _platform.InAppDrag = null;
                used = true;
                return;
            }
            if (kind == KeyEventKind.Up)
            {
                used = _handler.OnKey(e);
                return;
            }
            used = _handler.OnKey(e) || (!_closed && PerformBinding(e));
            if (used || _closed || modifier != KeyModifiers.None) return;
            if (keyboard.TypeWith(code, modifiers) is { } text && _textInput is { } client && !_textInputOptions.IsReadOnly)
            {
                client.CommitText(text);
                used = true;
            }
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

    public void SendText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ObjectDisposedException.ThrowIf(_closed, this);
        if (Focus == InputFocus.None) throw new InvalidOperationException("Text goes to the view that has the keyboard: take it with TakeFocus first.");
        if (_textInput is not { } client) throw new InvalidOperationException("No text input is active: focus an element that takes text first.");
        if (_platform.Failed || _textInputOptions.IsReadOnly) return;
        AsCallback(() => client.CommitText(text));
    }

    /// <summary>
    /// Runs handler code as the event loop runs it: what it throws takes the platform's failure path (it is reported,
    /// and the loop stops) instead of coming out to the automation that called.
    /// </summary>
    private static void AsCallback(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            LinuxPlatform.ReportFailure(ex);
        }
    }
}
