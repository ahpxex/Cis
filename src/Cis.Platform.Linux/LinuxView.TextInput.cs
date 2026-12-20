using System.Text;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>The editable with focus, as the seat's input method sees it (<see cref="WaylandTextInput"/>).</summary>
/// <remarks>
/// <para>
/// The text input is on while the compositor has put it on the window and an editable that may use an input method
/// has focus: not a read-only one (text input gives it no text) and not a password, which as on the other platforms
/// is typed with the keymap alone, so no input method reads, learns or suggests it. Another editable taking focus turns
/// it off and on again, which resets the input method, as GTK does.
/// </para>
/// <para>
/// The input method reads the text around the caret (at most <see cref="SurroundingLimit"/> bytes of UTF-8, the
/// whole selection among them where it fits), excluding the composition, which the protocol keeps apart; what the
/// text is (<see cref="TextInputKind"/> as a purpose and hints); and where the caret is drawn, to put its candidates
/// beside it. The app's own changes are told once its current work is done (several in a row are told together), as
/// changes of cause <c>other</c>; an app ending a composition itself is told that way too, which is how GTK resets
/// an input method's composition.
/// </para>
/// <para>
/// A batch from the input method is applied in the protocol's order: the composition goes, text around the caret is
/// deleted, the committed text goes in, and the new composition takes the caret's place. A composition simply
/// replaced, or committed, is replaced in one change, so the editable sees no step in between. A single-line editable
/// gets no line breaks (<see cref="TextInputOptions.ToSingleLine"/>).
/// </para>
/// </remarks>
internal sealed partial class LinuxView
{
    /// <summary>The most text around the caret the input method is sent, in UTF-8 bytes: the protocol allows under 4000.</summary>
    internal const int SurroundingLimit = 3800;

    private ITextInputClient? _textInput;
    private TextInputOptions _textInputOptions;
    private WaylandTextInput? _inputMethod;
    private bool _applyingInputMethod;
    // The app's changes not yet told to the input method, and whether telling them is posted.
    private TextInputChanges _inputMethodChanges;
    private bool _inputMethodFlushPosted;
    private Action? _flushInputMethod;
    // Whether a batch was applied that the input method's state doesn't have yet, as it hadn't caught up with the app.
    private bool _inputMethodBehind;

    public void SetTextInput(ITextInputClient? client, TextInputOptions options = default)
    {
        var same = ReferenceEquals(client, _textInput) && options == _textInputOptions;
        _textInput = client;
        _textInputOptions = options;
        if (!same) RestartInputMethod();
    }

    public void NotifyTextInputChanged(TextInputChanges changes)
    {
        if (changes == TextInputChanges.None || _applyingInputMethod || _inputMethod is not { IsEnabled: true }) return;
        _inputMethodChanges |= changes;
        if (_inputMethodFlushPosted) return;
        _inputMethodFlushPosted = true;
        _platform.Dispatcher.Post(_flushInputMethod ??= FlushInputMethod);
    }

    /// <summary>Whether the editable with focus may use an input method.</summary>
    private bool UsesInputMethod =>
        !_closed && _textInput is not null && !_textInputOptions.IsReadOnly && _textInputOptions.Kind != TextInputKind.Password;

    /// <summary>The seat's text input came onto the window.</summary>
    internal void OnInputMethodEntered(WaylandTextInput inputMethod)
    {
        _inputMethod = inputMethod;
        _inputMethodChanges = TextInputChanges.None;
        _inputMethodBehind = false;
        if (UsesInputMethod) TurnOnInputMethod(inputMethod);
    }

    /// <summary>
    /// The seat's text input left the window: what it was composing goes, as the protocol asks (the input method
    /// starts afresh wherever it goes next).
    /// </summary>
    internal void OnInputMethodLeft(WaylandTextInput inputMethod)
    {
        if (_inputMethod != inputMethod) return;
        _inputMethod = null;
        _inputMethodChanges = TextInputChanges.None;
        if (_closed || _platform.Failed || _textInput is not { } client || _textInputOptions.IsReadOnly || client.Composition is null) return;
        Apply(() => client.SetComposition("", TextRange.Caret(0)));
    }

