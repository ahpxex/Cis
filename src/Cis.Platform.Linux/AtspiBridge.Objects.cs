using System.Globalization;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>An object the application exports on the accessibility bus.</summary>
internal abstract class AtspiObject(string path, long id)
{
    public string Path { get; } = path;

    /// <summary>The number in <see cref="Path"/>; 0 for the root.</summary>
    public long Id { get; } = id;

    /// <summary>The children as assistive technology was last told them, for telling what changed; null until it read them.</summary>
    public List<IAccessibilityNode>? ToldChildren { get; set; }
}

/// <summary>The application's root, <see cref="Atspi.RootPath"/>: the windows are its children.</summary>
internal sealed class AtspiRootObject() : AtspiObject(Atspi.RootPath, 0)
{
    /// <summary>The windows as assistive technology was last told them; null until it read them.</summary>
    public List<AtspiWindowObject>? ToldWindows { get; set; }
}

/// <summary>A window's frame: the top-level nodes of its tree are its children.</summary>
internal sealed class AtspiWindowObject(string path, long id, IAtspiWindow window) : AtspiObject(path, id)
{
    public IAtspiWindow Window { get; } = window;

    /// <summary>The objects of the window's nodes assistive technology met.</summary>
    public Dictionary<IAccessibilityNode, AtspiNodeObject> Nodes { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether assistive technology read the window's tree, from when on the handler tells its changes.</summary>
    public bool TreeRead { get; set; }

    /// <summary>The object last told focused, until told it isn't.</summary>
    public AtspiNodeObject? Focused { get; set; }

    /// <summary>The frame's states as last told.</summary>
    public ulong WasStates { get; set; }

    public Rect WasBounds { get; set; }
}

/// <summary>A node of a window's tree that assistive technology met.</summary>
internal sealed class AtspiNodeObject(string path, long id, AtspiWindowObject window, IAccessibilityNode node, AtspiText? text) : AtspiObject(path, id)
{
    public IAccessibilityNode Node { get; } = node;

    public AtspiWindowObject Window { get; } = window;

    /// <summary>The node's text as AT-SPI reads it: an editable's, a label's, a pop-up button's choice; null for none.</summary>
    public AtspiText? Text { get; } = text;

    public AtspiRole WasRole { get; set; }

    /// <summary>The states as last told, but focus and showing (<see cref="AtspiRoles.ElsewhereStates"/>).</summary>
    public ulong WasStates { get; set; }

    public bool WasShowing { get; set; }

    public string WasName { get; set; } = "";

    public string WasDescription { get; set; } = "";

    /// <summary>The text's selection as last told, in UTF-16 offsets.</summary>
    public TextRange WasSelection { get; set; }

    public Rect WasBounds { get; set; }
}

// The objects: made as assistive technology meets them, found by their paths, forgotten as they die.
internal sealed partial class AtspiBridge
{
    private const string ObjectsPrefix = Atspi.ObjectsPath + "/";

    private readonly AtspiRootObject _root;
    private readonly ObjectTree _tree;
    private readonly Interfaces _interfaces;
    private readonly Dictionary<long, AtspiObject> _objects = [];
    private readonly Dictionary<IAtspiWindow, AtspiWindowObject> _windows = new(ReferenceEqualityComparer.Instance);
    private readonly List<AtspiNodeObject> _dead = [];
    private long _lastId;

    internal AtspiRootObject Root => _root;

