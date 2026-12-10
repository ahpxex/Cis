using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>
    /// Input sent through <see cref="IViewInput"/>, as automation sends it, and captures through
    /// <see cref="IViewCapture"/>: everything reaches the handler and the editable as the system's own events do, in a
    /// window that has the keyboard or one that only holds it (the usual case when the tests start from a terminal).
    /// </summary>
    private async Task Automation(MacView view)
    {
        var input = view;
        var height = view.Metrics.Size.Height;

        Step("automation: focus");
        var key = Msg.SendBool(view.Window, Sel.Get("isKeyWindow"));
        _focusChanges.Clear();
        var focus = input.TakeFocus();
        Check(focus == (key ? InputFocus.Platform : InputFocus.Held) && input.Focus == focus,
            $"taking the keyboard gives the window's focus when it is key, else holds it: {focus} (key window: {key})");
        Check(key ? _focusChanges.Count == 0 : _focusChanges is [true], $"a hold tells the handler it has focus, once: {string.Join(", ", _focusChanges)}");
        Check(input.TakeFocus() == focus && _focusChanges.Count == (key ? 0 : 1), "taking it again changes nothing");

        Step("automation: mouse");
        // The press of the mouse step is still down.
        Send(MouseEvent(LeftMouseUp, 120, height - 60));
        _pointers.Clear();
        input.SendMouse(PointerEventKind.Move, new Point(40, 50), PointerButtons.None, KeyModifiers.None, 0);
        input.SendMouse(PointerEventKind.Down, new Point(40, 50), PointerButtons.Primary, KeyModifiers.Shift, 1);
        input.SendMouse(PointerEventKind.Move, new Point(60, 70), PointerButtons.None, KeyModifiers.Shift, 0);
        input.SendMouse(PointerEventKind.Up, new Point(60, 70), PointerButtons.Primary, KeyModifiers.Shift, 1);
        input.SendMouse(PointerEventKind.Down, new Point(60, 70), PointerButtons.Primary, KeyModifiers.None, 2);
        input.SendMouse(PointerEventKind.Up, new Point(60, 70), PointerButtons.Primary, KeyModifiers.None, 2);
        input.SendMouse(PointerEventKind.Down, new Point(80, 90), PointerButtons.Secondary, KeyModifiers.None, 1);
        input.SendMouse(PointerEventKind.Up, new Point(80, 90), PointerButtons.Secondary, KeyModifiers.None, 1);
        var sent = _pointers.Where(p => p.Kind is not (PointerEventKind.Enter or PointerEventKind.Leave)).ToList();
        // Nothing is made up between them: the right click is pressed where it was sent, with no move to it first.
        Check(Describe(sent) == "Move@40,50 Down@40,50 Move@60,70 Up@60,70 Down@60,70 Up@60,70 Down@80,90 Up@80,90",
            $"moves, a drag, a double click and a right click arrive once each, where they were sent: {Describe(sent)}");
        if (sent.Count == 8)
        {
            Check(sent[1] is { Buttons: PointerButtons.Primary, ChangedButton: PointerButtons.Primary, Modifiers: KeyModifiers.Shift, ClickCount: 1 },
                $"the press holds the primary button, with Shift: {sent[1]}");
            Check(sent[2] is { Buttons: PointerButtons.Primary }, $"the move between drags: {sent[2]}");
            Check(sent[4] is { ClickCount: 2 }, $"the second press is a double click's: {sent[4]}");
            Check(sent[6] is { ChangedButton: PointerButtons.Secondary, Buttons: PointerButtons.Secondary }, $"the right button: {sent[6]}");
        }

        Step("automation: scroll");
        _scrolls.Clear();
        input.SendScroll(new Point(100, 80), new System.Numerics.Vector2(0, 3), ScrollUnit.Line, KeyModifiers.None);
        input.SendScroll(new Point(100, 80), new System.Numerics.Vector2(0, 1.5f), ScrollUnit.Line, KeyModifiers.None);
        input.SendScroll(new Point(100, 80), new System.Numerics.Vector2(-4, 25), ScrollUnit.Logical, KeyModifiers.Alt);
        Check(_scrolls.Count == 3 && _scrolls.All(e => e.Position == new Point(100, 80) && e.Phase == GesturePhase.None && !e.IsMomentum),
            $"three scrolls at the point sent, with no gesture: {string.Join(", ", _scrolls)}");
        if (_scrolls.Count == 3)
        {
            Check(_scrolls[0] is { Unit: ScrollUnit.Line, Delta.Y: 3, Delta.X: 0 } && _scrolls[1] is { Unit: ScrollUnit.Line, Delta.Y: 1.5f },
                $"lines, fractions included: {_scrolls[0]}, {_scrolls[1]}");
            Check(_scrolls[2] is { Unit: ScrollUnit.Logical, Delta.X: -4, Delta.Y: 25, Modifiers: KeyModifiers.Alt }, $"points, both ways, with Option: {_scrolls[2]}");
        }

        Step("automation: keys");
        var editable = new Editable();
        view.SetTextInput(editable);
        _useKeys = false;
        _keys.Clear();
        var used = input.SendKey(KeyEventKind.Down, Key.A, KeyModifiers.None);
        input.SendKey(KeyEventKind.Up, Key.A, KeyModifiers.None);
        // What the key types is the input source's: a letter on a Latin layout, the start of a composition with an
        // input method. Text the input context typed or composed ends the key (see TextInputRouter), so the handler
        // has only the release.
        Check(_keys is [{ Kind: KeyEventKind.Up, Key: Key.A }],
            $"the handler had A going up, the input context having typed with its press: {string.Join(", ", _keys)}");
        Check(used && editable.Text.ToString().Contains('a', StringComparison.OrdinalIgnoreCase),
            $"the input context took the key and the editable has its letter: used {used}, '{editable.Text}' (composing: {editable.Composition is not null})");
        if (editable.Composition is not null) using (AutoreleasePool.Push()) Msg.SendVoid(view.ContentView, Sel.Get("unmarkText"));

        editable.Commands.Clear();
        used = input.SendKey(KeyEventKind.Down, Key.ArrowLeft, KeyModifiers.Shift);
        Check(used && editable.Commands is [{ Kind: TextCommandKind.MoveLeft, Extend: true }],
            $"Shift+Left is the editable's command: used {used}, {string.Join(", ", editable.Commands)}");
        editable.Commands.Clear();
        _keys.Clear();
        used = input.SendKey(KeyEventKind.Down, Key.A, KeyModifiers.Meta);
        Check(used && editable.Commands is [{ Kind: TextCommandKind.SelectAll }] && _keys.Count(k => k.Kind == KeyEventKind.Down) == 1,
            $"Command+A is the Edit menu's Select All, after the handler had it once: used {used}, {string.Join(", ", editable.Commands)}; keys {string.Join(", ", _keys)}");
        editable.Commands.Clear();
        used = input.SendKey(KeyEventKind.Down, Key.F16, KeyModifiers.None);
        Check(!used && editable.Commands.Count == 0, $"a key nothing is bound to is not used: used {used}, {string.Join(", ", editable.Commands)}");

        input.SendText("héllo");
        Check(editable.Text.ToString().EndsWith("héllo", StringComparison.Ordinal), $"committed text arrives: '{editable.Text}'");

        view.SetTextInput(null);
        Check(!input.SendKey(KeyEventKind.Down, Key.F16, KeyModifiers.None), "without an editable, a key the handler leaves is not used");
        _useKeys = true;
        Check(input.SendKey(KeyEventKind.Down, Key.F16, KeyModifiers.None), "a key the handler uses is used");
        Check(input.SendKey(KeyEventKind.Up, Key.F16, KeyModifiers.None), "and its release too");
        _keys.Clear();
        input.SendKey(KeyEventKind.Down, Key.ShiftLeft, KeyModifiers.None);
        input.SendKey(KeyEventKind.Up, Key.ShiftLeft, KeyModifiers.Shift);
        Check(_keys is [{ Kind: KeyEventKind.Down, Key: Key.ShiftLeft, Modifiers: KeyModifiers.Shift }, { Kind: KeyEventKind.Up, Key: Key.ShiftLeft, Modifiers: KeyModifiers.None }],
            $"a modifier key goes down and up: {string.Join(", ", _keys)}");

        Step("automation: capture");
        await Frames(1);
        var frame = await view.CaptureAsync();
        var scale = view.Metrics.Scale;
        var size = view.Metrics.Size;
        Check(frame.PixelWidth == (int)MathF.Round(size.Width * scale) && frame.PixelHeight == (int)MathF.Round(size.Height * scale) && frame.Scale == scale,
            $"the capture is the window's size in device pixels: {frame.PixelWidth}×{frame.PixelHeight} at {frame.Scale}");
        Check(Pixel(frame, 20, 20) is (255, 255, 255), $"the white bar is white: {Pixel(frame, 20, 20)}");
        Check(Pixel(frame, 5, 60) is (_, 120, 200), $"the background is the frame's color: {Pixel(frame, 5, 60)}");

        // Hidden, the window draws no frames for the display, but one for a capture.
        PostWorkspaceNotification("NSWorkspaceScreensDidSleepNotification");
        var frames = _frames;
        view.RequestFrame();
        frame = await view.CaptureAsync();
        Check(_frames == frames + 1 && Pixel(frame, 5, 60).R == (byte)(_frames * 8),
            $"a hidden window drew a frame to capture, and the capture is it: {_frames - frames} frames, red {Pixel(frame, 5, 60).R} for frame {_frames}");
        PostWorkspaceNotification("NSWorkspaceScreensDidWakeNotification");
        await Frames(1);

        Step("automation: release");
        _focusChanges.Clear();
        input.ReleaseFocus();
        Check(key ? input.Focus == InputFocus.Platform && _focusChanges.Count == 0 : input.Focus == InputFocus.None && _focusChanges is [false],
            $"releasing ends only a hold: {input.Focus}, heard {string.Join(", ", _focusChanges)}");
        if (!key)
        {
            try
            {
                input.SendKey(KeyEventKind.Down, Key.A, KeyModifiers.None);
                Fail("a key went to a view without the keyboard");
            }
            catch (InvalidOperationException)
            {
            }
        }
        else
        {
            NotChecked("a held keyboard: the window was key, so the platform's focus was used");
        }
    }

    /// <summary>The red, green and blue of the device pixel at logical (<paramref name="x"/>, <paramref name="y"/>).</summary>
    private static (byte R, byte G, byte B) Pixel(CapturedFrame frame, float x, float y)
    {
        var offset = (((int)(y * frame.Scale) * frame.PixelWidth) + (int)(x * frame.Scale)) * 4;
        return (frame.Pixels[offset + 2], frame.Pixels[offset + 1], frame.Pixels[offset]);
    }
}
