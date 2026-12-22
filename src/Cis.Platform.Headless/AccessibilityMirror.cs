using System.Text;

namespace Cis.Platform.Headless;

/// <summary>
/// The accessibility tree as a platform that only listens knows it: pulled once, then kept up to date from the
/// handler's notices alone. Compared with a fresh pull, it shows a change the handler forgot to tell, which assistive
/// technology would never see.
/// </summary>
/// <remarks>
/// Each notice is applied as a platform applies it: a changed property is read again, changed children are read again
/// (new nodes in full), a layout change reads every node's bounds again, and a removal forgets the node's whole subtree
/// as the mirror knew it.
/// </remarks>
internal sealed class AccessibilityMirror(IAccessibilityTree tree)
{
    private sealed class Snapshot
    {
        public AccessibilityRole Role;
        public string? Label;
        public string? Help;
        public string? Value;
        public AccessibilityStates States;
        public AccessibilityActions Actions;
        public Rect Bounds;
        public IAccessibilityNode? Parent;
        public int ItemIndex;
        public int ItemCount;
        public int Level;
        public int ColumnIndex;
        public int ColumnCount;
        public AccessibilitySortDirection SortDirection;
        public AccessibilityRange? Range;
        public int TextLength = -1;
        public TextRange Selection;
        public List<IAccessibilityNode> Children = [];
    }

    private readonly Dictionary<IAccessibilityNode, Snapshot> _nodes = new(ReferenceEqualityComparer.Instance);
    private readonly List<(IAccessibilityNode? Node, AccessibilityChanges Changes)> _pending = [];
    private List<IAccessibilityNode> _top = [];
    private IAccessibilityNode? _focused;
    private IAccessibilityNode? _focusedItem;

    /// <summary>How many nodes the mirror knows.</summary>
    public int Count => _nodes.Count;

    /// <summary>Reads the whole tree, as a platform does when assistive technology first asks.</summary>
    public void Pull()
    {
        _nodes.Clear();
        _pending.Clear();
        _top = Children(null);
        foreach (var node in _top) PullNew(node);
        _focused = tree.Focused;
        _focusedItem = tree.FocusedItem;
    }

    /// <summary>Keeps a notice, applied at the next <see cref="Check"/>; throws for one no platform could act on.</summary>
    public void Notify(IAccessibilityNode? node, AccessibilityChanges changes)
    {
        const AccessibilityChanges TreeWide = AccessibilityChanges.Children | AccessibilityChanges.Layout | AccessibilityChanges.Focus;
        if (changes == AccessibilityChanges.None) throw new InvalidOperationException("An accessibility notice must say what changed.");
        if (node is null && (changes & ~TreeWide) != 0)
        {
            throw new InvalidOperationException($"A notice without a node can only be about children, layout or focus, not {changes}.");
        }
        if (node is not null && (changes & AccessibilityChanges.Removed) != 0 && node.IsAlive)
        {
            throw new InvalidOperationException($"A {node.Role} node '{node.Label}' was told removed while still alive.");
        }
        _pending.Add((node, changes));
    }

    /// <summary>Applies the notices since the last check, then compares the mirror with a fresh pull; throws at the first difference.</summary>
    public void Check()
    {
        foreach (var (node, changes) in _pending) Apply(node, changes);
        _pending.Clear();

        // A node that died without a notice stays where the platform thinks it is.
        foreach (var (node, snapshot) in _nodes)
        {
            if (!node.IsAlive) throw new InvalidOperationException($"A {snapshot.Role} node '{snapshot.Label}' died without being told removed.");
        }
        CompareChildren(null, _top, Children(null));
        if (!ReferenceEquals(_focused, tree.Focused)) throw Stale("focus", null, Describe(_focused), Describe(tree.Focused));
        if (!ReferenceEquals(_focusedItem, tree.FocusedItem)) throw Stale("focused item", _focused, Describe(_focusedItem), Describe(tree.FocusedItem));
        if (_focusedItem is not null && !_nodes.ContainsKey(_focusedItem)) throw new InvalidOperationException($"The focused item, {Describe(_focusedItem)}, isn't in the tree.");
    }

    private void Apply(IAccessibilityNode? node, AccessibilityChanges changes)
    {
        if ((changes & AccessibilityChanges.Removed) != 0)
        {
            Forget(node!);
            return;
        }
        // A notice about a node the platform never pulled changes nothing of it: the platform reads the node in full
        // when it first sees it. Nor does one about a node that died since it was given (the platform acts on notices
        // after the fact): a dead node reads as nothing, not as having lost its children, and what the platform knew
        // of it goes with its removal notice.
        var known = node is null || !node.IsAlive ? null : _nodes.GetValueOrDefault(node);
        if ((changes & AccessibilityChanges.Children) != 0 && (node is null || known is not null))
        {
            var children = Children(node);
            if (node is null)
            {
                _top = children;
            }
            else
            {
                known!.Children = children;
                known.ItemCount = node.ItemCount;
                known.ColumnCount = node.ColumnCount;
            }
            foreach (var child in children)
            {
                if (!_nodes.ContainsKey(child)) PullNew(child);
            }
        }
        if (node is not null && known is not null)
        {
            if ((changes & AccessibilityChanges.Label) != 0)
            {
                known.Label = node.Label;
                known.Help = node.Help;
            }
            if ((changes & AccessibilityChanges.Value) != 0)
            {
                known.Value = node.Value;
                known.Range = node.Range;
                known.TextLength = node.Text?.Length ?? -1;
            }
            if ((changes & AccessibilityChanges.States) != 0)
            {
                known.States = (known.States & AccessibilityStates.Focused) | (node.States & ~AccessibilityStates.Focused);
                known.Actions = node.Actions;
                known.Level = node.Level;
                known.ColumnIndex = node.ColumnIndex;
                known.SortDirection = node.SortDirection;
            }
            if ((changes & AccessibilityChanges.Selection) != 0) known.Selection = node.Text?.Selection ?? default;
        }
        if ((changes & AccessibilityChanges.Layout) != 0)
        {
            foreach (var (each, snapshot) in _nodes) snapshot.Bounds = each.Bounds;
        }
        if ((changes & AccessibilityChanges.Focus) != 0)
        {
            if (_focused is not null && _nodes.TryGetValue(_focused, out var before)) before.States &= ~AccessibilityStates.Focused;
            _focused = node;
            _focusedItem = tree.FocusedItem;
            if (node is not null && _nodes.TryGetValue(node, out var now)) now.States = (now.States & ~AccessibilityStates.Focused) | (node.States & AccessibilityStates.Focused);
        }
    }

