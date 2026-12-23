using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// An editable line or block of text. Text arrives through the platform's text input, input methods and their
/// compositions included; the platform's key bindings move through it, select and edit; the pointer places the caret,
/// selects by drag, a double click selects a word and a triple click a paragraph. It copies, cuts and pastes through
/// the window's clipboard, and undoes and redoes edits in steps (typing merges until the caret moves).
/// </summary>
/// <remarks>
/// <para>
/// A single-line box keeps what is typed, composed and pasted on one line (line breaks in it become spaces; text the
/// app sets is shown as it is) and scrolls sideways to keep the caret in view. A multi-line box wraps its text and grows to fit it: put it in a
/// <see cref="ScrollView"/> to scroll, and the scroll view follows the caret.
/// </para>
/// <para>
/// A password box shows a bullet for each grapheme, tells the platform to turn input methods off and guard the
/// keyboard, and never copies its text. A read-only box can still be selected, moved through and copied.
/// </para>
/// </remarks>
public partial class TextBox : Element
{
    // What a password box shows for each grapheme.
    private const char Bullet = '\u2022';

    private readonly TextBuffer _buffer = new();
    private readonly Client _client;
    private readonly Action<FrameTiming> _onRendering;
    private readonly Action _onLayoutUpdated;
    // Rectangles of a selection or composition (reused).
    private readonly List<Rect> _rects = new();
    private Signal<string>? _textSignal;
    // While text input's edit is being applied (a commit, a composition): the app's text then waits for it to finish.
    private int _inputEdits;
    private string? _textAfterInput;
    private Action? _applyTextAfterInput;
    private string _placeholder = "";
    private FontDescription? _font;
    private float _fontSize = float.NaN;
    private bool _isMultiline;
    private TextWrapping _wrapping = TextWrapping.NoWrap;
    private TextBoxStyle _boxStyle;
    private bool _isPassword;
    private TextInputKind _inputKind;
    private bool _isReadOnly;
    private bool _isInvalid;

    // The layout of what is shown (the text, or a bullet for each of its graphemes), and of the placeholder.
    private TextLayout? _layout;
    private TextLayout? _placeholderLayout;
    private int _layoutVersion = -1;
    private bool _layoutPassword;
    private TextStyle? _style;
    private FontDescription? _styleFont;
    private string? _placeholderShown;
    private TextStyle? _placeholderStyle;
    // In a password box, where each grapheme of the text starts, then the text's length: the bullet at index i stands
    // for the grapheme from _graphemeStarts[i] to _graphemeStarts[i + 1].
    private int[] _graphemeStarts = [0];
    private int _graphemeCount;

    // How far a single-line box's text is scrolled left.
    private float _scrollX;
    // The x moving up and down keeps, so that crossing a short line doesn't lose it.
    private float? _goalX;
    // The caret's blink: whether it shows now, when it last started showing, whether activity restarted it, and the
    // user's blink it follows (InputSettings.CaretBlink; null for a caret that doesn't blink).
    private Window? _renderingWindow;
    private bool _caretOn = true;
    private bool _blinkRestart = true;
    private TimeSpan _blinkStart;
    private CaretBlink? _blink;
    private bool _revealCaret;
    // Where the caret was in the view when the platform last heard of it.
    private Rect _toldCaret;

    public TextBox()
        : this("")
    {
    }

    public TextBox(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Focusable = true;
        Cursor = PointerCursor.Text;
        _client = new Client(this);
        _onRendering = OnWindowRendering;
        _onLayoutUpdated = OnWindowLayoutUpdated;
        _buffer.SetText(text);
    }

    /// <summary>
    /// Raised after each change to the text, whoever made it (typing, an input method's composition, an edit command,
    /// undo, the app), with the text as it is now, composed text included.
    /// </summary>
    public event Action<string>? TextChanged;

    /// <summary>Raised when Enter is pressed in a single-line box; while nobody listens, Enter goes on to the system.</summary>
    public event Action? Submitted;

