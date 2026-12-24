namespace Cis.Platform.MacOS.WindowTests;

/// <summary>
/// A small accessibility tree for the window tests: a button (with a context menu) and a text field side by side, and under them a text area
/// with a link in its text; beside those a radio group of two radio buttons (the first chosen), and a toolbar holding
/// a toggle button that is in; under all of them a tab group of two tabs (the first chosen) and a disclosure triangle
/// showing what is under it; last a table of files, sorted by name, with one row made of the two it has.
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
        public int ItemIndex { get; init; } = -1;
        public int ItemCount { get; init; } = -1;

        public int Level => -1;
        public int ColumnIndex { get; init; } = -1;
        public int ColumnCount { get; init; } = -1;
        public AccessibilitySortDirection SortDirection { get; init; }
        public AccessibilityRange? Range => null;
        public IAccessibilityText? Text => null;
        public IWebView? WebView { get; init; }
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

        /// <summary>The last value set, a string or a number; null for none.</summary>
        public object? Set { get; private set; }

        public bool SetValue(string value) => Record(value);

        public bool SetValue(double value) => Record(value);

        private bool Record(object value)
        {
            if (!IsAlive || (Actions & AccessibilityActions.SetValue) == 0) return false;
            Set = value;
            return true;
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

    public Node Files { get; } = new(AccessibilityRole.Table, "Files", new Rect(20, 180, 300, 70)) { ItemCount = 2, ColumnCount = 2 };

    public Node NameHeader { get; }

    public Node SizeHeader { get; }

    public Node Row { get; }

    public Node SizeCell { get; }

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
        NameHeader = Files.Add(new Node(AccessibilityRole.ColumnHeader, "Name", new Rect(20, 180, 200, 24))
        {
            ColumnIndex = 0,
            SortDirection = AccessibilitySortDirection.Ascending,
            Actions = AccessibilityActions.Press,
        });
        SizeHeader = Files.Add(new Node(AccessibilityRole.ColumnHeader, "Size", new Rect(220, 180, 100, 24)) { ColumnIndex = 1, Actions = AccessibilityActions.Press });
        Row = Files.Add(new Node(AccessibilityRole.TableRow, "", new Rect(20, 204, 300, 24)) { ItemIndex = 1, States = AccessibilityStates.Selected });
        var nameCell = Row.Add(new Node(AccessibilityRole.Cell, "", new Rect(20, 204, 200, 24)) { ColumnIndex = 0 });
        nameCell.Add(new Node(AccessibilityRole.Text, "Notes.txt", new Rect(28, 208, 80, 16)));
        SizeCell = Row.Add(new Node(AccessibilityRole.Cell, "", new Rect(220, 204, 100, 24)) { ColumnIndex = 1 });
        SizeCell.Add(new Node(AccessibilityRole.Text, "4 KB", new Rect(228, 208, 40, 16)));
    }

    private readonly Node? _only;

    /// <summary>A tree of <paramref name="only"/> alone.</summary>
    public ScriptTree(Node only)
        : this() => _only = only;

    public void GetChildren(List<IAccessibilityNode> children)
    {
        if (_only is not null)
        {
            children.Add(_only);
            return;
        }
        children.Add(Button);
        if (Field.IsAlive) children.Add(Field);
        children.Add(Area);
        children.Add(Choice);
        children.Add(Formatting);
        children.Add(Panels);
        children.Add(Details);
        children.Add(Hour);
        children.Add(Files);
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
        : SizeCell.Bounds.Contains(point) ? SizeCell
        : Files.Bounds.Contains(point) ? Files
        : null;

    public IAccessibilityNode? Focused => Field.IsAlive ? Field : null;

    public IAccessibilityNode? FocusedItem => null;
}
