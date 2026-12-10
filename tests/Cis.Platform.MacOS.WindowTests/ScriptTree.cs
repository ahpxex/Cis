namespace Cis.Platform.MacOS.WindowTests;

/// <summary>
/// A small accessibility tree for the window tests: a button and a text field side by side, and under them a text area
/// with a link in its text.
/// </summary>
internal sealed class ScriptTree : IAccessibilityTree
{
    public sealed class Node(AccessibilityRole role, string label, Rect bounds) : IAccessibilityNode
    {
        public bool IsAlive { get; set; } = true;
        public AccessibilityRole Role => role;
        public string? Label => label;
        public string? Value { get; set; }
        public AccessibilityStates States { get; set; }
        public AccessibilityActions Actions { get; set; }
        public Rect Bounds => bounds;
        public IAccessibilityNode? Parent { get; private set; }
        public List<Node> Children { get; } = [];
        public int ItemIndex => -1;
        public int ItemCount => -1;

        public int Level => -1;
        public AccessibilityRange? Range => null;
        public IAccessibilityText? Text => null;
        public int Presses { get; private set; }

        public void GetChildren(List<IAccessibilityNode> children) => children.AddRange(Children);

        public Node Add(Node child)
        {
            child.Parent = this;
            Children.Add(child);
            return child;
        }

        public bool Perform(AccessibilityActions action)
        {
            if (!IsAlive || action != AccessibilityActions.Press) return false;
            Presses++;
            return true;
        }
    }

    public Node Button { get; } = new(AccessibilityRole.Button, "Press me", new Rect(20, 40, 80, 24)) { Actions = AccessibilityActions.Press };

    public Node Field { get; } = new(AccessibilityRole.TextField, "Name", new Rect(120, 40, 120, 24)) { Value = "abc", States = AccessibilityStates.Focused };

    public Node Area { get; } = new(AccessibilityRole.TextArea, "Chapter", new Rect(20, 80, 220, 40)) { States = AccessibilityStates.ReadOnly };

    public Node Link { get; }

    public ScriptTree() => Link = Area.Add(new Node(AccessibilityRole.Link, "on to the lamps", new Rect(30, 90, 100, 20)) { Actions = AccessibilityActions.Press });

    public void GetChildren(List<IAccessibilityNode> children)
    {
        children.Add(Button);
        if (Field.IsAlive) children.Add(Field);
        children.Add(Area);
    }

    public IAccessibilityNode? NodeAt(Point point) =>
        Button.Bounds.Contains(point) ? Button
        : Field.IsAlive && Field.Bounds.Contains(point) ? Field
        : Link.Bounds.Contains(point) ? Link
        : Area.Bounds.Contains(point) ? Area
        : null;

    public IAccessibilityNode? Focused => Field.IsAlive ? Field : null;
}
