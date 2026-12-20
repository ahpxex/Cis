namespace Cis.Platform.Linux;

/// <summary>The window's keys and typed text (the pointer's events come from the seat, <see cref="WaylandSeat"/>).</summary>
/// <remarks>
/// Keys are routed as the platform promises: a key goes to the handler, and if unused there to the text input client
/// as the editing command the PC key bindings make of it (or, without a client, to the handler as the Edit menu's
/// command). A key nothing used types the text the keymap gives it, through the locale's compose sequences; one held
/// with Control, Alt or the logo key types nothing (those are shortcuts, as GTK and Qt take them; AltGr, which
/// types the layout's third level, is not Alt).
/// </remarks>
internal sealed partial class LinuxView
{
    /// <summary>A key went down (or repeated) on the window, the keyboard's <paramref name="code"/>.</summary>
    internal void OnKeyDown(in KeyEvent e, XkbKeyboard keyboard, uint code)
    {
        if (_closed || _platform.Failed) return;
        if (_handler.OnKey(e) || _closed) return;
        if (PerformBinding(e))
        {
            // The client edited or moved as the platform asked, which it doesn't report: the input method hears of it here.
            NotifyTextInputChanged(TextInputChanges.Text | TextInputChanges.Selection);
            return;
        }
        if (_closed || (e.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0) return;
        if (keyboard.Type(code) is { } text && _textInput is { } client && !_textInputOptions.IsReadOnly)
        {
            client.CommitText(text);
            NotifyTextInputChanged(TextInputChanges.Text | TextInputChanges.Selection);
        }
    }

    /// <summary>A key went up on the window.</summary>
    internal void OnKeyUp(in KeyEvent e)
    {
        if (_closed || _platform.Failed) return;
        _ = _handler.OnKey(e);
    }

    /// <summary>
    /// A key the handler left: the text input client's editing command it is bound to, or without a client, the Edit
    /// menu's command, if the handler takes it.
    /// </summary>
    private bool PerformBinding(in KeyEvent e)
    {
        if (TextKeyBindings.Lookup(e, KeyBindingStyle.Pc) is not { } command) return false;
        if (_textInput is { } client) return client.OnCommand(command);
        return EditCommands.Of(command.Kind) is { } edit && _handler.OnEditCommand(edit, perform: false) && _handler.OnEditCommand(edit, perform: true);
    }
}
