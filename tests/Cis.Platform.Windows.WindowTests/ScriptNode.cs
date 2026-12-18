namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// A node of the window tests' own accessibility tree, as a control's would be: what it is, its label, states,
/// actions and bounds the script sets, what it was asked to do recorded, a check box ticking and an item selecting
/// themselves when pressed, a slider's number and a text field's text set as asked.
/// </summary>
internal sealed class ScriptNode(ScriptNode? parent, AccessibilityRole role, string? label, Rect bounds) : IAccessibilityNode
{
    private readonly List<ScriptNode> _children = [];
    private bool _alive = true;
    private ScriptText? _text;

    public bool IsAlive => _alive;

    public AccessibilityRole Role => role;

    public string? Label { get; set; } = label;

    public string? Value => _text is not null ? TextValue : Range?.Value.ToString(System.Globalization.CultureInfo.CurrentCulture);

    public string? Help => null;

    public AccessibilityStates States { get; set; }

    public AccessibilityActions Actions { get; set; }

    public Rect Bounds => bounds;

    public IAccessibilityNode? Parent => parent;

    public int ItemIndex { get; set; } = -1;

    public int ItemCount { get; set; } = -1;

    public int Level => -1;

    public int ColumnIndex => -1;

    public int ColumnCount => -1;

    public AccessibilitySortDirection SortDirection => AccessibilitySortDirection.None;

    public AccessibilityRange? Range { get; set; }

    public IAccessibilityText? Text => _text;

    /// <summary>The actions carried out, in order.</summary>
    public List<AccessibilityActions> Performed { get; } = [];

    /// <summary>A text field's text; setting it gives the node a text.</summary>
    public string TextValue
    {
        get => _text?.Value ?? "";
        set => (_text ??= new ScriptText(this)).Value = value;
    }

    public void GetChildren(List<IAccessibilityNode> children)
    {
        if (_alive) children.AddRange(_children);
    }

    public ScriptNode Add(ScriptNode child)
    {
        _children.Add(child);
        return child;
    }

    public void Remove(ScriptNode child)
    {
        _children.Remove(child);
        ItemCount = _children.Count;
    }

    public void Kill() => _alive = false;

    /// <summary>Selects <paramref name="item"/> among the children, the others no longer, and tells the view of each that changed.</summary>
    public void Select(ScriptNode item, IPlatformView? view)
    {
        foreach (var child in _children)
        {
            var selected = child == item;
            if (((child.States & AccessibilityStates.Selected) != 0) == selected) continue;
            child.States = selected ? child.States | AccessibilityStates.Selected : child.States & ~AccessibilityStates.Selected;
            view?.NotifyAccessibilityChanged(child, AccessibilityChanges.States);
        }
    }

    /// <summary>Where the node tells of a change it made itself (a press checking it), as a control tells its window.</summary>
    public Action<ScriptNode, AccessibilityChanges>? Changed { get; set; }

    public bool Perform(AccessibilityActions action)
    {
        if (!_alive || (Actions & action) == 0) return false;
        Performed.Add(action);
        if (action == AccessibilityActions.Press && role == AccessibilityRole.CheckBox)
        {
            States ^= AccessibilityStates.Checked;
            Changed?.Invoke(this, AccessibilityChanges.States);
        }
        if (action == AccessibilityActions.Press && role == AccessibilityRole.ListItem) parent?.Select(this, null);
        return true;
    }

    public bool SetValue(string value)
    {
        if (!_alive || (Actions & AccessibilityActions.SetValue) == 0 || _text is null) return false;
        TextValue = value;
        Changed?.Invoke(this, AccessibilityChanges.Value);
        return true;
    }

    public bool SetValue(double value)
    {
        if (!_alive || (Actions & AccessibilityActions.SetValue) == 0 || Range is not { } range || !double.IsFinite(value)) return false;
        var step = range.SmallChange;
        var on = step > 0 ? range.Minimum + (Math.Round((value - range.Minimum) / step) * step) : value;
        Range = range with { Value = Math.Clamp(on, range.Minimum, range.Maximum) };
        Changed?.Invoke(this, AccessibilityChanges.Value);
        return true;
    }

    /// <summary>A one-line text, each character 8 points wide from the node's left.</summary>
    private sealed class ScriptText(ScriptNode node) : IAccessibilityText
    {
        public const float CharacterWidth = 8;

        public string Value { get; set; } = "";

        public int Length => Value.Length;

        public TextRange Selection { get; private set; }

        public string GetText(TextRange range) => Value[Math.Clamp(range.Start, 0, Length)..Math.Clamp(range.End, 0, Length)];

        public Rect GetBounds(TextRange range) =>
            new(node.Bounds.X + (range.Start * CharacterWidth), node.Bounds.Y, (range.End - range.Start) * CharacterWidth, node.Bounds.Height);

        public int GetLineAt(int offset) => 0;

        public TextRange GetLine(int line) => new(0, Length);

        public TextRange GetWord(int offset)
        {
            if (offset >= Length) return new TextRange(Length, Length);
            static int Kind(char c) => char.IsLetterOrDigit(c) ? 0 : char.IsWhiteSpace(c) ? 1 : 2;
            var kind = Kind(Value[offset]);
            if (kind == 2) return new TextRange(offset, offset + 1);
            var start = offset;
            while (start > 0 && Kind(Value[start - 1]) == kind) start--;
            var end = offset + 1;
            while (end < Length && Kind(Value[end]) == kind) end++;
            return new TextRange(start, end);
        }

        public int? GetOffsetAt(Point point) => node.Bounds.Contains(point)
            ? Math.Clamp((int)MathF.Round((point.X - node.Bounds.X) / CharacterWidth), 0, Length)
            : null;

        public void SetSelection(TextRange selection) => Selection = selection;
    }
}
