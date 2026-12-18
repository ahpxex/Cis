using Cis.Platform;

namespace Cis.UI;

public sealed partial class FlowDocumentReader
{
    private AccessibleText? _accessibleText;

    /// <summary>
    /// The reader reads as an area of text that can't be edited: all the document's text, not only the page shown,
    /// with the flow's lines (lines of text, and images, rules and tables' rows, each a line).
    /// </summary>
    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.TextArea;

    protected internal override string? AccessibilityValue => _layout?.Document.Text ?? "";

    protected internal override AccessibilityStates DefaultAccessibilityStates => AccessibilityStates.ReadOnly;

    protected internal override IAccessibilityText? AccessibilityText => _accessibleText ??= new AccessibleText(this);

    /// <summary>Paging: assistive technology turns pages, or scrolls a view's height.</summary>
    protected internal override AccessibilityActions DefaultAccessibilityActions =>
        AccessibilityActions.ScrollForward | AccessibilityActions.ScrollBackward;

    protected internal override bool OnAccessibilityAction(AccessibilityActions action)
    {
        var direction = action switch
        {
            AccessibilityActions.ScrollForward => 1,
            AccessibilityActions.ScrollBackward => -1,
            _ => 0,
        };
        if (direction == 0 || _layout is null) return false;
        if (_mode == ReadingMode.Paged) return TurnPage(direction);
        return ScrollPage(direction, MathF.Max(Scroller.LineHeight, _scroller.ViewportSize.Height - (2 * Scroller.LineHeight)));
    }

    /// <summary>The document's text for assistive technology: what text input reads, with the flow's lines.</summary>
    private sealed class AccessibleText(FlowDocumentReader reader) : IAccessibilityText
    {
        public int Length => reader.TextLength;

        public TextRange Selection => reader.Selection;

        public string GetText(TextRange range) => reader._layout?.Document.Text.Substring(range.Start, range.Length) ?? "";

        public Rect GetBounds(TextRange range) => reader.BoundsInView(range, whole: false);

        public int GetLineAt(int offset) => reader._layout?.GetLineIndex(offset) ?? 0;

        public TextRange GetLine(int line)
        {
            if (reader._layout is not { } layout) return default;
            var (start, end) = layout.GetLineRange(line);
            return new TextRange(start, end);
        }

        public TextRange GetWord(int offset)
        {
            var length = reader.TextLength;
            if (offset >= length || reader._layout is not { } layout) return new TextRange(length, length);
            var (start, end) = layout.GetWordRange(Math.Max(0, offset));
            return new TextRange(start, end);
        }

        public int? GetOffsetAt(Point point) => reader.OffsetInView(point);

        public void SetSelection(TextRange selection) =>
            Reactive.Reactive.Batch((reader, selection), static state => state.reader.SelectFromOutside(state.selection));
    }
}
