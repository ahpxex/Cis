using System.Buffers;
using System.Text;

namespace Cis.Platform;

/// <summary>A range of text, in UTF-16 offsets: from <see cref="Start"/> up to (not including) <see cref="End"/>.</summary>
public readonly record struct TextRange
{
    public TextRange(int start, int end)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfLessThan(end, start);
        Start = start;
        End = end;
    }

    public int Start { get; }

    public int End { get; }

    public int Length => End - Start;

    public bool IsEmpty => End == Start;

    /// <summary>An empty range at <paramref name="offset"/>: a caret.</summary>
    public static TextRange Caret(int offset) => new(offset, offset);

    public override string ToString() => $"[{Start}, {End})";
}

/// <summary>
/// What text an editable takes, so the platform can offer the right keyboard and input methods: on Windows, the input
/// scope the text services and the touch keyboard read (an input method for Chinese or Japanese starts out typing
/// letters as they are in an email address, a web address or a number; the touch keyboard shows its @, .com or digits);
/// on phones, the on-screen keyboard's layout. On macOS, whose keyboards have one layout and whose input methods keep
/// their own mode, only <see cref="Password"/> changes anything.
/// </summary>
public enum TextInputKind : byte
{
    /// <summary>Any text: words, a name, a note.</summary>
    Text,

    /// <summary>
    /// A secret: input methods are turned off (only plain keys type), nothing is learned or suggested, and on desktop
    /// the system guards the keyboard against other apps while it is active.
    /// </summary>
    Password,

    /// <summary>An email address.</summary>
    Email,

    /// <summary>A web address.</summary>
    Url,

    /// <summary>A number: digits, a sign and a decimal separator.</summary>
    Number,

    /// <summary>A telephone number.</summary>
    Telephone,

    /// <summary>Words to search for.</summary>
    Search,
}

/// <summary>How an editable wants its text input.</summary>
/// <param name="Kind">What the text is, which decides whether input methods may help with it.</param>
/// <param name="IsMultiline">
/// Whether the text may hold line breaks. A single-line editable gets none from text input: the platform turns those in
/// text it commits or composes into spaces (<see cref="ToSingleLine"/>).
/// </param>
/// <param name="IsReadOnly">
/// Whether the text can't be edited but can still be selected and copied: text input sends it editing commands and
/// selections, and never text or a composition.
/// </param>
public readonly record struct TextInputOptions(TextInputKind Kind = TextInputKind.Text, bool IsMultiline = false, bool IsReadOnly = false)
{
    /// <summary>
    /// <paramref name="text"/> as a single-line editable takes it: each line break (CR LF as one) becomes a space. The
    /// text itself when it has none.
    /// </summary>
    public static string ToSingleLine(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var first = text.AsSpan().IndexOfAny(s_lineBreaks);
        if (first < 0) return text;
        var result = new StringBuilder(text.Length);
        result.Append(text, 0, first);
        for (var i = first; i < text.Length; i++)
        {
            var c = text[i];
            if (!s_lineBreaks.Contains(c))
            {
                result.Append(c);
                continue;
            }
            result.Append(' ');
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
        }
        return result.ToString();
    }

    /// <summary>
    /// Whether an editable with these options takes <paramref name="kind"/>, as the Edit menu shows it: a read-only one
    /// only selects and copies, and a password is never copied or cut.
    /// </summary>
    public bool Allows(TextCommandKind kind)
    {
        if (Kind == TextInputKind.Password && kind is TextCommandKind.Copy or TextCommandKind.Cut) return false;
        return !IsReadOnly || kind is TextCommandKind.Copy or TextCommandKind.SelectAll;
    }

    // The mandatory breaks of UAX #14: CR, LF, VT, FF, NEL, LS, PS.
    private static readonly SearchValues<char> s_lineBreaks = SearchValues.Create("\r\n\v\f\u0085\u2028\u2029");
}

/// <summary>What an app changed in an editable without the input method, which it must be told about.</summary>
[Flags]
public enum TextInputChanges : byte
{
    None = 0,

    /// <summary>The text changed (an edit, a paste, an undo): what the input method read of it is stale.</summary>
    Text = 1 << 0,

