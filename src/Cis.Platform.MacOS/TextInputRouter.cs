using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>What the <see cref="TextInputRouter"/> works with: the view, its handler and AppKit.</summary>
internal interface ITextInputHost
{
    /// <summary>The active client, read afresh at every step: a commit can move focus or close the window.</summary>
    ITextInputClient? Client { get; }

    TextInputOptions Options { get; }

    /// <summary>
    /// Runs the key through the input method and the key bindings (<c>-[NSTextInputContext handleEvent:]</c>, or
    /// <c>interpretKeyEvents:</c> without an input context), which call the router back; returns what AppKit said.
    /// </summary>
    bool Interpret(nint keyEvent);

    /// <summary>Gives the key to the handler (<see cref="IViewHandler.OnKey"/>); returns whether it used it.</summary>
    bool DeliverKey(nint keyEvent);

    /// <summary>Sends the key on up the responder chain, where AppKit plays the alert sound if nothing takes it.</summary>
    void PassOn(nint keyEvent);

    /// <summary>Tells the input method the changes the app asked to tell it while the router was busy.</summary>
    void FlushTextInputChanges();
}

/// <summary>
/// Routes a key while text input is active, keeping the platform's order: the input method sees the key first; what
/// it turns into text or a composition goes to the client and the key is done; a key it leaves goes to the handler,
/// and if unused there, to the client as the editing commands the key bindings gave it, and then on to the system.
/// </summary>
/// <remarks>
/// <para>
/// AppKit answers a key by calling back during <see cref="ITextInputHost.Interpret"/>: <c>insertText:</c>,
/// <c>setMarkedText:</c>, <c>doCommandBySelector:</c>. Text and compositions apply at once (the input method reads
/// them back right away); commands are only recorded, and carried out once the handler has had the key. A key can
/// give both (an input method commits its composition, then passes the arrow key on): then the commands run too.
/// Callbacks outside a key (the emoji picker, dictation) apply at once.
/// </para>
/// <para>
/// While the router is busy, what the app asks to tell the input method waits until it is done, so that the input
/// method isn't called back from inside its own call.
/// </para>
/// </remarks>
internal sealed class TextInputRouter(ITextInputHost host)
{
    private readonly List<TextInputCommand?> _commands = new();
    private int _depth;
    private bool _recording;
    // Whether the input method changed the text or the composition during the key being routed.
    private bool _composed;

    /// <summary>Whether the router is in the middle of something: changes to tell the input method wait.</summary>
    public bool IsBusy => _depth > 0;

    /// <summary>Routes a key down. <paramref name="delivered"/>: the handler already had it (as a key equivalent) and left it.</summary>
    public void KeyDown(nint keyEvent, bool delivered)
    {
        _commands.Clear();
        _composed = false;
        var composing = host.Client?.Composition is not null;
        bool handled;
        Enter();
        _recording = true;
        try
        {
            handled = host.Interpret(keyEvent);
        }
        finally
        {
            _recording = false;
            Exit();
        }
        // The input method took the key: it typed or composed, or it used the key in its composition (choosing a
        // candidate) without a word to the client. Without a composition, a key it says it handled but that gave
        // nothing is the app's: it may be a shortcut.
        if (_commands.Count == 0 && (_composed || (handled && (composing || host.Client?.Composition is not null)))) return;
        if (!delivered && host.DeliverKey(keyEvent)) return;
        var used = false;
        for (var i = 0; i < _commands.Count; i++)
        {
            if (_commands[i] is { } command) used |= Perform(command);
        }
        if (!used) host.PassOn(keyEvent);
    }

    /// <summary>Carries out an editing command in the client; returns whether it was used.</summary>
    public bool Perform(TextInputCommand command)
    {
        if (host.Client is not { } client) return false;
        Enter();
        try
        {
            return client.OnCommand(command);
        }
        finally
        {
            Exit();
        }
    }

    /// <summary><c>insertText:replacementRange:</c>: text typed, or a composition committed.</summary>
    public void InsertText(string text, NSRange replacement)
    {
        if (host.Client is not { } client || host.Options.IsReadOnly) return;
        // Key bindings insert what a key types when it means no command: a function key's private character, or a
        // control character. Those are keys, not text.
        if (IsKeyCharacters(text)) return;
        if (!host.Options.IsMultiline) text = TextInputOptions.ToSingleLine(text);
        Enter();
        try
        {
            client.CommitText(text, ToTextRange(replacement, client.Length));
            _composed = true;
        }
        finally
        {
            Exit();
        }
    }

    /// <summary><c>setMarkedText:selectedRange:replacementRange:</c>: the composition, and what it selects within itself.</summary>
    public void SetMarkedText(string text, NSRange selection, NSRange replacement)
    {
        if (host.Client is not { } client || host.Options.IsReadOnly) return;
        if (!host.Options.IsMultiline) text = TextInputOptions.ToSingleLine(text);
        var selected = ToTextRange(selection, text.Length) ?? TextRange.Caret(text.Length);
        Enter();
        try
        {
            client.SetComposition(text, selected, ToTextRange(replacement, client.Length));
            _composed = true;
        }
        finally
        {
            Exit();
        }
    }

    /// <summary><c>unmarkText</c>: the composition stays as it is.</summary>
    public void UnmarkText()
    {
        if (host.Client is not { } client || client.Composition is null) return;
        Enter();
        try
        {
            client.FinishComposition();
            _composed = true;
        }
        finally
        {
            Exit();
        }
    }

    /// <summary><c>doCommandBySelector:</c>: recorded during a key, carried out at once otherwise.</summary>
    public void DoCommand(string selector)
    {
        var command = TextInputSelectors.Command(selector);
        if (_recording)
        {
            _commands.Add(command);
            return;
        }
        if (command is { } c) Perform(c);
    }

    /// <summary>
    /// An <c>NSRange</c> of AppKit's as a range of a text of <paramref name="length"/>, kept within it; null for
    /// <c>NSNotFound</c>, which means "none" (the selection or composition then, for a replacement).
    /// </summary>
    public static TextRange? ToTextRange(NSRange range, int length)
    {
        if (range.IsNotFound) return null;
        var start = range.Location >= (nuint)length ? length : (int)range.Location;
        var end = range.Length >= (nuint)(length - start) ? length : start + (int)range.Length;
        return new TextRange(start, end);
    }

    public static NSRange ToNSRange(TextRange? range) => range is { } r ? new NSRange((nuint)r.Start, (nuint)r.Length) : NSRange.Empty;

    private static bool IsKeyCharacters(string text)
    {
        if (text.Length == 0) return false;
        foreach (var c in text)
        {
            if (!(char.IsControl(c) || c is >= '' and <= '')) return false;
        }
        return true;
    }

    private void Enter() => _depth++;

    private void Exit()
    {
        if (--_depth == 0) host.FlushTextInputChanges();
    }
}
