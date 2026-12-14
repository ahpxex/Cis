using System.Globalization;
using System.Numerics;
using System.Text;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// Drives a window as its user would, for tests and automation: finds things by what assistive technology reads them
/// as (their accessibility labels and roles), and turns clicks, drags, typing, keys and scrolling into input sent
/// through the window's view (<see cref="IViewInput"/>), so it takes the path the platform's own input takes. The mouse
/// over a popup on a window of its own (<see cref="Popup.IsOnOwnWindow"/>) goes to that window's view, as the system's
/// does; points are the window's all the same.
/// </summary>
/// <remarks>
/// <para>
/// It waits for nothing. Each step sends its input and returns; whoever runs the driver lets the window produce frames
/// between steps (a test's harness does it at once on the headless platform, the automation channel waits for the
/// window to be idle). What a step finds is the tree as the last frame left it.
/// </para>
/// <para>
/// Reading the tree makes the window build its accessibility nodes, which it otherwise builds only for assistive
/// technology. Use it on the UI thread.
/// </para>
/// </remarks>
public sealed class WindowDriver
{
    public WindowDriver(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        Window = window;
    }

    public Window Window { get; }

    private IViewInput Input => Window.View switch
    {
        IViewInput input => input,
        null => throw new InvalidOperationException("The window isn't open."),
        _ => throw new InvalidOperationException("The window's platform doesn't take input sent for automation (its view isn't an IViewInput)."),
    };

    // The mouse buttons held down, and the popup's window the press went to (null for the window's view): the rest of
    // the press goes there, as the system sends it to the window pressed, wherever the mouse goes.
    private PointerButtons _buttons;
    private PopupSurface? _pressedOn;

    /// <summary>
    /// The view the mouse at <paramref name="point"/> (in the window's coordinates) is over, and the point in it: a popup
    /// on a window of its own (<see cref="Popup.IsOnOwnWindow"/>) where one is there, else the window's; while a button
    /// is held, the view pressed.
    /// </summary>
    private (IViewInput Input, Point Point) ViewAt(Point point)
    {
        var surface = _buttons != PointerButtons.None ? _pressedOn : Window.SurfaceAt(point);
        // A popup's window that closed takes nothing more (one kept for another popup still takes the rest of a press).
        return surface is { View: IViewInput input } ? (input, point - surface.Area.TopLeft) : (Input, point);
    }

    // ---- Reading ---------------------------------------------------------------------------------------------

    /// <summary>Every node in the window's accessibility tree, parents before their children, in reading order.</summary>
    public List<IAccessibilityNode> Nodes()
    {
        var nodes = new List<IAccessibilityNode>();
        if (((IViewHandler)Window).Accessibility is not { } tree) return nodes;
        var top = new List<IAccessibilityNode>();
        tree.GetChildren(top);
        foreach (var node in top) Walk(node, nodes);
        return nodes;
    }

    private static void Walk(IAccessibilityNode node, List<IAccessibilityNode> nodes)
    {
        nodes.Add(node);
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        foreach (var child in children) Walk(child, nodes);
    }

    /// <summary>The nodes read as <paramref name="label"/> (any, if null) with <paramref name="role"/> (any, if null), in reading order.</summary>
    public List<IAccessibilityNode> FindAll(string? label = null, AccessibilityRole? role = null) => FindAll(NodeQuery.For(label, role));

    /// <summary>The nodes <paramref name="query"/> accepts, in reading order.</summary>
    public List<IAccessibilityNode> FindAll(NodeQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Nodes().Where(query.Accepts).ToList();
    }

    /// <summary>The one node read as <paramref name="label"/>, with <paramref name="role"/> if given.</summary>
    /// <exception cref="InvalidOperationException">None is, or more than one is; the message says what is close and what the window has (see <see cref="Find(NodeQuery)"/>).</exception>
    public IAccessibilityNode Find(string label, AccessibilityRole? role = null)
    {
        ArgumentNullException.ThrowIfNull(label);
        return Find(NodeQuery.For(label, role));
    }

    /// <summary>The one node <paramref name="query"/> accepts.</summary>
    /// <exception cref="InvalidOperationException">
    /// None is, or more than one is. For none, the message lists the nodes close to it with how each differs
    /// (<see cref="NodeQuery.Near"/>), then the window's tree; for several, each of them.
    /// </exception>
    public IAccessibilityNode Find(NodeQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var nodes = Nodes();
        var found = nodes.Where(query.Accepts).ToList();
        return found.Count == 1 ? found[0] : throw new InvalidOperationException(DescribeSearch(query, found, nodes));
    }