    /// <summary>The input method ended a batch: it is applied, and when the input method has caught up with the app, the state it left is sent.</summary>
    internal void OnInputMethodDone(WaylandTextInput inputMethod, in InputMethodBatch batch, bool caughtUp)
    {
        if (inputMethod != _inputMethod || _platform.Failed || !UsesInputMethod || _textInput is not { } client) return;
        if (!batch.IsEmpty || client.Composition is not null)
        {
            var applied = batch;
            Apply(() => ApplyBatch(client, applied));
            if (_closed || _textInput != client) return;
            _inputMethodBehind = true;
        }
        if (!caughtUp || !_inputMethodBehind || !inputMethod.IsEnabled) return;
        var cause = _inputMethodChanges == TextInputChanges.None ? ZwpTextInputV3.ChangeCause.InputMethod : ZwpTextInputV3.ChangeCause.Other;
        SendState(inputMethod, client, cause);
    }

    /// <summary>Another editable, or none, has focus, or its options changed: the input method is turned off and, where it may help, on again.</summary>
    private void RestartInputMethod()
    {
        if (_inputMethod is not { } inputMethod) return;
        _inputMethodChanges = TextInputChanges.None;
        _inputMethodBehind = false;
        if (inputMethod.IsEnabled)
        {
            inputMethod.Disable();
            inputMethod.Commit();
        }
        if (UsesInputMethod) TurnOnInputMethod(inputMethod);
    }

    private void TurnOnInputMethod(WaylandTextInput inputMethod)
    {
        inputMethod.Enable();
        SendState(inputMethod, _textInput!, ZwpTextInputV3.ChangeCause.Other);
    }

    /// <summary>The window closes: the text input on it is turned off.</summary>
    private void CloseInputMethod()
    {
        if (_inputMethod is { IsEnabled: true } inputMethod && inputMethod.View == this)
        {
            inputMethod.Disable();
            inputMethod.Commit();
        }
        _inputMethod = null;
    }

    /// <summary>Tells the input method the app's changes since it was last told.</summary>
    private void FlushInputMethod()
    {
        _inputMethodFlushPosted = false;
        var changes = _inputMethodChanges;
        _inputMethodChanges = TextInputChanges.None;
        if (changes == TextInputChanges.None || _platform.Failed || _inputMethod is not { IsEnabled: true } inputMethod
            || !UsesInputMethod || _textInput is not { } client)
        {
            return;
        }
        if (changes == TextInputChanges.Geometry && !_inputMethodBehind)
        {
            inputMethod.SetCaret(CaretOf(client));
            inputMethod.Commit();
            return;
        }
        SendState(inputMethod, client, ZwpTextInputV3.ChangeCause.Other);
    }

    private void SendState(WaylandTextInput inputMethod, ITextInputClient client, ZwpTextInputV3.ChangeCause cause)
    {
        var (text, cursor, anchor) = Surrounding(client);
        var (hint, purpose) = ContentType(_textInputOptions);
        inputMethod.SetState(new InputMethodState(text, cursor, anchor, cause, hint, purpose, CaretOf(client)));
        inputMethod.Commit();
        _inputMethodBehind = false;
    }

    /// <summary>Runs <paramref name="edit"/> on the client as the input method's, which the app's notifications don't report back.</summary>
    private void Apply(Action edit)
    {
        _applyingInputMethod = true;
        try
        {
            edit();
        }
        finally
        {
            _applyingInputMethod = false;
        }
    }

    private void ApplyBatch(ITextInputClient client, in InputMethodBatch batch)
    {
        if (batch.DeleteBefore != 0 || batch.DeleteAfter != 0)
        {
            if (client.Composition is not null) client.SetComposition("", TextRange.Caret(0));
            DeleteAround(client, (int)Math.Min(batch.DeleteBefore, int.MaxValue), (int)Math.Min(batch.DeleteAfter, int.MaxValue));
            if (_closed || _textInput != client) return;
        }
        if (batch.Commit is { } commit)
        {
            client.CommitText(Fold(commit));
            if (_closed || _textInput != client) return;
        }
        if (batch.Preedit is { Length: > 0 } preedit)
        {
            var folded = Fold(preedit);
            client.SetComposition(folded, PreeditSelection(preedit, folded, batch.PreeditBegin, batch.PreeditEnd));
        }
        else if (client.Composition is not null)
        {
            client.SetComposition("", TextRange.Caret(0));
        }
    }