    /// <summary>The selection or the caret moved.</summary>
    Selection = 1 << 1,

    /// <summary>
    /// The text moved on the screen without changing (the editable scrolled, moved or was laid out again): where the
    /// input method shows its candidates follows it.
    /// </summary>
    Geometry = 1 << 2,

    /// <summary>
    /// The app ended a composition itself (the user clicked elsewhere in the text, or the editable lost focus),
    /// keeping its text as it stands: the input method drops what it was composing.
    /// </summary>
    CompositionEnded = 1 << 3,
}

/// <summary>
/// An editable, as the platform's text input sees it: the input method reads its text and selection, composes text in
/// it, and commits text to it. Implemented by the UI layer for the editable that has focus; every call arrives on the
/// UI thread.
/// </summary>
/// <remarks>
/// <para>
/// Offsets and ranges are in UTF-16 code units of the whole text. Changes apply before the call returns: input
/// methods read the text, selection and composition back right after changing them.
/// </para>
/// <para>
/// While text input is active, keys reach the input method before the app. A key it turns into text or composition
/// arrives as <see cref="CommitText"/> or <see cref="SetComposition"/> and not as a key event; a key it leaves goes to
/// <see cref="IViewHandler.OnKey"/>, and if unused there comes back here as an editing command (<see cref="OnCommand"/>)
/// from the platform's key bindings, then goes on to the system.
/// </para>
/// <para>
/// What the options say holds for every change text input makes: a read-only editable
/// (<see cref="TextInputOptions.IsReadOnly"/>) gets no text and no composition, only selections and commands, and a
/// single-line one gets no line breaks.
/// </para>
/// </remarks>
public interface ITextInputClient
{
    /// <summary>The length of the text, in UTF-16 code units.</summary>
    int Length { get; }

    /// <summary>The selection, or an empty range at the caret.</summary>
    TextRange Selection { get; }

    /// <summary>The text being composed (marked text), or null when there is no composition.</summary>
    TextRange? Composition { get; }

    /// <summary>
    /// The text in <paramref name="range"/>, which lies within the text; for a password
    /// (<see cref="TextInputKind.Password"/>), a bullet (U+2022) for each code unit instead, so that nothing reading the
    /// text through text input learns the secret.
    /// </summary>
    string GetText(TextRange range);

    /// <summary>Selects <paramref name="selection"/>, which lies within the text (empty to place the caret).</summary>
    void SetSelection(TextRange selection);

    /// <summary>
    /// Replaces <paramref name="replace"/> (when null, the composition if there is one, else the selection) with
    /// <paramref name="text"/>, ends the composition, and puts the caret after the text inserted. This is how typed
    /// and composed text arrives, and how an input method replaces committed text (an accent chosen by holding a key,
    /// a word converted again).
    /// </summary>
    void CommitText(string text, TextRange? replace = null);

    /// <summary>
    /// Replaces <paramref name="replace"/> (when null, the composition if there is one, else the selection) with
    /// <paramref name="text"/> as the composition, selecting <paramref name="selection"/> (relative to the composed
    /// text: the clause being converted, or a caret within it). Empty text ends the composition and removes it.
    /// </summary>
    void SetComposition(string text, TextRange selection, TextRange? replace = null);

    /// <summary>Ends the composition, keeping its text as it stands.</summary>
    void FinishComposition();

    /// <summary>An editing command from the platform's key bindings: move, select, delete, insert a line.</summary>
    /// <returns>Whether it was used; an unused command goes on to the system.</returns>
    bool OnCommand(TextInputCommand command);

    /// <summary>
    /// Where <paramref name="range"/> is drawn, in the view's logical units: the first line's part of it, or the caret
    /// for an empty range. Input methods place their candidate window beside it.
    /// </summary>
    Rect GetBounds(TextRange range);

    /// <summary>
    /// Where all of <paramref name="range"/> is drawn, in the view's logical units: the union of every line's part of
    /// it, or the caret for an empty range, including parts scrolled out of <see cref="VisibleBounds"/>. The system
    /// places what it offers for the selection (writing tools, the dictation indicator) beside it.
    /// </summary>
    Rect GetUnionBounds(TextRange range);

