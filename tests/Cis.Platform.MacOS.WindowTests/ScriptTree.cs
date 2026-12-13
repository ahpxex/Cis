namespace Cis.Platform.MacOS.WindowTests;

/// <summary>
/// A small accessibility tree for the window tests: a button (with a context menu) and a text field side by side, and under them a text area
/// with a link in its text; beside those a radio group of two radio buttons (the first chosen), and a toolbar holding
/// a toggle button that is in; under all of them a tab group of two tabs (the first chosen) and a disclosure triangle
/// showing what is under it.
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

        /// <summary>How far it was stepped: up one for each increment, down one for each decrement.</summary>
        public int Steps { get; private set; }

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
                case AccessibilityActions.Collapse:
                    States &= ~AccessibilityStates.Expanded;
                    return true;
                case AccessibilityActions.Expand:
                    States |= AccessibilityStates.Expanded;
                    return true;
                case AccessibilityActions.Increment:
                    Steps++;
                    return true;
                case AccessibilityActions.Decrement:
                    Steps--;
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

    public Node Panels { get; } = new(AccessibilityRole.TabGroup, "Panels", new Rect(20, 140, 150, 24));

    public Node Console { get; }

    public Node Events { get; }

    public Node Details { get; } = new(AccessibilityRole.Disclosure, "Details", new Rect(200, 142, 80, 20))
    {
        States = AccessibilityStates.Expandable | AccessibilityStates.Expanded,
        Actions = AccessibilityActions.Press | AccessibilityActions.Expand | AccessibilityActions.Collapse,
    };

    public Node Hour { get; } = new(AccessibilityRole.SpinButton, "Hour", new Rect(300, 142, 30, 20))
    {
        Value = "9",
        Actions = AccessibilityActions.Increment | AccessibilityActions.Decrement,
    };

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
        Console = Panels.Add(new Node(AccessibilityRole.Tab, "Console", new Rect(22, 142, 70, 20)) { States = AccessibilityStates.Selected, Actions = AccessibilityActions.Press });
        Events = Panels.Add(new Node(AccessibilityRole.Tab, "Events", new Rect(94, 142, 70, 20)) { Actions = AccessibilityActions.Press });
    }

    public void GetChildren(List<IAccessibilityNode> children)
    {
        children.Add(Button);
        if (Field.IsAlive) children.Add(Field);
        children.Add(Area);
        children.Add(Choice);
        children.Add(Formatting);
        children.Add(Panels);
        children.Add(Details);
        children.Add(Hour);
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
        : Console.Bounds.Contains(point) ? Console
        : Events.Bounds.Contains(point) ? Events
        : Panels.Bounds.Contains(point) ? Panels
        : Details.Bounds.Contains(point) ? Details
        : Hour.Bounds.Contains(point) ? Hour
        : null;

    public IAccessibilityNode? Focused => Field.IsAlive ? Field : null;
}