    /// <summary>Forgets <paramref name="node"/> and its subtree as the mirror knew it.</summary>
    private void Forget(IAccessibilityNode node)
    {
        if (!_nodes.Remove(node, out var snapshot)) return;
        foreach (var child in snapshot.Children) Forget(child);
        if (ReferenceEquals(_focused, node)) _focused = null;
        if (ReferenceEquals(_focusedItem, node)) _focusedItem = null;
    }

    /// <summary>Reads a node the mirror hasn't seen, and the children it hasn't seen.</summary>
    private void PullNew(IAccessibilityNode node)
    {
        var snapshot = Read(node);
        _nodes[node] = snapshot;
        foreach (var child in snapshot.Children)
        {
            if (!_nodes.ContainsKey(child)) PullNew(child);
        }
    }

    private Snapshot Read(IAccessibilityNode node)
    {
        var text = node.Text;
        return new Snapshot
        {
            Role = node.Role,
            Label = node.Label,
            Help = node.Help,
            Value = node.Value,
            States = node.States,
            Actions = node.Actions,
            Bounds = node.Bounds,
            Parent = node.Parent,
            ItemIndex = node.ItemIndex,
            ItemCount = node.ItemCount,
            Level = node.Level,
            ColumnIndex = node.ColumnIndex,
            ColumnCount = node.ColumnCount,
            SortDirection = node.SortDirection,
            Range = node.Range,
            TextLength = text?.Length ?? -1,
            Selection = text?.Selection ?? default,
            Children = Children(node),
        };
    }

    private List<IAccessibilityNode> Children(IAccessibilityNode? node)
    {
        var children = new List<IAccessibilityNode>();
        if (node is null) tree.GetChildren(children);
        else node.GetChildren(children);
        return children;
    }

    private void CompareChildren(IAccessibilityNode? parent, List<IAccessibilityNode> known, List<IAccessibilityNode> actual)
    {
        if (known.Count != actual.Count || !known.SequenceEqual(actual, ReferenceEqualityComparer.Instance))
        {
            throw Stale("children", parent, string.Join(", ", known.Select(Describe)), string.Join(", ", actual.Select(Describe)));
        }
        foreach (var node in actual)
        {
            if (!node.IsAlive) throw new InvalidOperationException($"A dead node is among the children of {Describe(parent)}.");
            if (!ReferenceEquals(node.Parent, parent)) throw new InvalidOperationException($"{Describe(node)} is a child of {Describe(parent)} but names {Describe(node.Parent)} as its parent.");
            var snapshot = _nodes[node];
            var fresh = Read(node);
            Compare(node, "role", snapshot.Role, fresh.Role);
            Compare(node, "label", snapshot.Label, fresh.Label);
            Compare(node, "help", snapshot.Help, fresh.Help);
            Compare(node, "value", snapshot.Value, fresh.Value);
            Compare(node, "states", snapshot.States, fresh.States);
            Compare(node, "actions", snapshot.Actions, fresh.Actions);
            Compare(node, "bounds", snapshot.Bounds, fresh.Bounds);
            Compare(node, "item index", snapshot.ItemIndex, fresh.ItemIndex);
            Compare(node, "item count", snapshot.ItemCount, fresh.ItemCount);
            Compare(node, "level", snapshot.Level, fresh.Level);
            Compare(node, "column index", snapshot.ColumnIndex, fresh.ColumnIndex);
            Compare(node, "column count", snapshot.ColumnCount, fresh.ColumnCount);
            Compare(node, "sort direction", snapshot.SortDirection, fresh.SortDirection);
            Compare(node, "range", snapshot.Range, fresh.Range);
            Compare(node, "text length", snapshot.TextLength, fresh.TextLength);
            Compare(node, "selection", snapshot.Selection, fresh.Selection);
            CompareChildren(node, snapshot.Children, fresh.Children);
        }
    }

    private static void Compare<T>(IAccessibilityNode node, string what, T known, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(known, actual)) throw Stale(what, node, known?.ToString() ?? "null", actual?.ToString() ?? "null");
    }

    private static InvalidOperationException Stale(string what, IAccessibilityNode? node, string known, string actual) =>
        new($"The {what} of {Describe(node)} changed without a notice: assistive technology still has {known}, the tree has {actual}.");

    private static string Describe(IAccessibilityNode? node)
    {
        if (node is null) return "the top level";
        var text = new StringBuilder();
        text.Append(node.Role);
        if (node.Label is { } label) text.Append(" '").Append(label).Append('\'');
        if (node.ItemIndex >= 0) text.Append(" #").Append(node.ItemIndex);
        if (node.Level >= 0) text.Append(" level ").Append(node.Level);
        if (node.ColumnIndex >= 0) text.Append(" column ").Append(node.ColumnIndex);
        return text.ToString();
    }
}
