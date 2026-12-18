using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

public partial class TextBox
{
    private AccessibleText? _accessibleText;

    /// <summary>A text box reads as a field (or an area, multi-line), labeled by its placeholder unless given a label.</summary>
    protected internal override AccessibilityRole? DefaultAccessibilityRole =>
        _isMultiline ? Platform.AccessibilityRole.TextArea : Platform.AccessibilityRole.TextField;

    protected internal override string? DefaultAccessibilityLabel => _placeholder.Length == 0 ? null : _placeholder;

    /// <summary>The text, composed text included; a password's as bullets of the same length.</summary>
    protected internal override string? AccessibilityValue => _isPassword ? new string(Bullet, _buffer.Length) : _buffer.Text;

    protected internal override AccessibilityStates DefaultAccessibilityStates =>
        (_isReadOnly ? AccessibilityStates.ReadOnly : AccessibilityStates.None) | (_isPassword ? AccessibilityStates.Protected : AccessibilityStates.None);

    protected internal override IAccessibilityText? AccessibilityText => _accessibleText ??= new AccessibleText(this);

    /// <summary>An editable box's text can be set by assistive technology (a read-only one's can't).</summary>
    protected internal override AccessibilityActions DefaultAccessibilityActions =>
        _isReadOnly ? AccessibilityActions.None : AccessibilityActions.SetValue;

    /// <summary>Replaces the whole text as one edit, as selecting it all and typing would, the caret after it.</summary>
    protected internal override bool OnAccessibilitySetValue(string value)
    {
        if (_isReadOnly) return false;
        Reactive.Reactive.Batch((this, value), static state => state.Item1.ReplaceAll(state.value));
        return true;
    }

    private void ReplaceAll(string value)
    {
        if (!_isMultiline) value = TextInputOptions.ToSingleLine(value);
        Edit(new TextRange(0, _buffer.Length), value, EditKind.Other);
    }

    /// <summary>The box's text for assistive technology: what text input reads, with the lines the box lays out.</summary>
    private sealed class AccessibleText(TextBox box) : IAccessibilityText
    {
        public int Length => box._buffer.Length;

        public TextRange Selection => box._buffer.Selection;

        public string GetText(TextRange range)
        {
            if (range.End > box._buffer.Length) throw new ArgumentOutOfRangeException(nameof(range), $"{range} lies outside the text of {box._buffer.Length}.");
            return box._client.GetText(range);
        }

        public Rect GetBounds(TextRange range) => box.BoundsInView(range, whole: false);

        public int GetLineAt(int offset)
        {
            if (box.ViewLayout() is not { } layout) return 0;
            var shown = box.ToShown(Math.Clamp(offset, 0, box._buffer.Length));
            var lines = layout.Lines;
            for (var i = 0; i < lines.Length - 1; i++)
            {
                if (shown < lines[i].End) return i;
            }
            return Math.Max(0, lines.Length - 1);
        }

        public TextRange GetLine(int line)
        {
            var lines = box.ViewLayout() is { } layout ? layout.Lines : default;
            if ((uint)line >= (uint)lines.Length)
            {
                if (line == 0) return new TextRange(0, box._buffer.Length);
                throw new ArgumentOutOfRangeException(nameof(line), line, $"The text has {lines.Length} lines.");
            }
            return new TextRange(box.FromShown(lines[line].Start), box.FromShown(lines[line].End));
        }

        public TextRange GetWord(int offset)
        {
            var length = box._buffer.Length;
            if (offset >= length) return new TextRange(length, length);
            // A password's words would tell where its spaces are: it reads as one.
            if (box._isPassword || box.ViewLayout() is not { } layout) return new TextRange(0, length);
            var (start, end) = layout.GetWordRange(new TextPosition(box.ToShown(Math.Max(0, offset))));
            return new TextRange(box.FromShown(start), box.FromShown(end));
        }

        public int? GetOffsetAt(Point point) => box.OffsetInView(point);

        public void SetSelection(TextRange selection) => box._client.SetSelection(selection);
    }
}