    /// <summary>
    /// Raised when the user cancels (Escape, unless an input method takes it to end a composition); while nobody
    /// listens, it goes on to the system.
    /// </summary>
    public event Action? Canceled;

    /// <summary>The text. Setting it (to a different text) clears the undo history and puts the caret at the end.</summary>
    /// <remarks>
    /// <para>Reactive: reading it while tracking ties the reader to every change.</para>
    /// <para>
    /// Set while the box takes text input's edit (an input method's commit or composition, which reports it, so a
    /// binding storing another text sets it here), the new text is set once that edit is done, in work posted to the
    /// window's dispatcher: text input holds the text it gave until then, as it requires.
    /// </para>
    /// </remarks>
    public string Text
    {
        get
        {
            // The signal only exists once something tracks the text.
            if (_textSignal is null && Reactive.Reactive.IsTracking) _textSignal = new Signal<string>(_buffer.Text);
            return _textSignal?.Value ?? _buffer.Text;
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_inputEdits > 0 && Window is { } window)
            {
                if (value == _buffer.Text && _textAfterInput is null) return;
                // Posted once; the last text set is the one set.
                if (_textAfterInput is null) window.Dispatcher.Post(_applyTextAfterInput ??= ApplyTextAfterInput);
                _textAfterInput = value;
                return;
            }
            _textAfterInput = null;
            // A binding that sets back what the box reported must not reset the caret and the history.
            if (value == _buffer.Text) return;
            var composing = _buffer.Composition is not null;
            _buffer.SetText(value);
            TextEdited(Told(composing) | TextInputChanges.Text | TextInputChanges.Selection, byApp: true);
        }
    }

    /// <summary>The selection, from its lower end to its higher one; an empty range at the caret.</summary>
    public TextRange Selection
    {
        get => _buffer.Selection;
        set
        {
            if (value.End > _buffer.Length) throw new ArgumentOutOfRangeException(nameof(value), $"{value} lies outside the text of {_buffer.Length}.");
            var told = EndComposition();
            _buffer.Select(value.Start, new TextPosition(value.End));
            SelectionMoved(told | TextInputChanges.Selection);
        }
    }

    /// <summary>Shown in the theme's secondary color while the box is empty.</summary>
    public string Placeholder
    {
        get => _placeholder;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_placeholder == value) return;
            _placeholder = value;
            InvalidateVisual();
            NotifyAccessibilityChanged(AccessibilityChanges.Label);
        }
    }

    public FontDescription? Font
    {
        get => _font;
        set
        {
            if (Equals(_font, value)) return;
            _font = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>
    /// The size of the text in logical units, or NaN (the default) for the theme's. Either shows larger at the user's
    /// larger text size (<see cref="Window.TextScale"/>) unless the box keeps sizes as given (<see cref="Element.ScalesText"/>).
    /// </summary>
    public float FontSize
    {
        get => _fontSize;
        set
        {
            if (!float.IsNaN(value) && !(value > 0 && float.IsFinite(value)))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "A font size is positive and finite, or NaN for the theme's.");
            }
            if (_fontSize.Equals(value)) return;
            _fontSize = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>
    /// Whether one line of text (not <see cref="IsMultiline"/>) shows over as many lines as the box's width needs,
    /// the box growing to fit them, rather than scrolling across. It stays one paragraph: Enter still submits, and line
    /// breaks still become spaces. Text of several lines always wraps.
    /// </summary>
    public TextWrapping Wrapping
    {
        get => _wrapping;
        set
        {
            if (_wrapping == value) return;
            _wrapping = value;
            _scrollX = 0;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>How the box draws itself around its text.</summary>
    public TextBoxStyle Style
    {
        get => _boxStyle;
        set
        {
            if (_boxStyle == value) return;
            _boxStyle = value;
            // A plain box has no padding of its own.
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>Whether lines break at the box's width.</summary>
    private bool Wraps => _isMultiline || _wrapping == TextWrapping.Wrap;

    /// <summary>
    /// Whether the text may have several lines: Enter starts a line, and lines wrap at the box's width. Otherwise line
    /// breaks typed, composed or pasted become spaces.
    /// </summary>
    public bool IsMultiline
    {
        get => _isMultiline;
        set
        {
            if (_isMultiline == value) return;
            _isMultiline = value;
            _scrollX = 0;
            // Whether it checks spelling by default follows.
            SpellingSettingsChanged();
            InvalidateTextInput();
            InvalidateMeasure();
            InvalidateVisual();
            // A field becomes an area: another node.
            Window?.OnAccessibilityExposureChanged(this);
        }
    }

    /// <summary>Whether the text is a secret: shown as bullets, never copied, typed without input methods.</summary>
    public bool IsPassword
    {
        get => _isPassword;
        set
        {
            if (_isPassword == value) return;
            _isPassword = value;
            // A secret's text never goes to the spell checker, not even an answer already on its way.
            SpellingSettingsChanged();
            InvalidateTextInput();
            InvalidateMeasure();
            InvalidateVisual();
            NotifyAccessibilityChanged(AccessibilityChanges.Value | AccessibilityChanges.States);
        }
    }

    /// <summary>
    /// What the text is (<see cref="TextInputKind"/>: an email address, a web address, a number, a telephone number,
    /// words to search for; <see cref="TextInputKind.Text"/>, as at first, for anything), so the platform offers the
    /// keyboard and input methods for it: on Windows, an input method for Chinese or Japanese starts out typing letters
    /// as they are, and the touch keyboard shows its @, .com or digits. It changes nothing the box itself takes. A
    /// number box is a <see cref="TextInputKind.Number"/>'s, a search box a <see cref="TextInputKind.Search"/>'s.
    /// </summary>
    /// <exception cref="ArgumentException">It is <see cref="TextInputKind.Password"/>: a secret is <see cref="IsPassword"/>'s, as it shows as bullets too.</exception>
    public TextInputKind InputKind
    {
        get => _inputKind;
        set
        {
            if (value == TextInputKind.Password) throw new ArgumentException("A secret is IsPassword's, as it shows as bullets too.", nameof(value));
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "Not a kind of text.");
            if (_inputKind == value) return;
            _inputKind = value;
            InvalidateTextInput();
        }
    }

    /// <summary>
    /// Whether the text isn't acceptable (a form found it wrong): the border, and the focus ring, are drawn in the
    /// theme's <see cref="Theme.Error"/>. Saying why is the app's, in words beside the box.
    /// </summary>
    public bool IsInvalid
    {
        get => _isInvalid;
        set
        {
            if (_isInvalid == value) return;
            _isInvalid = value;
            InvalidateVisual();
        }
    }

    /// <summary>Whether the text can't be edited (it can still be selected and copied).</summary>
    public bool IsReadOnly
    {
        get => _isReadOnly;
        set
        {
            if (_isReadOnly == value) return;
            var told = value ? EndComposition() : TextInputChanges.None;
            _isReadOnly = value;
            SpellingSettingsChanged();
            NotifyTextInputChanged(told);
            InvalidateTextInput();
            InvalidateVisual();
            NotifyAccessibilityChanged(AccessibilityChanges.States);
            OnReadOnlyChanged();
        }
    }

    /// <summary><see cref="IsReadOnly"/> changed: for a box with parts of its own that only editing uses (a search box's clear button).</summary>
    private protected virtual void OnReadOnlyChanged()
    {
    }

    /// <summary>Whether there is an edit to undo.</summary>
    public bool CanUndo => !_isReadOnly && _buffer.CanUndo;

    /// <summary>Whether there is an undone edit to redo.</summary>
    public bool CanRedo => !_isReadOnly && _buffer.CanRedo;

    /// <summary>Selects the whole text.</summary>
    public void SelectAll() => Selection = new TextRange(0, _buffer.Length);

    protected override Thickness DefaultPadding => _boxStyle == TextBoxStyle.Plain ? default : Theme.ControlPadding;

    protected internal override ITextInputClient? TextInputClient => _client;

    protected internal override TextInputOptions TextInputOptions =>
        new(_isPassword ? TextInputKind.Password : _inputKind, _isMultiline, _isReadOnly);

    protected internal override bool HitTestCore(Point point) => true;

    protected internal override bool UsesPresses => true;

    /// <summary>
    /// A finger selects after resting on the text a moment, as on a phone; a quick drag scrolls what the box is in
    /// (where nothing around it scrolls, every drag selects, as the mouse's does).
    /// </summary>
    private protected override TouchDrags DefaultTouchDrags => TouchDrags.AfterHold;

    // ---- Layout and drawing --------------------------------------------------------------------------------------

    protected override Size MeasureOverride(Size available)
    {
        if (Prepare() is not { } layout) return Size.Zero;
        // As wide as offered (a box fills the space it is put in), or about twenty characters where nothing limits it.
        var width = float.IsFinite(available.Width) ? available.Width : MathF.Ceiling(_style!.Size * 10);
        // Wrapped text wraps at that width; the drawing lays it out again at the width it gets.
        layout.MaxWidth = Wraps ? width : float.PositiveInfinity;
        _measuredTextHeight = layout.Height;
        return new Size(width, layout.Height);
    }

    // The text's height when last measured: a single line measured again only when an edit changes it (see TextEdited).
    private float _measuredTextHeight;

    protected override CornerRadius DefaultCornerRadius => _boxStyle == TextBoxStyle.Plain ? default : new(Theme.ControlCornerRadius);

    /// <summary>The theme's <see cref="Theme.ControlShadow"/> under an enabled box with a border; none under a plain one, drawn in something else.</summary>
    protected override BoxShadow? DefaultShadow => _boxStyle != TextBoxStyle.Plain && IsEffectivelyEnabled ? Theme.ControlShadow : null;

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var plain = _boxStyle == TextBoxStyle.Plain;
        var radius = CornerRadius;
        var enabled = IsEffectivelyEnabled;
        var focused = IsFocused;
        if (!plain)
        {
            // Edged in the accent while typing goes to it, as well as ringed; faded while disabled.
            context.FillRectangle(bounds, enabled ? theme.ControlFill : theme.ControlFillDisabled, radius);
            context.DrawBorder(bounds, 1, !enabled ? theme.Border : _isInvalid ? theme.Error : focused ? theme.Accent : theme.ControlBorder, radius);
        }
        // A plain box shows focus by its caret alone, as text edited in place.
        // Where typing goes, whatever moved the focus, in the error's color while invalid.
        if (focused && !plain) context.DrawFocusRing(theme, bounds, radius, _isInvalid);
        if (ViewLayout() is not { } layout) return;
        KeepCaretInView(layout);
        var origin = Origin(layout);
        // Text scrolled past the edges is cut off inside the border.
        using (context.PushClip(TextClip, new CornerRadius(MathF.Max(0, radius.TopLeft - 1))))
        {
            var selection = _buffer.Selection;
            var composition = _buffer.Composition;
            // In a composition the input method's selection is the clause it converts, which is underlined instead.
            var selects = !selection.IsEmpty && composition is null;
            var selectionFill = focused ? theme.Selection : theme.InactiveSelection;
            // Under the text, which reads through it; or, in a theme with a selection foreground, over it (below).
            if (selects && theme.SelectionForeground is null) FillRanges(context, layout, origin, selection, selectionFill);
            var foreground = Foreground ?? (enabled ? InheritedForeground : theme.DisabledForeground);
            if (_buffer.Length == 0 && _placeholder.Length > 0 && PlaceholderLayout() is { } placeholder)
            {
                placeholder.Draw(context, Origin(placeholder), enabled ? theme.SecondaryForeground : theme.Disabled(theme.SecondaryForeground));
            }
            else
            {
                layout.Draw(context, origin, foreground);
                DrawMisspelled(context, layout, origin, theme);
                if (selects && theme.SelectionForeground is { } selected) DrawSelectedText(context, layout, origin, selection, selectionFill, selected);
            }
            if (composition is { } composed) Underline(context, layout, origin, composed, selection, foreground);
            if (focused && enabled && _caretOn && selection.IsEmpty && !_isReadOnly)
            {
                var caret = layout.GetCaretBounds(ToShown(_buffer.Active));
                var scale = Window!.LayoutScale;
                // One logical unit wide, on whole device pixels so that it stays sharp.
                var width = MathF.Max(1, MathF.Round(scale)) / scale;
                var x = MathF.Round((origin.X + caret.X) * scale - width * scale / 2) / scale;
                context.FillRectangle(new Rect(x, origin.Y + caret.Y, width, caret.Height), foreground);
            }
        }
        TellGeometry(layout);
    }

    private void FillRanges(DrawingContext context, TextLayout layout, Point origin, TextRange range, Brush brush)
    {
        _rects.Clear();
        layout.GetSelectionBounds(ToShown(range.Start), ToShown(range.End), _rects);
        foreach (var rect in _rects) context.FillRectangle(rect.Offset(origin), brush);
    }

    /// <summary>
    /// The selection over the text drawn already, for a theme with a selection foreground
    /// (<see cref="Theme.SelectionForeground"/>): each of its rectangles filled, covering the text there, and the text
    /// drawn again in <paramref name="foreground"/> within it.
    /// </summary>
    private void DrawSelectedText(DrawingContext context, TextLayout layout, Point origin, TextRange range, Brush fill, Brush foreground)
    {
        _rects.Clear();
        layout.GetSelectionBounds(ToShown(range.Start), ToShown(range.End), _rects);
        foreach (var rect in _rects)
        {
            var shown = rect.Offset(origin);
            using (context.PushClip(shown))
            {
                context.FillRectangle(shown, fill);
                layout.Draw(context, origin, foreground);
            }
        }
    }

    /// <summary>
    /// Underlines a composition: thinly, and thickly under the clause the input method selects in it (the one it
    /// converts), which stays apart from the text on its sides.
    /// </summary>
    private void Underline(DrawingContext context, TextLayout layout, Point origin, TextRange composition, TextRange selection, Brush brush)
    {
        var scale = Window!.LayoutScale;
        var thin = MathF.Max(1, MathF.Round(scale)) / scale;
        var start = Math.Max(selection.Start, composition.Start);
        var end = Math.Min(selection.End, composition.End);
        if (end <= start)
        {
            DrawUnderlines(context, layout, origin, composition, brush, thin);
            return;
        }
        if (start > composition.Start) DrawUnderlines(context, layout, origin, new TextRange(composition.Start, start), brush, thin);
        DrawUnderlines(context, layout, origin, new TextRange(start, end), brush, thin * 2);
        if (end < composition.End) DrawUnderlines(context, layout, origin, new TextRange(end, composition.End), brush, thin);
    }

    private void DrawUnderlines(DrawingContext context, TextLayout layout, Point origin, TextRange range, Brush brush, float thickness)
    {
        _rects.Clear();
        layout.GetSelectionBounds(ToShown(range.Start), ToShown(range.End), _rects);
        for (var i = 0; i < _rects.Count; i++)
        {
            var rect = _rects[i];
            // Runs side by side (kana and kanji, of two fonts) are one line: only the clause's own ends show.
            while (i + 1 < _rects.Count && _rects[i + 1] is var next && next.Y == rect.Y && MathF.Abs(next.X - rect.Right) < 0.01f)
            {
                rect = new Rect(rect.X, rect.Y, next.Right - rect.X, rect.Height);
                i++;
            }
            // A little inside the ends, so that the clauses side by side stay apart.
            var inset = MathF.Min(1, rect.Width / 4);
            context.FillRectangle(new Rect(origin.X + rect.X + inset, origin.Y + rect.Bottom - thickness, rect.Width - inset * 2, thickness), brush);
        }
    }

    /// <summary>The layout of what is shown, made again only when the text, the style or what is shown changed.</summary>
    private TextLayout? Prepare()
    {
        if (Window is not { SetsText: true } window) return null;
        if (_layout is null || _layout.Fonts != window.Fonts)
        {
            _layout = new TextLayout(window.Fonts);
            _placeholderLayout = null;
            _layoutVersion = -1;
        }
        var style = CurrentTextStyle();
        if (_layoutVersion != _buffer.Version || _layoutPassword != _isPassword || !ReferenceEquals(style, _style))
        {
            _style = style;
            _layoutVersion = _buffer.Version;
            _layoutPassword = _isPassword;
            _layout.SetText(_isPassword ? Bullets() : _buffer.Text, style);
        }
        return _layout;
    }

    /// <summary>The layout as it is drawn: wrapped at the content's width (multi-line), or on one line.</summary>
    private TextLayout? ViewLayout()
    {
        if (Prepare() is not { } layout) return null;
        layout.MaxWidth = Wraps ? ContentBounds.Width : float.PositiveInfinity;
        return layout;
    }

    private TextLayout? PlaceholderLayout()
    {
        if (_layout is null || _style is null) return null;
        _placeholderLayout ??= new TextLayout(_layout.Fonts);
        if (!ReferenceEquals(_placeholderShown, _placeholder) || !ReferenceEquals(_placeholderStyle, _style))
        {
            _placeholderShown = _placeholder;
            _placeholderStyle = _style;
            _placeholderLayout.SetText(_placeholder, _style);
        }
        _placeholderLayout.MaxWidth = Wraps ? ContentBounds.Width : float.PositiveInfinity;
        return _placeholderLayout;
    }

    private TextStyle CurrentTextStyle()
    {
        var theme = Theme;
        var font = _font ?? theme.Font;
        var size = ScaleFontSize(float.IsNaN(_fontSize) ? theme.FontSize : _fontSize);
        if (_style is { } style && ReferenceEquals(_styleFont, font) && style.Size == size) return style;
        _styleFont = font;
        return new TextStyle(font, size, "");
    }

    /// <summary>
    /// Where the text can show, in the box's coordinates: inside the border, which cuts off text scrolled past it (a
    /// plain box has none, so all of it). A box that puts something of its own in its padding (a search box's glass)
    /// leaves that out.
    /// </summary>
    private protected virtual Rect TextClip => new Rect(0, 0, Bounds.Width, Bounds.Height).Deflate(new Thickness(_boxStyle == TextBoxStyle.Plain ? 0 : 1));

    /// <summary>
    /// Where the layout's origin is in the box: at the content's top left for multi-line text; for a single line,
    /// centered in the content's height, scrolled, and at the right edge for right-to-left text that fits.
    /// </summary>
    private Point Origin(TextLayout layout)
    {
        var content = ContentBounds;
        if (Wraps) return content.Position;
        var x = layout.Width <= content.Width && layout.Lines[0].IsRightToLeft ? content.Right - layout.Width : content.X - _scrollX;
        var scale = Window?.LayoutScale ?? 1;
        var y = MathF.Round((content.Y + (content.Height - layout.Height) / 2) * scale) / scale;
        return new Point(x, y);
    }

    /// <summary>Scrolls a single line as little as needed to show the caret, and no further than its text goes.</summary>
    private void KeepCaretInView(TextLayout layout)
    {
        var view = ContentBounds.Width;
        if (Wraps || layout.Width <= view)
        {
            _scrollX = 0;
            return;
        }
        // Room for the caret past the text's end.
        const float Room = 1;
        var caret = layout.GetCaretBounds(ToShown(_buffer.Active)).X;
        var scroll = _scrollX;
        if (caret - scroll > view - Room) scroll = caret - view + Room;
        if (caret - scroll < 0) scroll = caret;
        _scrollX = Math.Clamp(scroll, 0, layout.Width + Room - view);
    }

    /// <summary>The caret's rectangle in the view, where the platform's input method places its candidates.</summary>
    private Rect CaretInView(TextLayout layout) =>
        layout.GetCaretBounds(ToShown(_buffer.Active)).Offset(Origin(layout)).Offset(BoundsInWindow.Position);

    /// <summary>Tells the platform when the caret moved on the screen without an edit (layout, scrolling).</summary>
    private void TellGeometry(TextLayout layout)
    {
        var caret = CaretInView(layout);
        if (caret == _toldCaret) return;
        _toldCaret = caret;
        NotifyTextInputChanged(TextInputChanges.Geometry);
    }

    // ---- What is shown in a password box -------------------------------------------------------------------------

    private string Bullets()
    {
        var text = _buffer.Text;
        _graphemeCount = 0;
        for (var i = 0; i < text.Length; i = Graphemes.NextBoundary(text, i))
        {
            if (_graphemeCount + 1 >= _graphemeStarts.Length) Array.Resize(ref _graphemeStarts, _graphemeStarts.Length * 2 + 8);
            _graphemeStarts[_graphemeCount++] = i;
        }
        if (_graphemeCount + 1 > _graphemeStarts.Length) Array.Resize(ref _graphemeStarts, _graphemeCount + 1);
        _graphemeStarts[_graphemeCount] = text.Length;
        return new string(Bullet, _graphemeCount);
    }

    /// <summary>An offset in the text as an offset in what is shown: in a password box, the bullet of its grapheme.</summary>
    private int ToShown(int offset)
    {
        if (!_isPassword) return offset;
        var index = Array.BinarySearch(_graphemeStarts, 0, _graphemeCount + 1, offset);
        return index >= 0 ? index : ~index - 1;
    }

    private TextPosition ToShown(TextPosition position) => position with { Offset = ToShown(position.Offset) };

    /// <summary>An offset in what is shown as an offset in the text.</summary>
    private int FromShown(int offset) => _isPassword ? _graphemeStarts[Math.Clamp(offset, 0, _graphemeCount)] : offset;

    private TextPosition FromShown(TextPosition position) => position with { Offset = FromShown(position.Offset) };

    // ---- Focus and the caret's blink -----------------------------------------------------------------------------

    /// <summary>
    /// Whether the box selects all its text as it takes focus, from Tab or the app moving focus to it, so typing
    /// replaces it: for a search field, or a name edited in place. A press on the box places the caret afterwards,
    /// where it went down; the window coming back leaves the selection as it was.
    /// </summary>
    public bool SelectsAllOnFocus { get; set; }

    internal override void OnFocusAssigned()
    {
        base.OnFocusAssigned();
        if (SelectsAllOnFocus) SelectAll();
    }

    protected internal override void OnGotFocus()
    {
        base.OnGotFocus();
        if (_renderingWindow is null && Window is { } window)
        {
            _renderingWindow = window;
            window.Rendering += _onRendering;
            window.LayoutUpdated += _onLayoutUpdated;
        }
        RestartBlink();
        SpellingFocusChanged(focused: true);
    }

    protected internal override void OnLostFocus()
    {
        base.OnLostFocus();
        // A composition left behind is kept as it stands.
        var told = EndComposition();
        NotifyTextInputChanged(told);
        if (_renderingWindow is { } window)
        {
            window.Rendering -= _onRendering;
            window.LayoutUpdated -= _onLayoutUpdated;
            _renderingWindow = null;
        }
        _selecting = false;
        SpellingFocusChanged(focused: false);
        InvalidateVisual();
    }

    protected override void OnDetached()
    {
        base.OnDetached();
        SpellingDetached();
    }

    private void RestartBlink()
    {
        _caretOn = true;
        _blinkRestart = true;
        InvalidateVisual();
    }

    /// <summary>
    /// At the start of each frame while focused: blinks the caret as the user's setting says
    /// (<see cref="InputSettings.CaretBlink"/>), shown first, asking for the frame of its next change; a caret that
    /// doesn't blink shows steadily and asks for nothing. A changed setting starts the blink again, shown.
    /// </summary>
    private void OnWindowRendering(FrameTiming timing)
    {
        if (_renderingWindow is not { } window) return;
        var blink = window.InputSettingsNow.CaretBlink;
        if (blink != _blink)
        {
            _blink = blink;
            _blinkRestart = true;
        }
        if (_blinkRestart)
        {
            _blinkStart = timing.TargetTime;
            _blinkRestart = false;
        }
        if (blink is not { } times)
        {
            ShowCaret(true);
            return;
        }
        var period = times.Period.Ticks;
        var elapsed = Math.Max(0, (timing.TargetTime - _blinkStart).Ticks);
        var cycleStart = _blinkStart.Ticks + (elapsed / period * period);
        var on = elapsed % period < times.Shown.Ticks;
        ShowCaret(on);
        // Only a caret blinks: a selection, or a read-only box, has none.
        if (_buffer.Selection.IsEmpty && !_isReadOnly)
        {
            window.RequestFrameAt(TimeSpan.FromTicks(on ? cycleStart + times.Shown.Ticks : cycleStart + period));
        }
    }

    /// <summary>Whether the caret is in the shown part of its blink (or doesn't blink): it is drawn if there is one to draw.</summary>
    internal bool IsCaretShown => _caretOn;

    private void ShowCaret(bool on)
    {
        if (on == _caretOn) return;
        _caretOn = on;
        InvalidateVisual();
    }

    /// <summary>
    /// After each frame's layout while focused, when where the caret is drawn is known: scrolls the scrollers around
    /// the box to a caret that moved, and tells the platform of a caret that moved on the screen.
    /// </summary>
    private void OnWindowLayoutUpdated()
    {
        if (ViewLayout() is not { } layout) return;
        if (_revealCaret)
        {
            _revealCaret = false;
            // The caret's line, with the box's padding above and below it, so that the box's edge shows at its ends.
            var caret = layout.GetCaretBounds(ToShown(_buffer.Active)).Offset(Origin(layout));
            var content = ContentBounds;
            Window.ShowInScrollers(this, Rect.FromLTRB(
                caret.X - 1, MathF.Max(0, caret.Y - content.Y), caret.X + 1, MathF.Min(Bounds.Height, caret.Bottom + Bounds.Height - content.Bottom)));
        }
        TellGeometry(layout);
    }

    internal override void AddDetails(ElementDetails details)
    {
        // A password field's text, and where in it the caret is, are the user's secret: neither is read out.
        details.Add("Text", IsPassword ? "(a password, not shown)" : ElementDetails.Quote(Text));
        if (!IsPassword) details.Add("Selection", $"{ElementDetails.Number(Selection.Start)}–{ElementDetails.Number(Selection.End)}");
        details.Add("Placeholder", ElementDetails.Quote(Placeholder));
        details.Add("FontSize", ElementDetails.Number(FontSize));
        details.Add("Multiline", ElementDetails.Bool(IsMultiline));
        details.Add("Password", ElementDetails.Bool(IsPassword));
        details.Add("ReadOnly", ElementDetails.Bool(IsReadOnly));
        details.Add("Invalid", ElementDetails.Bool(IsInvalid));
    }
}

/// <summary>How a <see cref="TextBox"/> draws itself around its text.</summary>
public enum TextBoxStyle
{
    /// <summary>Filled and bordered in the theme's control colors, with a focus ring while it has focus.</summary>
    Standard,

    /// <summary>
    /// Only the text, the placeholder, the selection and the caret, with no padding of its own: text edited in place
    /// (a list item's title), whose surroundings show it can be typed in.
    /// </summary>
    Plain,
}