    /// <summary>
    /// The live object at <paramref name="path"/>, or null: none was made there, its node died, its window closed, or
    /// the application isn't served (stopped, or it failed).
    /// </summary>
    internal AtspiObject? Resolve(string path)
    {
        if (_bus is null || !_app.IsRunning) return null;
        if (path == Atspi.RootPath) return _root;
        if (!path.StartsWith(ObjectsPrefix, StringComparison.Ordinal)
            || !long.TryParse(path.AsSpan(ObjectsPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || !_objects.TryGetValue(id, out var found))
        {
            return null;
        }
        return found switch
        {
            AtspiNodeObject node => node.Node.IsAlive && node.Window.Window.IsOpen ? node : null,
            AtspiWindowObject window => window.Window.IsOpen ? window : null,
            _ => found,
        };
    }

    private string NextPath(out long id)
    {
        id = ++_lastId;
        return ObjectsPrefix + id.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The frame of <paramref name="window"/>, made when first asked for.</summary>
    internal AtspiWindowObject WindowObject(IAtspiWindow window)
    {
        if (_windows.TryGetValue(window, out var found)) return found;
        var path = NextPath(out var id);
        var made = new AtspiWindowObject(path, id, window);
        made.WasStates = WindowStates(made);
        made.WasBounds = new Rect(default, window.Size);
        _windows.Add(window, made);
        _objects.Add(id, made);
        return made;
    }

    /// <summary>The object of <paramref name="node"/>, a node of <paramref name="window"/>'s tree, made when first met.</summary>
    internal AtspiNodeObject Meet(AtspiWindowObject window, IAccessibilityNode node)
    {
        if (window.Nodes.TryGetValue(node, out var found)) return found;
        var path = NextPath(out var id);
        var source = TextSourceOf(node);
        var made = new AtspiNodeObject(path, id, window, node, source is null ? null : new AtspiText(source));
        made.WasRole = AtspiRoles.RoleOf(node);
        made.WasShowing = IsShowing(made);
        made.WasStates = AtspiRoles.StatesOf(node, false, false) & ~AtspiRoles.ElsewhereStates;
        made.WasName = AtspiRoles.NameOf(node);
        made.WasDescription = node.Help ?? "";
        made.WasSelection = source?.Selection ?? default;
        made.WasBounds = node.Bounds;
        window.Nodes.Add(node, made);
        _objects.Add(id, made);
        return made;
    }

    /// <summary>
    /// The text AT-SPI's Text interface reads for <paramref name="node"/>: an editable's own, and as GTK's labels and
    /// combo boxes read, a label's words and the choice a pop-up button or a spin button's part shows.
    /// </summary>
    private static IAccessibilityText? TextSourceOf(IAccessibilityNode node) => node.Text ?? node.Role switch
    {
        AccessibilityRole.Text => new AtspiShownText(node, fromValue: false),
        AccessibilityRole.PopUpButton or AccessibilityRole.SpinButton => new AtspiShownText(node, fromValue: true),
        _ => null,
    };

    /// <summary>The object standing for the parent of <paramref name="obj"/>'s node: its parent node's, or for a top-level node the window's.</summary>
    internal AtspiObject ParentOf(AtspiNodeObject obj) =>
        obj.Node.Parent is { } parent ? Meet(obj.Window, parent) : obj.Window;

    /// <summary>Adds the nodes under <paramref name="obj"/> (a window's frame or a node) to <paramref name="children"/>.</summary>
    internal void ReadChildren(AtspiObject obj, List<IAccessibilityNode> children)
    {
        switch (obj)
        {
            case AtspiWindowObject window:
                NoteTreeRead(window);
                window.Window.Tree?.GetChildren(children);
                break;
            case AtspiNodeObject node:
                node.Node.GetChildren(children);
                break;
        }
    }

    /// <summary>
    /// Notes that assistive technology reads <paramref name="window"/>'s tree: its changes are told from now on, focus
    /// among them from the node focused now, which assistive technology finds focused as it reads (so that the keyboard
    /// moving on, or leaving the window, is told as that node losing focus).
    /// </summary>
    internal void NoteTreeRead(AtspiWindowObject window)
    {
        if (window.TreeRead) return;
        window.TreeRead = true;
        if (FocusNode(window) is { } focused) window.Focused = Meet(window, focused);
    }

    /// <summary>
    /// The node that has focus as AT-SPI tells it, in a window with the keyboard: the item the keys act on in a control
    /// that is one stop for Tab (<see cref="IAccessibilityTree.FocusedItem"/>), as GTK's lists focus their rows, else
    /// the focused node. Orca follows focus and, in a list, a tree or a tab bar, what is chosen: moving among items
    /// without choosing them (the days of a calendar, a list's rows with Control) would be silent told as the control's.
    /// </summary>
    private static IAccessibilityNode? FocusNode(AtspiWindowObject window) =>
        window.Window.IsActive && window.Window.Tree is { } tree && (tree.FocusedItem ?? tree.Focused) is { IsAlive: true } node ? node : null;

    /// <summary>Notes the children assistive technology is being told, to tell later what changed among them.</summary>
    internal static void TellChildren(AtspiObject obj, List<IAccessibilityNode> children)
    {
        var told = obj.ToldChildren ??= [];
        told.Clear();
        told.AddRange(children);
    }

    /// <summary>The windows, as the root's children, noted as told.</summary>
    internal List<AtspiWindowObject> TellWindows()
    {
        var told = _root.ToldWindows ??= [];
        told.Clear();
        foreach (var window in _app.Windows)
        {
            if (window.IsOpen) told.Add(WindowObject(window));
        }
        return told;
    }

    /// <summary>The object of the child <paramref name="child"/> of <paramref name="obj"/>.</summary>
    internal AtspiNodeObject ChildObject(AtspiObject obj, IAccessibilityNode child) =>
        Meet(obj is AtspiNodeObject node ? node.Window : (AtspiWindowObject)obj, child);

    /// <summary>Forgets the objects whose nodes died; they answer as gone from now on.</summary>
    private void Sweep(AtspiWindowObject window)
    {
        _dead.Clear();
        foreach (var (node, obj) in window.Nodes)
        {
            if (!node.IsAlive) _dead.Add(obj);
        }
        foreach (var obj in _dead) Forget(obj);
        _dead.Clear();
    }

    private void Forget(AtspiNodeObject obj)
    {
        obj.Window.Nodes.Remove(obj.Node);
        _objects.Remove(obj.Id);
        if (obj.Window.Focused == obj) obj.Window.Focused = null;
    }

    private void ForgetWindow(AtspiWindowObject window)
    {
        foreach (var (_, obj) in window.Nodes) _objects.Remove(obj.Id);
        window.Nodes.Clear();
        window.Focused = null;
        _windows.Remove(window.Window);
        _objects.Remove(window.Id);
    }

    private void ForgetObjects()
    {
        _objects.Clear();
        _windows.Clear();
        _root.ToldWindows = null;
        _root.ToldChildren = null;
    }

    // ---- what objects read as ---------------------------------------------------------------------------------

    internal string NameOf(AtspiObject obj) => obj switch
    {
        AtspiRootObject => _app.Name,
        AtspiWindowObject window => window.Window.Title,
        AtspiNodeObject node => AtspiRoles.NameOf(node.Node),
        _ => "",
    };

    internal static string DescriptionOf(AtspiObject obj) => obj is AtspiNodeObject node ? node.Node.Help ?? "" : "";

    internal static AtspiRole RoleOf(AtspiObject obj) => obj switch
    {
        AtspiRootObject => AtspiRole.Application,
        AtspiWindowObject => AtspiRole.Frame,
        AtspiNodeObject node => AtspiRoles.RoleOf(node.Node),
        _ => AtspiRole.Invalid,
    };

    internal static string LocalizedRoleNameOf(AtspiObject obj) =>
        obj is AtspiNodeObject node ? AtspiRoles.LocalizedRoleName(node.Node) : AtspiRoles.RoleName(RoleOf(obj));

    /// <summary>The object's states as they are now, focus and showing included.</summary>
    internal static ulong StatesOf(AtspiObject obj) => obj switch
    {
        AtspiWindowObject window => WindowStates(window),
        AtspiNodeObject node => AtspiRoles.StatesOf(node.Node, ReferenceEquals(FocusNode(node.Window), node.Node), IsShowing(node)),
        _ => 0,
    };

    private static ulong WindowStates(AtspiWindowObject obj)
    {
        var window = obj.Window;
        var states = AtspiRoles.Bit(AtspiState.Enabled) | AtspiRoles.Bit(AtspiState.Sensitive);
        if (window.IsShown) states |= AtspiRoles.Bit(AtspiState.Visible) | AtspiRoles.Bit(AtspiState.Showing);
        if (window.IsActive) states |= AtspiRoles.Bit(AtspiState.Active);
        if (window.IsResizable) states |= AtspiRoles.Bit(AtspiState.Resizable);
        return states;
    }

    /// <summary>Whether the node is on the screen: its window shown, and it within the window's content.</summary>
    private static bool IsShowing(AtspiNodeObject obj)
    {
        var window = obj.Window.Window;
        if (!window.IsShown) return false;
        var bounds = obj.Node.Bounds;
        return bounds.Width > 0 && bounds.Height > 0 && bounds.Intersects(new Rect(default, window.Size));
    }

    // ---- references and coordinates --------------------------------------------------------------------------

    /// <summary>Writes a reference to <paramref name="obj"/> (an <c>(so)</c>): this application's name and the object's path, or the null path.</summary>
    internal void WriteRef(DBusMessageWriter writer, AtspiObject? obj)
    {
        writer.BeginStruct();
        writer.WriteString(_bus?.UniqueName ?? "");
        writer.WriteObjectPath(obj?.Path ?? Atspi.NullPath);
        writer.EndStruct();
    }

    /// <summary>Writes a reference to the registry's desktop, the root's parent.</summary>
    internal void WriteDesktopRef(DBusMessageWriter writer)
    {
        writer.BeginStruct();
        writer.WriteString(_desktopName ?? "");
        writer.WriteObjectPath(_desktopPath ?? Atspi.NullPath);
        writer.EndStruct();
    }

    /// <summary>Where <paramref name="obj"/> is, in the window's coordinates.</summary>
    internal static Rect BoundsOf(AtspiObject obj) => obj switch
    {
        AtspiWindowObject window => new Rect(default, window.Window.Size),
        AtspiNodeObject node => node.Node.Bounds,
        _ => default,
    };

    /// <summary>
    /// Where coordinates of <paramref name="type"/> asked about <paramref name="obj"/> start, in the window's: the
    /// window's origin for screen and window coordinates (a Wayland client doesn't know where its window is), the
    /// object's parent's for parent coordinates.
    /// </summary>
    internal static Point OriginFor(AtspiObject obj, uint type)
    {
        CheckCoordType(type);
        if ((AtspiCoordType)type != AtspiCoordType.Parent || obj is not AtspiNodeObject node || node.Node.Parent is not { } parent) return default;
        var bounds = parent.Bounds;
        return new Point(bounds.X, bounds.Y);
    }

    internal static void CheckCoordType(uint type)
    {
        if (type > (uint)AtspiCoordType.Parent) throw new DBusException(DBusErrors.InvalidArgs, $"There is no coordinate type {type}.");
    }

    /// <summary>Writes <paramref name="rect"/> (in the window's coordinates) as four whole numbers from <paramref name="origin"/>, covering it.</summary>
    internal static void WriteRect(DBusMessageWriter writer, Rect rect, Point origin)
    {
        var x = Whole(Math.Floor(rect.X - origin.X));
        var y = Whole(Math.Floor(rect.Y - origin.Y));
        writer.WriteInt32(x);
        writer.WriteInt32(y);
        writer.WriteInt32(Math.Max(0, Whole(Math.Ceiling(rect.Right - origin.X)) - x));
        writer.WriteInt32(Math.Max(0, Whole(Math.Ceiling(rect.Bottom - origin.Y)) - y));
    }

    internal static int Whole(double value) => double.IsNaN(value) ? 0 : (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    // ---- the exported tree ------------------------------------------------------------------------------------

    /// <summary>The objects under <see cref="Atspi.ObjectsPath"/>: each with the interfaces its role has now.</summary>
    private sealed class ObjectTree(AtspiBridge bridge) : DBusObject
    {
        public override IReadOnlyList<DBusInterface>? GetInterfaces(string path) =>
            bridge.Resolve(path) is { } obj ? bridge._interfaces.Of(obj) : null;

        public override void GetChildNodes(string path, ICollection<string> names)
        {
            if (path == Atspi.ObjectsPath && bridge._bus is not null) names.Add("root");
        }
    }
}