    /// <summary>
    /// The part of the view where the editable's text can show, in the view's logical units: inside its frame, cut by
    /// whatever clips the editable (a scroll view it sits in). Empty when none of it is visible.
    /// </summary>
    Rect VisibleBounds { get; }

    /// <summary>The offset of the character boundary nearest <paramref name="point"/> (in the view), or null if the text isn't there.</summary>
    int? GetOffsetAt(Point point);
}

/// <summary>An editing command: what a key means when typing, by the platform's key bindings.</summary>
/// <remarks>
/// Movements and selection changes name the direction <em>visually</em> (left, right) or <em>logically</em>
/// (backward, forward: toward the text's start or end), as the platform's binding does: in right-to-left text the
/// left arrow moves left on the screen, which is forward in the text.
/// </remarks>
public enum TextCommandKind : byte
{
    MoveLeft,
    MoveRight,
    MoveBackward,
    MoveForward,
    MoveUp,
    MoveDown,
    MoveWordLeft,
    MoveWordRight,
    MoveWordBackward,
    MoveWordForward,

    /// <summary>To the left end of the line on the screen.</summary>
    MoveLineLeft,

    /// <summary>To the right end of the line on the screen.</summary>
    MoveLineRight,

    /// <summary>To where the line starts in the text (its left end in left-to-right text).</summary>
    MoveLineStart,

    MoveLineEnd,
    MoveParagraphStart,
    MoveParagraphEnd,
    MovePageUp,
    MovePageDown,
    MoveDocumentStart,
    MoveDocumentEnd,

    DeleteBackward,
    DeleteForward,
    DeleteWordBackward,
    DeleteWordForward,
    DeleteToLineStart,
    DeleteToLineEnd,
    DeleteToParagraphEnd,

    /// <summary>A new paragraph (Enter); single-line editables commit or ignore it.</summary>
    InsertNewline,

    /// <summary>A line break within the paragraph.</summary>
    InsertLineBreak,

    InsertTab,

    /// <summary>Shift+Tab, when it wasn't used to move focus back.</summary>
    InsertBacktab,

    /// <summary>Swaps the characters around the caret.</summary>
    Transpose,

    /// <summary>Escape: leave the editable's state (a menu, a selection) as the platform does.</summary>
    Cancel,

    SelectAll,
    Copy,
    Cut,
    Paste,
    Undo,
    Redo,
}

/// <summary>An editing command, and for movements whether it extends the selection rather than moving the caret.</summary>
public readonly record struct TextInputCommand(TextCommandKind Kind, bool Extend = false)
{
    /// <summary>Whether the command moves the caret (or, with <see cref="Extend"/>, the selection's moving end).</summary>
    public bool IsMovement => Kind <= TextCommandKind.MoveDocumentEnd;
}

/// <summary>Which platform's conventions a set of key bindings follows.</summary>
public enum KeyBindingStyle : byte
{
    /// <summary>Windows and Linux desktops: Ctrl for shortcuts, Ctrl+arrows by word, Home and End for the line.</summary>
    Pc,

    /// <summary>
    /// Apple platforms: Command for shortcuts, Option+arrows by word, Command+arrows for the line and the document,
    /// and the Control bindings from Emacs.
    /// </summary>
    Apple,
}

/// <summary>What follows from a <see cref="KeyBindingStyle"/>.</summary>
public static class KeyBindingStyleExtensions
{
    /// <summary>The modifier app shortcuts are made with: Command on Apple platforms, Control elsewhere.</summary>
    public static KeyModifiers ShortcutModifier(this KeyBindingStyle style) =>
        style == KeyBindingStyle.Apple ? KeyModifiers.Meta : KeyModifiers.Control;
}