    private string Fold(string text) => _textInputOptions.IsMultiline ? text : TextInputOptions.ToSingleLine(text);

    /// <summary>
    /// Deletes <paramref name="before"/> bytes of UTF-8 before the selection and <paramref name="after"/> after it
    /// (the selection itself stays), whole characters: a count ending within one takes all of it.
    /// </summary>
    private static void DeleteAround(ITextInputClient client, int before, int after)
    {
        var selection = client.Selection;
        if (after > 0)
        {
            var end = Math.Min(client.Length, selection.End + after);
            var units = Utf16Length(client.GetText(new TextRange(selection.End, end)), after, fromEnd: false);
            if (units > 0) client.CommitText("", new TextRange(selection.End, selection.End + units));
        }
        if (before > 0)
        {
            var start = Math.Max(0, selection.Start - before);
            var units = Utf16Length(client.GetText(new TextRange(start, selection.Start)), before, fromEnd: true);
            if (units > 0) client.CommitText("", new TextRange(selection.Start - units, selection.Start));
        }
    }

    /// <summary>
    /// How many UTF-16 code units of <paramref name="text"/>, from its start or its end, are at least
    /// <paramref name="bytes"/> bytes of UTF-8 (all of it when it is shorter).
    /// </summary>
    internal static int Utf16Length(string text, int bytes, bool fromEnd)
    {
        var units = 0;
        var counted = 0;
        while (counted < bytes && units < text.Length)
        {
            var at = fromEnd ? text.Length - 1 - units : units;
            var pair = fromEnd
                ? at > 0 && char.IsLowSurrogate(text[at]) && char.IsHighSurrogate(text[at - 1])
                : at + 1 < text.Length && char.IsHighSurrogate(text[at]) && char.IsLowSurrogate(text[at + 1]);
            counted += pair ? 4 : Utf8Length(text[at]);
            units += pair ? 2 : 1;
        }
        return units;
    }

    /// <summary>The UTF-8 length of one UTF-16 code unit that isn't half of a pair (a lone surrogate is written as U+FFFD).</summary>
    private static int Utf8Length(char c) => c < 0x80 ? 1 : c < 0x800 ? 2 : 3;

    /// <summary>The UTF-16 offset in <paramref name="text"/> of its UTF-8 offset <paramref name="bytes"/> (rounded up to a whole character).</summary>
    internal static int Utf16Offset(string text, int bytes) => bytes <= 0 ? 0 : Utf16Length(text, bytes, fromEnd: false);

    /// <summary>The caret or selection in a composition, from the input method's UTF-8 offsets into its text (-1 hides the caret: it goes at the end).</summary>
    internal static TextRange PreeditSelection(string preedit, string folded, int begin, int end)
    {
        if (begin < 0 || end < 0) return TextRange.Caret(folded.Length);
        var (start, stop) = (Utf16Offset(preedit, Math.Min(begin, end)), Utf16Offset(preedit, Math.Max(begin, end)));
        if (!ReferenceEquals(preedit, folded))
        {
            // Folding made each CR LF one space: an offset moves back by the pairs before it.
            (start, stop) = (start - Pairs(preedit, start), stop - Pairs(preedit, stop));
        }
        return new TextRange(Math.Min(start, folded.Length), Math.Min(stop, folded.Length));

        static int Pairs(string text, int before)
        {
            var count = 0;
            for (var i = 1; i < before; i++)
            {
                if (text[i] == '\n' && text[i - 1] == '\r') count++;
            }
            return count;
        }
    }

    /// <summary>
    /// The text the input method reads around the caret, with the caret and the selection's anchor as UTF-8 offsets in
    /// it: the composition left out, the caret where it starts; otherwise the selection, whole where it fits (else
    /// only its end, as a caret); and as much text before and after as the limit leaves, half each way.
    /// </summary>
    internal static (string Text, int Cursor, int Anchor) Surrounding(ITextInputClient client)
    {
        var length = client.Length;
        var selection = client.Selection;
        int before, after;
        var middle = "";
        if (client.Composition is { } composition)
        {
            (before, after) = (composition.Start, composition.End);
        }
        else
        {
            (before, after) = (selection.Start, selection.End);
            if (!selection.IsEmpty)
            {
                middle = client.GetText(selection);
                if (Encoding.UTF8.GetByteCount(middle) > SurroundingLimit)
                {
                    middle = "";
                    before = selection.End;
                }
            }
        }
        var middleBytes = Encoding.UTF8.GetByteCount(middle);
        var share = (SurroundingLimit - middleBytes) / 2;
        var head = Window(client, Math.Max(0, before - share), before, share, fromEnd: true);
        var tail = Window(client, after, Math.Min(length, after + share), share, fromEnd: false);
        var headBytes = Encoding.UTF8.GetByteCount(head);
        var text = string.Concat(head, middle, tail).Replace('\0', ' ');
        var anchor = headBytes;
        var cursor = headBytes + middleBytes;
        return (text, cursor, anchor);
    }