    /// <summary>
    /// Why a search for one node found <paramref name="found"/> rather than one: none, with the nodes close to it
    /// (among <paramref name="nodes"/>, the window's) and the window's tree; or several, each of them.
    /// </summary>
    public string DescribeSearch(NodeQuery query, IReadOnlyList<IAccessibilityNode> found, IReadOnlyList<IAccessibilityNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(found);
        ArgumentNullException.ThrowIfNull(nodes);
        if (found.Count > 0)
        {
            return string.Create(CultureInfo.InvariantCulture,
                $"{found.Count} nodes in the window are {query}:\n  {string.Join("\n  ", found.Select(DescribeNode))}");
        }
        var near = query.Near(nodes);
        return $"Nothing in the window is {query}.{(near.Count > 0 ? $"\nClose to it:\n  {string.Join("\n  ", near)}" : "")}{DescribeModal()}\nThe window has:\n{DescribeTree()}";
    }

    /// <summary>
    /// When a modal element is open (<see cref="Window.ActiveModal"/>: a dialog, a popover that took the keyboard, a
    /// menu), a line saying so: the tree is what is in it, and nothing behind it can be found, pointed at or given the
    /// keyboard until it closes. Empty when none is.
    /// </summary>
    public string DescribeModal()
    {
        if (Window.ActiveModal is not { } modal) return "";
        var name = modal.AccessibilityLabel is { Length: > 0 } label ? $"{modal.GetType().Name} \"{label}\"" : modal.GetType().Name;
        return $"\nA modal {name} is open: only what is in it can be reached, and the rest of the window is behind it until it closes (Escape, or a button of its own).";
    }

    /// <summary>The one node <paramref name="match"/> accepts, described as <paramref name="sought"/> in the error if there isn't one.</summary>
    /// <exception cref="InvalidOperationException">None matches, or more than one does; the message lists what the window has.</exception>
    public IAccessibilityNode Find(Func<IAccessibilityNode, bool> match, string sought)
    {
        ArgumentNullException.ThrowIfNull(match);
        var nodes = Nodes();
        IAccessibilityNode? found = null;
        var count = 0;
        foreach (var node in nodes)
        {
            if (!match(node)) continue;
            found ??= node;
            count++;
        }
        if (count == 1) return found!;
        throw new InvalidOperationException(
            $"{(count == 0 ? "Nothing" : $"{count} nodes")} in the window {(count == 0 ? "is" : "are")} {sought}. It has:\n{Describe(nodes)}");
    }

    /// <summary>The node read as <paramref name="label"/>, with <paramref name="role"/> if given, or null if there is none.</summary>
    /// <exception cref="InvalidOperationException">More than one is.</exception>
    public IAccessibilityNode? TryFind(string label, AccessibilityRole? role = null)
    {
        ArgumentNullException.ThrowIfNull(label);
        var query = NodeQuery.For(label, role);
        var nodes = Nodes();
        var all = nodes.Where(query.Accepts).ToList();
        return all.Count switch
        {
            0 => null,
            1 => all[0],
            _ => throw new InvalidOperationException(DescribeSearch(query, all, nodes)),
        };
    }

    /// <summary>Whether a node is read as <paramref name="label"/>, with <paramref name="role"/> if given.</summary>
    public bool Has(string label, AccessibilityRole? role = null)
    {
        ArgumentNullException.ThrowIfNull(label);
        var query = NodeQuery.For(label, role);
        return Nodes().Any(query.Accepts);
    }

    /// <summary>The labels of the nodes with <paramref name="role"/>, in reading order.</summary>
    public List<string?> Labels(AccessibilityRole role) => [.. Nodes().Where(node => node.Role == role).Select(node => node.Label)];

    /// <summary>The node that has keyboard focus, or null.</summary>
    public IAccessibilityNode? Focused() => ((IViewHandler)Window).Accessibility?.Focused;

    /// <summary>
    /// The window's accessibility tree as text, one node a line, indented by depth: its role, the label in quotes, the
    /// value after "=" (its first 80 characters, with how many there are when it has more), a range's value and limits,
    /// its states in brackets, and its bounds (logical units, in the window); line breaks in the words are written
    /// <c>\n</c>, so each node keeps to its line. A password's value is bullets, as assistive technology reads it. While
    /// a modal element is open the tree is what is in it, as assistive technology reads it (<see cref="DescribeModal"/>).
    /// </summary>
    public string DescribeTree()
    {
        var text = new StringBuilder();
        if (((IViewHandler)Window).Accessibility is { } tree)
        {
            var top = new List<IAccessibilityNode>();
            tree.GetChildren(top);
            foreach (var node in top) DescribeTree(node, 0, text);
        }
        return text.Length == 0 ? "(no accessibility nodes)\n" : text.ToString();
    }

