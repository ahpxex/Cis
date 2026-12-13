using System.Text.Json;

namespace Cis.DevTools;

/// <summary>An element of the app inspected, as its <c>elements</c> command lists it.</summary>
public sealed class ElementNode
{
    private readonly List<ElementNode> _children = new();

    internal ElementNode(long id, string type, string? name, Rect bounds, IReadOnlyList<string> flags, ElementNode? parent, int index,
        bool isPopup = false, long? anchor = null)
    {
        Id = id;
        Type = type;
        Name = name;
        Bounds = bounds;
        Flags = flags;
        Parent = parent;
        Index = index;
        Depth = parent is null ? 0 : parent.Depth + 1;
        Key = id;
        IsPopup = isPopup;
        Anchor = anchor;
    }

    /// <summary>The id the automation channel gave it: while the element lives, it keeps it; it is never used again.</summary>
    public long Id { get; }

    /// <summary>
    /// Its id, boxed once: what tells its row apart from others in the tree shown, across fetches of the tree (keys
    /// compare by value; boxed when the node is made, so the rows scrolling box nothing).
    /// </summary>
    public object Key { get; }

    /// <summary>Its type's name ("Button").</summary>
    public string Type { get; }

    /// <summary>A label's text, or what assistive technology reads it as; null for none.</summary>
    public string? Name { get; }

    /// <summary>Where it is in its window, in logical units.</summary>
    public Rect Bounds { get; }

    /// <summary>
    /// What sets it apart: "hidden", "disabled", "focused", "clips", "scrolled", "modal", "truncated"…; "popup" for the
    /// root of a popup.
    /// </summary>
    public IReadOnlyList<string> Flags { get; }

    public ElementNode? Parent { get; }

    /// <summary>Whether it is the root of a popup.</summary>
    public bool IsPopup { get; }

    /// <summary>For the root of a popup, the id of the element it is shown beside; else null, as for one on the window itself.</summary>
    public long? Anchor { get; }

    /// <summary>Its place among its parent's children; for a root, among the tree's roots (the content first).</summary>
    public int Index { get; }

    /// <summary>How many elements it is in (0 for a root: the window's content, or a popup's).</summary>
    public int Depth { get; }

    public IReadOnlyList<ElementNode> Children => _children;

    public bool Has(string flag) => Flags.Contains(flag);

    internal void Add(ElementNode child) => _children.Add(child);

    /// <summary>
    /// Where it is in the tree: its root's place among the roots, then the place among its parent's children of each
    /// element from the root down. What finds the element that took its place when ids changed (a hot reload builds the
    /// window's content afresh).
    /// </summary>
    public IReadOnlyList<int> Path()
    {
        var path = new List<int>(Depth + 1);
        for (var node = this; node is not null; node = node.Parent) path.Add(node.Index);
        path.Reverse();
        return path;
    }

    public override string ToString() => Name is null ? $"{Type} #{Id}" : $"{Type} \"{Name}\" #{Id}";
}

/// <summary>
/// A window's element tree, as one <c>elements</c> reply gave it: its roots are the window's content and then its open
/// popups, as they opened.
/// </summary>
public sealed class ElementTree
{
    private readonly Dictionary<long, ElementNode> _byId = new();
    private readonly List<ElementNode> _roots = new();

    private ElementTree(long windowId) => WindowId = windowId;

    /// <summary>The window it is the tree of.</summary>
    public long WindowId { get; }

    /// <summary>The window's content; null for a window with none.</summary>
    public ElementNode? Root { get; private set; }

    /// <summary>The window's content, then the roots of its open popups, as they opened.</summary>
    public IReadOnlyList<ElementNode> Roots => _roots;

    /// <summary>How many elements there are.</summary>
    public int Count => _byId.Count;

    /// <summary>The element with <paramref name="id"/>, if it is in the tree.</summary>
    public ElementNode? Find(long id) => _byId.GetValueOrDefault(id);

    /// <summary>
    /// The element at <paramref name="path"/> (<see cref="ElementNode.Path"/>), or the deepest one found on the way
    /// when the tree has fewer children somewhere; null when there is no root in that place.
    /// </summary>
    public ElementNode? FindByPath(IReadOnlyList<int> path)
    {
        if (path.Count == 0 || path[0] >= _roots.Count) return null;
        var node = _roots[path[0]];
        for (var i = 1; i < path.Count; i++)
        {
            if (path[i] >= node.Children.Count) break;
            node = node.Children[path[i]];
        }
        return node;
    }

    /// <summary>The tree in an <c>elements</c> reply for the window <paramref name="windowId"/>.</summary>
    /// <exception cref="FormatException">The reply isn't one.</exception>
    public static ElementTree Read(long windowId, JsonElement reply)
    {
        var tree = new ElementTree(windowId);
        if (!reply.TryGetProperty("elements", out var root)) throw new FormatException("The reply has no \"elements\".");
        if (root.ValueKind == JsonValueKind.Object)
        {
            tree.Root = tree.Read(root, null, 0);
            tree._roots.Add(tree.Root);
        }
        // An app from before popups lists none.
        if (tree.Root is not null && reply.TryGetProperty("popups", out var popups))
        {
            foreach (var popup in popups.EnumerateArray())
            {
                // One on the window itself has a null anchor.
                long? anchor = popup.TryGetProperty("anchor", out var id) && id.ValueKind == JsonValueKind.Number ? id.GetInt64() : null;
                tree._roots.Add(tree.Read(popup.GetProperty("element"), null, tree._roots.Count, isPopup: true, anchor));
            }
        }
        return tree;
    }

    private ElementNode Read(JsonElement json, ElementNode? parent, int index, bool isPopup = false, long? anchor = null)
    {
        var flags = new List<string>();
        if (isPopup) flags.Add("popup");
        if (json.TryGetProperty("flags", out var listed))
        {
            foreach (var flag in listed.EnumerateArray()) flags.Add(flag.GetString() ?? "");
        }
        var node = new ElementNode(
            json.GetProperty("id").GetInt64(),
            json.GetProperty("type").GetString() ?? "",
            json.TryGetProperty("name", out var name) ? name.GetString() : null,
            ReadRect(json.GetProperty("bounds")),
            flags, parent, index, isPopup, anchor);
        _byId[node.Id] = node;
        if (json.TryGetProperty("children", out var children))
        {
            var i = 0;
            foreach (var child in children.EnumerateArray()) node.Add(Read(child, node, i++));
        }
        return node;
    }

    internal static Rect ReadRect(JsonElement json) =>
        new(json[0].GetSingle(), json[1].GetSingle(), json[2].GetSingle(), json[3].GetSingle());
}
