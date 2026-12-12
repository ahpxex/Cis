namespace Cis.Platform.MacOS.WindowTests;

/// <summary>
/// A small accessibility tree for the window tests: a button (with a context menu) and a text field side by side, and under them a text area
/// with a link in its text; beside those a radio group of two radio buttons (the first chosen), and a toolbar holding
/// a toggle button that is in.
/// </summary>
internal sealed class ScriptTree : IAccessibilityTree
{
    public sealed class Node(AccessibilityRole role, string label, Rect bounds) : IAccessibilityNode
    {
        public bool IsAlive { get; set; } = true;
        public AccessibilityRole Role => role;
        public string? Label => label;
        public string? Help { get; set; }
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

        public int MenusShown { get; private set; }

        public void GetChildren(List<IAccessibilityNode> children) => children.AddRange(Children);

        public Node Add(Node child)
        {
            child.Parent = this;
            Children.Add(child);
            return child;
        }

        public bool Perform(AccessibilityActions action)
        {
            if (!IsAlive || (Actions & action) == 0) return false;
            switch (action)
            {
                case AccessibilityActions.Press:
                    Presses++;
                    return true;
                case AccessibilityActions.ShowMenu:
                    MenusShown++;
                    return true;
                default:
                    return false;
            }
        }
    }

    public Node Button { get; } = new(AccessibilityRole.Button, "Press me", new Rect(20, 40, 80, 24))
    {
        Actions = AccessibilityActions.Press | AccessibilityActions.ShowMenu,
        Help = "Presses the button",
    };

    public Node Field { get; } = new(AccessibilityRole.TextField, "Name", new Rect(120, 40, 120, 24)) { Value = "abc", States = AccessibilityStates.Focused };

    public Node Area { get; } = new(AccessibilityRole.TextArea, "Chapter", new Rect(20, 80, 220, 40)) { States = AccessibilityStates.ReadOnly };

    public Node Link { get; }

    public Node Choice { get; } = new(AccessibilityRole.RadioGroup, "View", new Rect(260, 40, 120, 24));

    public Node Grid { get; }

    public Node List { get; }

    public Node Formatting { get; } = new(AccessibilityRole.Toolbar, "Formatting", new Rect(256, 76, 68, 32));

    public Node Bold { get; }

    public ScriptTree()
    {
        Link = Area.Add(new Node(AccessibilityRole.Link, "on to the lamps", new Rect(30, 90, 100, 20)) { Actions = AccessibilityActions.Press });
        Grid = Choice.Add(new Node(AccessibilityRole.RadioButton, "Grid", new Rect(262, 42, 58, 20)) { States = AccessibilityStates.Checked, Actions = AccessibilityActions.Press });
        List = Choice.Add(new Node(AccessibilityRole.RadioButton, "List", new Rect(320, 42, 58, 20)) { Actions = AccessibilityActions.Press });
        Bold = Formatting.Add(new Node(AccessibilityRole.ToggleButton, "Bold", new Rect(260, 80, 60, 24))
        {
            States = AccessibilityStates.Checked,
            Actions = AccessibilityActions.Press,
        });
    }

    public void GetChildren(List<IAccessibilityNode> children)
    {
        children.Add(Button);
        if (Field.IsAlive) children.Add(Field);
        children.Add(Area);
        children.Add(Choice);
        children.Add(Formatting);
    }

    public IAccessibilityNode? NodeAt(Point point) =>
        Button.Bounds.Contains(point) ? Button
        : Field.IsAlive && Field.Bounds.Contains(point) ? Field
        : Link.Bounds.Contains(point) ? Link
        : Area.Bounds.Contains(point) ? Area
        : Grid.Bounds.Contains(point) ? Grid
        : List.Bounds.Contains(point) ? List
        : Choice.Bounds.Contains(point) ? Choice
        : Bold.Bounds.Contains(point) ? Bold
        : Formatting.Bounds.Contains(point) ? Formatting
        : null;

    public IAccessibilityNode? Focused => Field.IsAlive ? Field : null;
}
