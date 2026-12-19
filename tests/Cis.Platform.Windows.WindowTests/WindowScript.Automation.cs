using System.Numerics;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>Input automation sends (<see cref="IViewInput"/>), with the keyboard held while another window has Windows' focus.</summary>
internal sealed partial class WindowScript
{
    private async Task Automation(WinView input)
    {
        Step("automation input");
        // Another window of the app takes the keyboard, as one the user works in would.
        var second = new SecondWindow { Allow = true };
        var other = (WinView)_platform!.CreateView(new ViewOptions { Title = "Cis window tests (the keyboard's)", Size = new Size(200, 120) }, second);
        if (GetFocus() != other.Handle) _ = SetForegroundWindow(other.Handle);
        await Frames(1);
        var elsewhere = GetFocus() == other.Handle;
        if (elsewhere)
        {
            Check(input.Focus == InputFocus.None && _focusChanges is [.., false], $"the window lost the keyboard to the other: {input.Focus}, told {string.Join(", ", _focusChanges)}");
            _focusChanges.Clear();
            Check(input.TakeFocus() == InputFocus.Held && input.Focus == InputFocus.Held, $"automation holds the keyboard for the window: {input.Focus}");
            Check(_focusChanges is [true], $"and the handler hears it has focus: {string.Join(", ", _focusChanges)}");
            Check(GetFocus() == other.Handle, "while Windows' focus stays with the other window");
        }
        else
        {
            NotChecked("holding the keyboard while another window has it: the other window could not take Windows' focus");
            _ = input.TakeFocus();
        }

        AutomationKeys(input);
        AutomationMouse(input);

        if (elsewhere)
        {
            Step("automation's focus");
            _focusChanges.Clear();
            input.ReleaseFocus();
            Check(input.Focus == InputFocus.None && _focusChanges is [false], $"let go, the window has no keyboard: {input.Focus}, told {string.Join(", ", _focusChanges)}");
            Check(Throws<InvalidOperationException>(() => input.SendKey(KeyEventKind.Down, Key.A, KeyModifiers.None)), "and keys sent to it are refused");

            // Windows giving the keyboard to another window of the app ends the hold.
            _ = input.TakeFocus();
            _focusChanges.Clear();
            _ = SetFocus(0);
            _ = SetFocus(other.Handle);
            Check(input.Focus == InputFocus.None && _focusChanges is [false], $"Windows' focus going to another window ends the hold: {input.Focus}, told {string.Join(", ", _focusChanges)}");

            // Windows giving this window the keyboard turns the hold into its own focus: the handler hears nothing new.
            _ = input.TakeFocus();
            _focusChanges.Clear();
            _ = SetForegroundWindow(Hwnd);
            await Frames(1);
            if (GetFocus() == Hwnd)
            {
                Check(input.Focus == InputFocus.Platform && _focusChanges.Count == 0, $"Windows' focus replaces the hold: {input.Focus}, told {string.Join(", ", _focusChanges)}");
                Check(input.TakeFocus() == InputFocus.Platform, "taking the keyboard the window has is having it");
            }
            else
            {
                NotChecked("Windows' focus replacing a hold: the window could not be brought forward");
            }
        }

        _ = PostMessageW(other.Handle, WM_CLOSE, 0, 0);
        await Until(() => second.Closed);
        if (GetFocus() != Hwnd) _ = SetForegroundWindow(Hwnd);
        await Frames(1);
    }