/// <summary>
/// The default bindings of keys to editing commands, for platforms whose own text input doesn't bind keys (macOS
/// does: its backend uses the system's bindings, which the user can change).
/// </summary>
public static class TextKeyBindings
{
    /// <summary>The command <paramref name="e"/> means when typing, if any. Only key downs bind.</summary>
    public static TextInputCommand? Lookup(in KeyEvent e, KeyBindingStyle style)
    {
        if (e.Kind != KeyEventKind.Down) return null;
        var shift = (e.Modifiers & KeyModifiers.Shift) != 0;
        var mods = e.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta);
        return style == KeyBindingStyle.Apple ? Apple(e.Key, mods, shift) : Pc(e.Key, mods, shift);
    }

    private static TextInputCommand? Pc(Key key, KeyModifiers mods, bool shift)
    {
        var ctrl = mods == KeyModifiers.Control;
        if (mods == KeyModifiers.None)
        {
            TextCommandKind? kind = key switch
            {
                Key.ArrowLeft => TextCommandKind.MoveLeft,
                Key.ArrowRight => TextCommandKind.MoveRight,
                Key.ArrowUp => TextCommandKind.MoveUp,
                Key.ArrowDown => TextCommandKind.MoveDown,
                Key.Home => TextCommandKind.MoveLineStart,
                Key.End => TextCommandKind.MoveLineEnd,
                Key.PageUp => TextCommandKind.MovePageUp,
                Key.PageDown => TextCommandKind.MovePageDown,
                _ => null,
            };
            if (kind is { } movement) return new TextInputCommand(movement, shift);
            return key switch
            {
                Key.Backspace => new TextInputCommand(TextCommandKind.DeleteBackward),
                Key.Delete when shift => new TextInputCommand(TextCommandKind.Cut),
                Key.Delete => new TextInputCommand(TextCommandKind.DeleteForward),
                Key.Insert when shift => new TextInputCommand(TextCommandKind.Paste),
                Key.Enter or Key.NumpadEnter when shift => new TextInputCommand(TextCommandKind.InsertLineBreak),
                Key.Enter or Key.NumpadEnter => new TextInputCommand(TextCommandKind.InsertNewline),
                Key.Tab when shift => new TextInputCommand(TextCommandKind.InsertBacktab),
                Key.Tab => new TextInputCommand(TextCommandKind.InsertTab),
                Key.Escape => new TextInputCommand(TextCommandKind.Cancel),
                _ => null,
            };
        }
        if (!ctrl) return null;
        return key switch
        {
            Key.ArrowLeft => new TextInputCommand(TextCommandKind.MoveWordLeft, shift),
            Key.ArrowRight => new TextInputCommand(TextCommandKind.MoveWordRight, shift),
            Key.ArrowUp => new TextInputCommand(TextCommandKind.MoveParagraphStart, shift),
            Key.ArrowDown => new TextInputCommand(TextCommandKind.MoveParagraphEnd, shift),
            Key.Home => new TextInputCommand(TextCommandKind.MoveDocumentStart, shift),
            Key.End => new TextInputCommand(TextCommandKind.MoveDocumentEnd, shift),
            Key.Backspace => new TextInputCommand(TextCommandKind.DeleteWordBackward),
            Key.Delete => new TextInputCommand(TextCommandKind.DeleteWordForward),
            Key.Insert => new TextInputCommand(TextCommandKind.Copy),
            Key.A when !shift => new TextInputCommand(TextCommandKind.SelectAll),
            Key.C when !shift => new TextInputCommand(TextCommandKind.Copy),
            Key.X when !shift => new TextInputCommand(TextCommandKind.Cut),
            Key.V when !shift => new TextInputCommand(TextCommandKind.Paste),
            Key.Z when shift => new TextInputCommand(TextCommandKind.Redo),
            Key.Z => new TextInputCommand(TextCommandKind.Undo),
            Key.Y when !shift => new TextInputCommand(TextCommandKind.Redo),
            _ => null,
        };
    }

    private static TextInputCommand? Apple(Key key, KeyModifiers mods, bool shift)
    {
        switch (mods)
        {
            case KeyModifiers.None:
                return key switch
                {
                    Key.ArrowLeft => new TextInputCommand(TextCommandKind.MoveLeft, shift),
                    Key.ArrowRight => new TextInputCommand(TextCommandKind.MoveRight, shift),
                    Key.ArrowUp => new TextInputCommand(TextCommandKind.MoveUp, shift),
                    Key.ArrowDown => new TextInputCommand(TextCommandKind.MoveDown, shift),
                    // Home and End scroll on macOS without moving the caret; with Shift they select to the ends.
                    Key.Home when shift => new TextInputCommand(TextCommandKind.MoveDocumentStart, true),
                    Key.End when shift => new TextInputCommand(TextCommandKind.MoveDocumentEnd, true),
                    Key.PageUp => new TextInputCommand(TextCommandKind.MovePageUp, shift),
                    Key.PageDown => new TextInputCommand(TextCommandKind.MovePageDown, shift),
                    Key.Backspace => new TextInputCommand(TextCommandKind.DeleteBackward),
                    Key.Delete => new TextInputCommand(TextCommandKind.DeleteForward),
                    Key.Enter or Key.NumpadEnter => new TextInputCommand(TextCommandKind.InsertNewline),
                    Key.Tab when shift => new TextInputCommand(TextCommandKind.InsertBacktab),
                    Key.Tab => new TextInputCommand(TextCommandKind.InsertTab),
                    Key.Escape => new TextInputCommand(TextCommandKind.Cancel),
                    _ => null,
                };
            case KeyModifiers.Alt:
                return key switch
                {
                    Key.ArrowLeft => new TextInputCommand(TextCommandKind.MoveWordLeft, shift),
                    Key.ArrowRight => new TextInputCommand(TextCommandKind.MoveWordRight, shift),
                    Key.ArrowUp => new TextInputCommand(TextCommandKind.MoveParagraphStart, shift),
                    Key.ArrowDown => new TextInputCommand(TextCommandKind.MoveParagraphEnd, shift),
                    Key.Backspace => new TextInputCommand(TextCommandKind.DeleteWordBackward),
                    Key.Delete => new TextInputCommand(TextCommandKind.DeleteWordForward),
                    _ => null,
                };
            case KeyModifiers.Meta:
                return key switch
                {
                    Key.ArrowLeft => new TextInputCommand(TextCommandKind.MoveLineLeft, shift),
                    Key.ArrowRight => new TextInputCommand(TextCommandKind.MoveLineRight, shift),
                    Key.ArrowUp => new TextInputCommand(TextCommandKind.MoveDocumentStart, shift),
                    Key.ArrowDown => new TextInputCommand(TextCommandKind.MoveDocumentEnd, shift),
                    Key.Backspace => new TextInputCommand(TextCommandKind.DeleteToLineStart),
                    Key.A when !shift => new TextInputCommand(TextCommandKind.SelectAll),
                    Key.C when !shift => new TextInputCommand(TextCommandKind.Copy),
                    Key.X when !shift => new TextInputCommand(TextCommandKind.Cut),
                    Key.V when !shift => new TextInputCommand(TextCommandKind.Paste),
                    Key.Z when shift => new TextInputCommand(TextCommandKind.Redo),
                    Key.Z => new TextInputCommand(TextCommandKind.Undo),
                    _ => null,
                };
            case KeyModifiers.Control:
                // The Emacs bindings of the Cocoa text system.
                return key switch
                {
                    Key.A => new TextInputCommand(TextCommandKind.MoveParagraphStart, shift),
                    Key.E => new TextInputCommand(TextCommandKind.MoveParagraphEnd, shift),
                    Key.B => new TextInputCommand(TextCommandKind.MoveBackward, shift),
                    Key.F => new TextInputCommand(TextCommandKind.MoveForward, shift),
                    Key.P => new TextInputCommand(TextCommandKind.MoveUp, shift),
                    Key.N => new TextInputCommand(TextCommandKind.MoveDown, shift),
                    Key.H when !shift => new TextInputCommand(TextCommandKind.DeleteBackward),
                    Key.D when !shift => new TextInputCommand(TextCommandKind.DeleteForward),
                    Key.K when !shift => new TextInputCommand(TextCommandKind.DeleteToParagraphEnd),
                    Key.T when !shift => new TextInputCommand(TextCommandKind.Transpose),
                    _ => null,
                };
            default:
                return null;
        }
    }
}
