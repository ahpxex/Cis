using System.Text;
using Cis.Platform;

namespace Cis.UI;

/// <summary>Words in a document's text that take the reader somewhere when followed: a link in a book's chapter.</summary>
/// <param name="Range">The offsets in the document's text it covers.</param>
/// <param name="Label">
/// What assistive technology reads it as; null for its words, with the description of an image in it read in the
/// image's place.
/// </param>
public readonly record struct TextLink(TextRange Range, string? Label = null);

public sealed partial class FlowDocumentReader
{
    private IReadOnlyList<TextLink> _links = [];
    // The nodes standing for the links, made when assistive technology first reads the reader's children: null until
    // then, and again once they end.
    private List<LinkNode>? _linkNodes;

    /// <summary>
    /// The links in the text, which the app follows: a click on one (a press and release that selected nothing) raises
    /// <see cref="LinkActivated"/> rather than <see cref="TextClicked"/>, and assistive technology reads each as a link
    /// inside the reader, which it can press or scroll to, wherever it is in the document. Ranges that are empty or go
    /// past the text's end are left out; where one link lies inside another, its words follow it. Only links the app
    /// can follow belong here; the reader doesn't draw them, so draw them as links (a color, an underline) with the
    /// document's own paints.
    /// </summary>
    public IReadOnlyList<TextLink> Links
    {
        get => _links;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(value, _links)) return;
            _links = value;
            RetireLinkNodes();
        }
    }

    /// <summary>Raised when the user follows a link in <see cref="Links"/>: clicks it, or presses it with assistive technology.</summary>
    public event Action<TextLink>? LinkActivated;

    /// <summary>
    /// Over a link the reader can follow, the pointing hand; over the rest of the text, which can be selected, and
    /// wherever a selection being dragged out goes, the I-beam; elsewhere (the margins, a picture's surroundings) its
    /// parent's. A cursor of its own (<see cref="Element.Cursor"/>) is shown everywhere but over links.
    /// </summary>
    protected internal override PointerCursor? CursorAt(Point point)
    {
        var offset = CharacterAt(point);
        if (!_selecting && offset >= 0 && _links.Count > 0 && LinkAt(offset) is not null) return PointerCursor.PointingHand;
        return base.CursorAt(point) ?? (_selecting || offset >= 0 ? PointerCursor.Text : null);
    }

    /// <summary>The link the character at <paramref name="offset"/> is in: of links one inside another, the innermost; null for none.</summary>
    private TextLink? LinkAt(int offset)
    {
        TextLink? found = null;
        foreach (var link in _links)
        {
            if (IsInText(link) && Contains(link, offset) && Inside(link, found)) found = link;
        }
        return found;
    }

    private static bool Contains(TextLink link, int offset) => link.Range.Start <= offset && offset < link.Range.End;

    /// <summary>Whether <paramref name="link"/> lies within <paramref name="other"/> (both holding a character): it starts later, or as soon and ends sooner.</summary>
    private static bool Inside(TextLink link, TextLink? other) =>
        other is not { } outer || link.Range.Start > outer.Range.Start || (link.Range.Start == outer.Range.Start && link.Range.End <= outer.Range.End);

    private bool IsInText(TextLink link) => link.Range.Start >= 0 && link.Range.Start < link.Range.End && link.Range.End <= TextLength;

    internal override void CollectOwnAccessibilityNodes(List<IAccessibilityNode> nodes)
    {
        foreach (var node in LinkNodes()) nodes.Add(node);
    }

    internal override IAccessibilityNode? OwnAccessibilityNodeAt(Point point)
    {
        var bounds = BoundsInWindow;
        if (CharacterAt(new Point(point.X - bounds.X, point.Y - bounds.Y)) is not (>= 0 and var offset)) return null;
        LinkNode? found = null;
        foreach (var node in LinkNodes())
        {
            if (Contains(node.Link, offset) && Inside(node.Link, found?.Link)) found = node;
        }
        return found;
    }

    internal override void NotifyOwnAccessibilityNodes(AccessibilityChanges changes)
    {
        if (_linkNodes is not { } nodes || Window is not { } window) return;
        foreach (var node in nodes) window.NotifyOwnAccessibilityChanged(node, changes);
    }

    internal override void OnAccessibilityNodeRetired()
    {
        if (_linkNodes is not { } nodes) return;
        _linkNodes = null;
        foreach (var node in nodes) node.Retire();
    }

    /// <summary>The nodes standing for the links in the text, made on first use; none without a document.</summary>
    private List<LinkNode> LinkNodes()
    {
        if (_linkNodes is { } made) return made;
        made = [];
        if (_layout is not null)
        {
            foreach (var link in _links)
            {
                if (IsInText(link)) made.Add(new LinkNode(this, link));
            }
        }
        return _linkNodes = made;
    }

    /// <summary>
    /// The links or the document changed: the nodes standing for the links end, each told, and the reader's children
    /// change. Nothing to tell while nothing read them.
    /// </summary>
    private void RetireLinkNodes()
    {
        if (_linkNodes is not { } nodes) return;
        _linkNodes = null;
        foreach (var node in nodes)
        {
            node.Retire();
            Window?.NotifyOwnAccessibilityChanged(node, AccessibilityChanges.Removed);
        }
        NotifyAccessibilityChanged(AccessibilityChanges.Children);
    }

    /// <summary>
    /// What a link reads as: its label, or its words with the white space between them made single spaces and the
    /// description of an image in it in the image's place; null when that is nothing.
    /// </summary>
    private string? LinkLabel(TextLink link)
    {
        if (link.Label is { } label) return label;
        if (_layout is not { } layout) return null;
        var document = layout.Document;
        var text = new StringBuilder();
        var space = false;
        for (var i = link.Range.Start; i < link.Range.End; i++)
        {
            var c = document.Text[i];
            if (c == '￼')
            {
                if (document.ImageAt(i) is { Description.Length: > 0 } image)
                {
                    Space();
                    text.Append(image.Description);
                }
            }
            else if (char.IsWhiteSpace(c))
            {
                space = text.Length > 0;
            }
            else if (c != '­')
            {
                // A soft hyphen shows only where a line breaks at it.
                Space();
                text.Append(c);
            }
        }
        return text.Length == 0 ? null : text.ToString();

        void Space()
        {
            if (space) text.Append(' ');
            space = false;
        }
    }

    /// <summary>
    /// A link in the text as assistive technology reads it: a child of the reader's node, where its first line's words
    /// are drawn (beside the pages shown when it is on another), pressed to follow it and scrolled to by turning to its
    /// page or scrolling to its line.
    /// </summary>
    private sealed class LinkNode(FlowDocumentReader reader, TextLink link) : IAccessibilityNode
    {
        private FlowDocumentReader? _reader = reader;
        private string? _label;

        public TextLink Link => link;

        public void Retire() => _reader = null;

        public bool IsAlive => _reader is not null;

        public AccessibilityRole Role => Platform.AccessibilityRole.Link;

        public string? Label => _reader is { } reader ? _label ??= reader.LinkLabel(link) : null;

        public string? Value => null;

        public string? Help => null;

        public AccessibilityStates States => _reader is { IsEffectivelyEnabled: false } ? AccessibilityStates.Disabled : AccessibilityStates.None;

        public AccessibilityActions Actions => _reader is null ? AccessibilityActions.None :
            AccessibilityActions.Press | AccessibilityActions.ScrollIntoView | (Window.ContextMenuOwner(_reader) is null ? AccessibilityActions.None : AccessibilityActions.ShowMenu);

        public Rect Bounds => _reader?.BoundsInView(link.Range, whole: false) ?? default;

        public IAccessibilityNode? Parent => _reader is { Window: { } window } reader ? window.AccessibilityNodeOf(reader) : null;

        public void GetChildren(List<IAccessibilityNode> children) => ArgumentNullException.ThrowIfNull(children);

        public int ItemIndex => -1;

        public int ItemCount => -1;

        public int Level => -1;

        public int ColumnIndex => -1;

        public int ColumnCount => -1;

        public AccessibilitySortDirection SortDirection => AccessibilitySortDirection.None;

        public AccessibilityRange? Range => null;

        public IAccessibilityText? Text => null;

        public bool Perform(AccessibilityActions action)
        {
            if (_reader is not { IsEffectivelyEnabled: true } reader) return false;
            switch (action)
            {
                case AccessibilityActions.Press:
                    reader.LinkActivated?.Invoke(link);
                    return true;
                case AccessibilityActions.ScrollIntoView:
                    reader.BringIntoView(link.Range);
                    return true;
                case AccessibilityActions.ShowMenu:
                    // The reader's menu (as a secondary press on the link shows), below the link's first line.
                    if (reader.Window is not { } window) return false;
                    var bounds = reader.BoundsInView(link.Range, whole: false);
                    return window.ShowContextMenu(reader, new Point(bounds.Left, bounds.Bottom) - reader.BoundsInWindow.TopLeft, highlightFirst: true);
                default:
                    return false;
            }
        }

        /// <summary>A link's words are the book's: nothing sets them.</summary>
        public bool SetValue(string value) => false;

        public bool SetValue(double value) => false;
    }
}