    private static void DescribeTree(IAccessibilityNode node, int depth, StringBuilder text)
    {
        text.Append(' ', depth * 2);
        DescribeNode(node, text);
        text.Append('\n');
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        foreach (var child in children) DescribeTree(child, depth + 1, text);
    }

    /// <summary>One node on a line, as <see cref="DescribeTree()"/> writes it (without the indent and line break).</summary>
    public static string DescribeNode(IAccessibilityNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var text = new StringBuilder();
        DescribeNode(node, text);
        return text.ToString();
    }

    private static void DescribeNode(IAccessibilityNode node, StringBuilder text)
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        text.Append(node.Role);
        if (node.Label is { } label) AppendQuoted(text.Append(' '), label, int.MaxValue);
        if (node.Value is { Length: > 0 } value) AppendValue(text.Append(" = "), value, 0);
        if (node.Help is { } help) AppendQuoted(text.Append(" (help "), help, int.MaxValue).Append(')');
        if (node.Range is { } range) text.Append(invariant, $" ({range.Value:0.###} in {range.Minimum:0.###}…{range.Maximum:0.###})");
        if (node.ItemCount > 0) text.Append(invariant, $" ({node.ItemCount} item{(node.ItemCount == 1 ? "" : "s")})");
        if (node.ItemIndex >= 0) text.Append(invariant, $" (item {node.ItemIndex})");
        if (node.Level >= 0) text.Append(invariant, $" (level {node.Level})");
        var flags = new List<string>();
        foreach (var state in (ReadOnlySpan<AccessibilityStates>)[AccessibilityStates.Disabled, AccessibilityStates.Focused, AccessibilityStates.ReadOnly,
            AccessibilityStates.Protected, AccessibilityStates.Checked, AccessibilityStates.Selected])
        {
            if ((node.States & state) != 0) flags.Add(state.ToString().ToLowerInvariant());
        }
        if ((node.States & AccessibilityStates.Expandable) != 0) flags.Add((node.States & AccessibilityStates.Expanded) != 0 ? "expanded" : "collapsed");
        if (flags.Count > 0) text.Append(" [").AppendJoin(", ", flags).Append(']');
        var b = node.Bounds;
        text.Append(invariant, $" ({b.X:0.##},{b.Y:0.##} {b.Width:0.##}×{b.Height:0.##})");
    }

    /// <summary>
    /// How much of a value a description shows: a text area's value is all its text (a chapter, a document), and the
    /// tree is for finding things in; the whole is the node's <see cref="IAccessibilityNode.Value"/>.
    /// </summary>
    public const int ValueShown = 80;

    /// <summary>
    /// <paramref name="value"/> as a description shows it: in quotes on one line (line breaks written as <c>\n</c>),
    /// and if long, the <see cref="ValueShown"/> characters from <paramref name="from"/> with an ellipsis where it goes
    /// on, then how long it is.
    /// </summary>
    /// <param name="value">A node's value, or any text a description quotes.</param>
    /// <param name="from">Where in it to start showing it, for the part of a long value that matters (where it differs from what was expected).</param>
    public static string DescribeValue(string value, int from = 0)
    {
        ArgumentNullException.ThrowIfNull(value);
        return AppendValue(new StringBuilder(), value, from).ToString();
    }

    private static StringBuilder AppendValue(StringBuilder text, string value, int from)
    {
        if (value.Length <= ValueShown) return AppendQuoted(text, value, ValueShown);
        from = Math.Clamp(from, 0, Math.Max(0, value.Length - ValueShown));
        if (from > 0) text.Append('…');
        AppendQuoted(text, value[from..], ValueShown);
        return text.Append(System.Globalization.CultureInfo.InvariantCulture, $" ({value.Length} characters)");
    }

    /// <summary>
    /// <paramref name="words"/> in quotes on one line, its line breaks and tabs written as <c>\n</c> and <c>\t</c> (as
    /// a C# string writes them), cut short with an ellipsis after <paramref name="most"/> characters.
    /// </summary>
    private static StringBuilder AppendQuoted(StringBuilder text, string words, int most)
    {
        text.Append('"');
        var shown = Math.Min(words.Length, most);
        for (var i = 0; i < shown; i++)
        {
            _ = words[i] switch
            {
                '\n' => text.Append("\\n"),
                '\r' => text.Append("\\r"),
                '\t' => text.Append("\\t"),
                var c => text.Append(c),
            };
        }
        if (shown < words.Length) text.Append('…');
        return text.Append('"');
    }

    /// <summary>The nodes, one a line: role, label, value, help and bounds.</summary>
    private static string Describe(List<IAccessibilityNode> nodes)
    {
        if (nodes.Count == 0) return "  (no accessibility nodes)";
        var text = new StringBuilder();
        foreach (var node in nodes)
        {
            text.Append("  ");
            DescribeNode(node, text);
            text.Append('\n');
        }
        return text.ToString();
    }

    // ---- The mouse -------------------------------------------------------------------------------------------

    /// <summary>
    /// Moves the mouse to <paramref name="point"/> (the window's logical coordinates), with whatever buttons are down.
    /// Over a popup on a window of its own, that window gets it, as from the system; its point there is the window's.
    /// </summary>
    public void MoveTo(Point point, KeyModifiers modifiers = KeyModifiers.None)
    {
        var (input, at) = ViewAt(point);
        input.SendMouse(PointerEventKind.Move, at, PointerButtons.None, modifiers, 0);
    }

    /// <summary>
    /// Presses <paramref name="button"/> at <paramref name="point"/>; <paramref name="clickCount"/> 2 makes it a double
    /// click's second press. A primary press gives the window the keyboard first if it hasn't it, as a click on a window
    /// makes it the one with the keyboard (<see cref="IViewInput.TakeFocus"/>: without bringing it forward), so that
    /// what the press focuses shows it has focus as it would for the user. A window that closes as it gets the keyboard
    /// (an app's handler closing it) gets no press, as the user's press reaches nothing there.
    /// </summary>
    public void Down(Point point, PointerButtons button = PointerButtons.Primary, KeyModifiers modifiers = KeyModifiers.None, int clickCount = 1)
    {
        // The window's view takes the keyboard, a press on a popup's window too: that never does.
        if (button == PointerButtons.Primary && Input.Focus == InputFocus.None)
        {
            _ = Input.TakeFocus();
            if (!Window.IsOpen) return;
        }
        if (_buttons == PointerButtons.None) _pressedOn = Window.SurfaceAt(point);
        var (input, at) = ViewAt(point);
        _buttons |= button;
        input.SendMouse(PointerEventKind.Down, at, button, modifiers, clickCount);
    }

    /// <summary>Releases <paramref name="button"/> at <paramref name="point"/>.</summary>
    public void Up(Point point, PointerButtons button = PointerButtons.Primary, KeyModifiers modifiers = KeyModifiers.None, int clickCount = 1)
    {
        var (input, at) = ViewAt(point);
        _buttons &= ~button;
        if (_buttons == PointerButtons.None) _pressedOn = null;
        input.SendMouse(PointerEventKind.Up, at, button, modifiers, clickCount);
    }

    /// <summary>
    /// Presses and releases at <paramref name="point"/>, without moving there first; <paramref name="clickCount"/> 2
    /// makes it a double click's second click. A window the press closes gets no release.
    /// </summary>
    public void Click(Point point, KeyModifiers modifiers = KeyModifiers.None, int clickCount = 1, PointerButtons button = PointerButtons.Primary)
    {
        Down(point, button, modifiers, clickCount);
        if (Window.IsOpen) Up(point, button, modifiers, clickCount);
    }

    /// <summary>
    /// The middle of <paramref name="node"/>, where the mouse goes to it, once it is known to be the node there (or one
    /// inside it): input meant for a node never lands on something else.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The node is gone, or something else is at its middle: it is out of sight (scrolled away, on a page not shown,
    /// outside the window) or covered.
    /// </exception>
    public Point PointOn(IAccessibilityNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!node.IsAlive) throw new InvalidOperationException($"{DescribeNode(node)} is gone; find it again.");
        var center = node.Bounds.Center;
        var there = ((IViewHandler)Window).Accessibility?.NodeAt(center);
        for (var each = there; each is not null; each = each.Parent)
        {
            if (ReferenceEquals(each, node)) return center;
        }
        throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
            $"{DescribeNode(node)} is not what is at its middle, ({center.X:0.#}, {center.Y:0.#}): {(there is null ? "nothing is" : $"{DescribeNode(there)} is")}. ") +
            "It is out of sight or covered; bring it into view first (its ScrollIntoView action).");
    }

    /// <summary>Moves to the middle of <paramref name="node"/> and clicks there, as a user with a mouse does.</summary>
    /// <exception cref="InvalidOperationException">The node isn't what is at its middle (see <see cref="PointOn"/>).</exception>
    public void Click(IAccessibilityNode node, KeyModifiers modifiers = KeyModifiers.None, int clickCount = 1, PointerButtons button = PointerButtons.Primary)
    {
        var center = PointOn(node);
        MoveTo(center, modifiers);
        if (Window.IsOpen) Click(center, modifiers, clickCount, button);
    }

    /// <summary>Moves to the middle of the node read as <paramref name="label"/> and clicks there.</summary>
    public void Click(string label, AccessibilityRole? role = null, KeyModifiers modifiers = KeyModifiers.None) =>
        Click(Find(label, role), modifiers);

    /// <summary>Moves to the middle of <paramref name="node"/> and clicks there twice, the second click counted as a double click's.</summary>
    public void DoubleClick(IAccessibilityNode node, KeyModifiers modifiers = KeyModifiers.None)
    {
        var center = PointOn(node);
        Click(node, modifiers, 1);
        if (Window.IsOpen) Click(center, modifiers, 2);
    }

    /// <summary>Moves to the middle of the node read as <paramref name="label"/> and double-clicks there.</summary>
    public void DoubleClick(string label, AccessibilityRole? role = null) => DoubleClick(Find(label, role));

    /// <summary>
    /// Presses at <paramref name="from"/>, moves to <paramref name="to"/> in <paramref name="steps"/> even steps with
    /// the button down, and releases there.
    /// </summary>
    public void Drag(Point from, Point to, int steps = 8, KeyModifiers modifiers = KeyModifiers.None)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(steps, 1);
        MoveTo(from, modifiers);
        Down(from, modifiers: modifiers);
        for (var i = 1; i <= steps && Window.IsOpen; i++)
        {
            var t = (float)i / steps;
            MoveTo(new Point(from.X + ((to.X - from.X) * t), from.Y + ((to.Y - from.Y) * t)), modifiers);
        }
        if (Window.IsOpen) Up(to, modifiers: modifiers);
    }

    /// <summary>Scrolls by (<paramref name="dx"/>, <paramref name="dy"/>) with the pointer at <paramref name="point"/>, as a wheel does.</summary>
    public void Scroll(Point point, float dx, float dy, ScrollUnit unit = ScrollUnit.Logical, KeyModifiers modifiers = KeyModifiers.None)
    {
        // A wheel scrolls what the pointer is over, a button held or not.
        var (input, at) = Window.SurfaceAt(point) is { View: IViewInput over } surface ? (over, point - surface.Area.TopLeft) : (Input, point);
        input.SendScroll(at, new Vector2(dx, dy), unit, modifiers);
    }

    /// <summary>Scrolls by <paramref name="dy"/> with the pointer over the middle of <paramref name="node"/>.</summary>
    /// <exception cref="InvalidOperationException">The node isn't what is at its middle (see <see cref="PointOn"/>).</exception>
    public void Scroll(IAccessibilityNode node, float dy, ScrollUnit unit = ScrollUnit.Logical) => Scroll(PointOn(node), 0, dy, unit);

    // ---- The keyboard ----------------------------------------------------------------------------------------

    /// <summary>
    /// Presses and releases <paramref name="key"/>; returns whether the key down was used. A window the press closes,
    /// or leaves without the keyboard, gets no release, as a real one gets no key events then.
    /// </summary>
    public bool Press(Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var used = Input.SendKey(KeyEventKind.Down, key, modifiers);
        if (Window.IsOpen && Window.HasFocus) Input.SendKey(KeyEventKind.Up, key, modifiers);
        return used;
    }

    /// <summary>
    /// Presses <paramref name="key"/> with the platform's shortcut modifier (Command on the Mac, Control elsewhere) and
    /// <paramref name="others"/>.
    /// </summary>
    public bool PressShortcut(Key key, KeyModifiers others = KeyModifiers.None) => Press(key, Window.KeyBindings.ShortcutModifier() | others);

    /// <summary>Types <paramref name="text"/> into what has focus, as an input method commits it, replacing the selection.</summary>
    public void Type(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Input.SendText(text);
    }

    /// <summary>Replaces all the focused field's text with <paramref name="text"/>: selects all with the shortcut, then types.</summary>
    public void Retype(string text)
    {
        PressShortcut(Key.A);
        Type(text);
    }
}