    private void AutomationKeys(WinView input)
    {
        Step("automation's keys");
        var client = new TextRecorder();
        input.SetTextInput(client);
        _useKeys = false;
        _keys.Clear();
        var typed = input.SendKey(KeyEventKind.Down, Key.A, KeyModifiers.None);
        _ = input.SendKey(KeyEventKind.Up, Key.A, KeyModifiers.None);
        Check(_keys is [{ Kind: KeyEventKind.Down, Key: Key.A, Modifiers: KeyModifiers.None, IsRepeat: false }, { Kind: KeyEventKind.Up, Key: Key.A }],
            $"the key goes down and up: {string.Join(", ", _keys)}");
        Check(_keys is [var down, ..] && LayoutKeys.TypesCharacter(down.PhysicalKey), $"at the position the layout has it: {(_keys.Count > 0 ? _keys[0].PhysicalKey : Key.Unidentified)}");
        Check(typed, "a key nothing else used types, and is used");
        _ = input.SendKey(KeyEventKind.Down, Key.A, KeyModifiers.Shift);
        _ = input.SendKey(KeyEventKind.Down, Key.Space, KeyModifiers.None);
        Check(client.Committed.SequenceEqual(["a", "A", " "]), $"keys type what the layout makes of them with the modifiers held: {string.Join(" | ", client.Committed)}");
        client.Committed.Clear();

        Check(input.SendKey(KeyEventKind.Down, Key.A, KeyModifiers.Control) && client.Commands is [{ Kind: TextCommandKind.SelectAll }],
            $"Ctrl+A is the editing command it is bound to: {string.Join(", ", client.Commands)}");
        Check(!input.SendKey(KeyEventKind.Down, Key.A, KeyModifiers.Alt), "Alt and a letter, a mnemonic, is not used here");
        Check(!input.SendKey(KeyEventKind.Down, Key.F5, KeyModifiers.None), "a key that types nothing and is bound to nothing is not used");
        Check(client.Committed.Count == 0, $"and those type nothing: {string.Join(" | ", client.Committed)}");

        _keys.Clear();
        _ = input.SendKey(KeyEventKind.Down, Key.ShiftLeft, KeyModifiers.None);
        _ = input.SendKey(KeyEventKind.Up, Key.ShiftLeft, KeyModifiers.Shift);
        Check(_keys is [{ Kind: KeyEventKind.Down, Key: Key.ShiftLeft, Modifiers: KeyModifiers.Shift }, { Kind: KeyEventKind.Up, Key: Key.ShiftLeft, Modifiers: KeyModifiers.None }],
            $"a modifier key is held while down: {string.Join(", ", _keys)}");

        _useKeys = true;
        Check(input.SendKey(KeyEventKind.Down, Key.B, KeyModifiers.None) && client.Committed.Count == 0, $"a key the handler used types nothing: {string.Join(" | ", client.Committed)}");
        _useKeys = false;

        input.SendText("héllo 😀");
        Check(client.Committed.SequenceEqual(["héllo 😀"]), $"text is committed as an input method commits it: {string.Join(" | ", client.Committed)}");
        Check(Throws<ArgumentException>(() => input.SendKey(KeyEventKind.Down, Key.Fn, KeyModifiers.None)), "a key a PC keyboard hasn't is refused");
        Check(Throws<ArgumentException>(() => input.SendKey(KeyEventKind.Down, Key.CapsLock, KeyModifiers.None)), "and Caps Lock, which changes the keyboard's state");
        input.SetTextInput(null);
        Check(Throws<InvalidOperationException>(() => input.SendText("x")), "text without a text input is refused");
        _useKeys = true;
    }

    private void AutomationMouse(WinView input)
    {
        Step("automation's mouse");
        _pointers.Clear();
        input.SendMouse(PointerEventKind.Move, new Point(30, 40), PointerButtons.None, KeyModifiers.None, 0);
        input.SendMouse(PointerEventKind.Down, new Point(30, 40), PointerButtons.Primary, KeyModifiers.None, 1);
        Check(GetCapture() != Hwnd, "a press automation sends doesn't take the user's mouse");
        input.SendMouse(PointerEventKind.Move, new Point(36, 44), PointerButtons.None, KeyModifiers.None, 0);
        input.SendMouse(PointerEventKind.Up, new Point(36, 44), PointerButtons.Primary, KeyModifiers.None, 1);
        input.SendMouse(PointerEventKind.Down, new Point(36, 44), PointerButtons.Primary, KeyModifiers.None, 2);
        input.SendMouse(PointerEventKind.Up, new Point(36, 44), PointerButtons.Primary, KeyModifiers.None, 2);
        input.SendMouse(PointerEventKind.Down, new Point(36, 44), PointerButtons.Secondary, KeyModifiers.Shift, 1);
        input.SendMouse(PointerEventKind.Up, new Point(36, 44), PointerButtons.Secondary, KeyModifiers.Shift, 1);
        // An enter comes first if the window didn't have the pointer.
        var events = _pointers.Where(p => p.Kind != PointerEventKind.Enter).ToList();
        Check(Describe(events) == "Move@30,40 Down@30,40 Move@36,44 Up@36,44 Down@36,44 Up@36,44 Down@36,44 Up@36,44", $"pointer events: {Describe(_pointers)}");
        if (events.Count == 8)
        {
            Check(events[1] is { Type: PointerType.Mouse, Buttons: PointerButtons.Primary, ChangedButton: PointerButtons.Primary, ClickCount: 1 }, $"the press holds the primary button: {events[1]}");
            Check(events[2] is { Buttons: PointerButtons.Primary }, $"a move while it is held drags: {events[2]}");
            Check(events[4] is { ClickCount: 2 } && events[5] is { ClickCount: 2 }, $"the double click's second press is counted as sent: {events[4]}, {events[5]}");
            Check(events[6] is { ChangedButton: PointerButtons.Secondary, Modifiers: KeyModifiers.Shift, ClickCount: 1 }, $"a secondary press with Shift: {events[6]}");
        }

        Step("automation's wheel");
        _scrolls.Clear();
        input.SendScroll(new Point(50, 60), new Vector2(0, 12), ScrollUnit.Logical, KeyModifiers.Shift);
        Check(_scrolls is [{ Unit: ScrollUnit.Logical, Phase: GesturePhase.None, Modifiers: KeyModifiers.Shift }] && _scrolls[0].Position == new Point(50, 60) && _scrolls[0].Delta == new Vector2(0, 12),
            $"a scroll arrives as sent: {string.Join(", ", _scrolls)}");
    }

    private static bool Throws<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (T)
        {
            return true;
        }
    }
}
