using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// A part that shows or hides what it holds under its heading, as a disclosure triangle does: the heading (a chevron,
/// its <see cref="Header"/> in bold, and what <see cref="HeaderContent"/> holds after it: a count, a rule) and, while
/// <see cref="IsExpanded"/>, its <see cref="Content"/> under it.
/// </summary>
/// <remarks>
/// <para>
/// The heading is one stop for Tab: a press, Space or Enter shows or hides what it holds. Hidden, what it holds stays
/// built and keeps following what it shows, so it is there at once when shown again; the <c>Expander</c> function builds
/// it the first time it shows.
/// </para>
/// <para>
/// The heading reads as a disclosure triangle named by <see cref="Header"/>, expanded or not, which assistive technology
/// presses, expands or collapses; what it holds reads after it.
/// </para>
/// </remarks>
public class Expander : Element
{
    /// <summary>How far what it holds is set in, so that it lines up with the heading's words after the chevron.</summary>
    public const float ContentIndent = HeadingPadding + ChevronSize + Spacing;

    private const float HeadingPadding = 2;
    private const float ChevronSize = 16;
    private const float Spacing = 6;

    private readonly StackPanel _column = new() { Spacing = 6 };
    private readonly Heading _heading;
    private readonly Icon _chevron = new() { Source = Icons.ChevronRight, Size = ChevronSize, VerticalAlignment = Alignment.Center };
    private readonly HeaderText _header = new() { MaxLines = 1, VerticalAlignment = Alignment.Center };
    private readonly Flex _headerContent = new() { Spacing = 6, AlignItems = Alignment.Center };
    private readonly StackPanel _content = new() { Spacing = 8, IsVisible = false, Margin = new Thickness(ContentIndent, 0, 0, 0) };
    private bool _isExpanded;

    public Expander()
    {
        _heading = new Heading(this);
        var row = new Flex { Spacing = Spacing, AlignItems = Alignment.Center };
        row.Add(_chevron);
        row.Add(_header);
        row.SetShrink(_header, 1);
        row.Add(_headerContent);
        row.SetGrow(_headerContent, 1);
        row.SetShrink(_headerContent, 1);
        _heading.Content = row;
        _column.Add(_heading);
        _column.Add(_content);
        AddChild(_column);
    }

    /// <summary>The heading's words, in bold after the chevron; what assistive technology calls it.</summary>
    public string Header
    {
        get => _header.Text;
        set
        {
            if (_header.Text == value) return;
            _header.Text = value;
            _heading.LabelChanged();
        }
    }

    /// <summary>What the heading holds after its words, in a row that takes the rest of its width: a count, a rule to the edge.</summary>
    public Panel HeaderContent => _headerContent;

    /// <summary>What it shows while expanded, in a column under the heading, set in to line up with its words (<see cref="ContentIndent"/>).</summary>
    public Panel Content => _content;

    /// <summary>The heading: pressed, it shows or hides what the expander holds.</summary>
    public Button HeadingButton => _heading;

    /// <summary>Whether what it holds shows. Setting it raises <see cref="ExpandedChanged"/>.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            _content.IsVisible = value;
            _chevron.Source = value ? Icons.ChevronDown : Icons.ChevronRight;
            _heading.StatesChanged();
            ExpandedChanged?.Invoke(value);
        }
    }

    /// <summary>Raised with <see cref="IsExpanded"/> whenever it changes, by the user or not.</summary>
    public event Action<bool>? ExpandedChanged;

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Header", ElementDetails.Quote(Header));
        details.Add("Expanded", ElementDetails.Bool(_isExpanded));
    }

    /// <summary>The heading: a plain button that reads as a disclosure triangle.</summary>
    private sealed class Heading : Button
    {
        private readonly Expander _owner;

        public Heading(Expander owner)
        {
            _owner = owner;
            Style = ButtonStyle.Plain;
        }

        protected override void OnClick()
        {
            _owner.IsExpanded = !_owner._isExpanded;
            base.OnClick();
        }

        public void LabelChanged() => NotifyAccessibilityChanged(AccessibilityChanges.Label);

        public void StatesChanged() => NotifyAccessibilityChanged(AccessibilityChanges.States);

        protected override CornerRadius DefaultCornerRadius => new(Theme.ControlCornerRadius);

        protected override Thickness DefaultPadding => new(HeadingPadding);

        protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Disclosure;

        protected internal override string? DefaultAccessibilityLabel => _owner._header.Text.Length > 0 ? _owner._header.Text : null;

        protected internal override AccessibilityStates DefaultAccessibilityStates =>
            AccessibilityStates.Expandable | (_owner._isExpanded ? AccessibilityStates.Expanded : AccessibilityStates.None);

        protected internal override AccessibilityActions DefaultAccessibilityActions =>
            AccessibilityActions.Press | (_owner._isExpanded ? AccessibilityActions.Collapse : AccessibilityActions.Expand);

        protected internal override bool OnAccessibilityAction(AccessibilityActions action)
        {
            switch (action)
            {
                case AccessibilityActions.Expand when !_owner._isExpanded:
                    _owner.IsExpanded = true;
                    return true;
                case AccessibilityActions.Collapse when _owner._isExpanded:
                    _owner.IsExpanded = false;
                    return true;
                default:
                    return base.OnAccessibilityAction(action);
            }
        }
    }

    /// <summary>The heading's words: semibold.</summary>
    private sealed class HeaderText : Label
    {
        private protected override float DefaultFontWeight(FontDescription font) => 600;
    }
}