    /// <summary>
    /// The client's text in <paramref name="start"/>..<paramref name="end"/>, cut to at most <paramref name="bytes"/>
    /// of UTF-8 on the side away from the caret, never within a surrogate pair.
    /// </summary>
    private static string Window(ITextInputClient client, int start, int end, int bytes, bool fromEnd)
    {
        if (end <= start) return "";
        var text = client.GetText(new TextRange(start, end));
        var keep = text.Length;
        var size = Encoding.UTF8.GetByteCount(text);
        while (size > bytes && keep > 0)
        {
            // Drop one character from the far side.
            var at = fromEnd ? text.Length - keep : keep - 1;
            var pair = fromEnd
                ? at + 1 < text.Length && char.IsHighSurrogate(text[at]) && char.IsLowSurrogate(text[at + 1])
                : at > 0 && char.IsLowSurrogate(text[at]) && char.IsHighSurrogate(text[at - 1]);
            size -= pair ? 4 : Utf8Length(text[at]);
            keep -= pair ? 2 : 1;
        }
        // A cut between the halves of a pair (here, or where the range began or ended) keeps neither.
        if (keep > 0)
        {
            if (fromEnd && char.IsLowSurrogate(text[text.Length - keep])) keep--;
            else if (!fromEnd && char.IsHighSurrogate(text[keep - 1])) keep--;
        }
        return keep == text.Length ? text : fromEnd ? text[^keep..] : text[..keep];
    }

    /// <summary>Where the caret (in a composition, its caret or selection) is drawn, on the surface.</summary>
    private static SurfaceRect CaretOf(ITextInputClient client)
    {
        var bounds = client.GetBounds(client.Selection);
        if (!float.IsFinite(bounds.X) || !float.IsFinite(bounds.Y) || !float.IsFinite(bounds.Width) || !float.IsFinite(bounds.Height)) return default;
        var x = (int)MathF.Floor(bounds.X);
        var y = (int)MathF.Floor(bounds.Y);
        return new SurfaceRect(x, y, Math.Max(1, (int)MathF.Ceiling(bounds.Right) - x), Math.Max(1, (int)MathF.Ceiling(bounds.Bottom) - y));
    }

    /// <summary>What the input method is told the text is.</summary>
    internal static (ZwpTextInputV3.ContentHint Hint, ZwpTextInputV3.ContentPurpose Purpose) ContentType(TextInputOptions options)
    {
        var (hint, purpose) = options.Kind switch
        {
            TextInputKind.Email => (ZwpTextInputV3.ContentHint.Latin, ZwpTextInputV3.ContentPurpose.Email),
            TextInputKind.Url => (ZwpTextInputV3.ContentHint.Latin, ZwpTextInputV3.ContentPurpose.Url),
            TextInputKind.Number => (ZwpTextInputV3.ContentHint.None, ZwpTextInputV3.ContentPurpose.Number),
            TextInputKind.Telephone => (ZwpTextInputV3.ContentHint.None, ZwpTextInputV3.ContentPurpose.Phone),
            TextInputKind.Password => (ZwpTextInputV3.ContentHint.HiddenText | ZwpTextInputV3.ContentHint.SensitiveData, ZwpTextInputV3.ContentPurpose.Password),
            _ => (ZwpTextInputV3.ContentHint.Completion | ZwpTextInputV3.ContentHint.Spellcheck, ZwpTextInputV3.ContentPurpose.Normal),
        };
        if (options.IsMultiline) hint |= ZwpTextInputV3.ContentHint.Multiline;
        return (hint, purpose);
    }
}
