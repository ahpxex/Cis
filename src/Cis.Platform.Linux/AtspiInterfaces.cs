using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

// AT-SPI's interfaces as the bridge exports them: which an object has, and Accessible, Application, Cache, Component
// and Action (the text interfaces are in AtspiInterfaces.Text.cs, the value and collection ones in
// AtspiInterfaces.Values.cs). Each serves every object it is given for; the call's path says which.
internal sealed partial class AtspiBridge
{
    /// <summary>The interface objects, and the lists of them objects have, one list for each mix of interfaces.</summary>
    private sealed class Interfaces(AtspiBridge bridge)
    {
        [Flags]
        private enum Has
        {
            Accessible = 1 << 0,
            Application = 1 << 1,
            Component = 1 << 2,
            Action = 1 << 3,
            Text = 1 << 4,
            EditableText = 1 << 5,
            Value = 1 << 6,
            Selection = 1 << 7,
            Table = 1 << 8,
            TableCell = 1 << 9,
            Hypertext = 1 << 10,
            Hyperlink = 1 << 11,
        }

        private readonly Dictionary<Has, DBusInterface[]> _lists = [];
        private readonly Dictionary<Has, string[]> _names = [];
        private readonly DBusInterface[] _all =
        [
            new AccessibleInterface(bridge), new ApplicationInterface(bridge), new ComponentInterface(bridge), new ActionInterface(bridge),
            new TextInterface(bridge), new EditableTextInterface(bridge), new ValueInterface(bridge), new SelectionInterface(bridge),
            new TableInterface(bridge), new TableCellInterface(bridge), new HypertextInterface(bridge), new HyperlinkInterface(bridge),
        ];

        public DBusInterface Cache { get; } = new CacheInterface();

        /// <summary>The interfaces <paramref name="obj"/> has now (a node's follow its role, text and actions).</summary>
        public DBusInterface[] Of(AtspiObject obj)
        {
            var has = HasOf(obj);
            if (_lists.TryGetValue(has, out var list)) return list;
            list = new DBusInterface[System.Numerics.BitOperations.PopCount((uint)has)];
            var count = 0;
            for (var i = 0; i < _all.Length; i++)
            {
                if (((int)has & (1 << i)) != 0) list[count++] = _all[i];
            }
            _lists.Add(has, list);
            return list;
        }

        /// <summary>The names of the interfaces <paramref name="obj"/> has, as <c>GetInterfaces</c> lists them.</summary>
        public string[] NamesOf(AtspiObject obj)
        {
            var has = HasOf(obj);
            if (_names.TryGetValue(has, out var names)) return names;
            names = [.. Of(obj).Select(each => each.Info.Name)];
            _names.Add(has, names);
            return names;
        }

        private static Has HasOf(AtspiObject obj)
        {
            switch (obj)
            {
                case AtspiRootObject:
                    return Has.Accessible | Has.Application;
                case AtspiWindowObject:
                    return Has.Accessible | Has.Component;
            }
            var each = (AtspiNodeObject)obj;
            var node = each.Node;
            var has = Has.Accessible | Has.Component;
            Span<AccessibilityActions> actions = stackalloc AccessibilityActions[AtspiRoles.MaxActions];
            if (AtspiRoles.GetActions(node, actions) > 0) has |= Has.Action;
            if (each.Text is not null) has |= Has.Text;
            if (AtspiRoles.HasEditableText(node)) has |= Has.EditableText;
            if (AtspiRoles.HasValue(node)) has |= Has.Value;
            if (AtspiRoles.HasSelection(node)) has |= Has.Selection;
            switch (node.Role)
            {
                case AccessibilityRole.Table:
                    has |= Has.Table;
                    break;
                case AccessibilityRole.Cell:
                    has |= Has.TableCell;
                    break;
                case AccessibilityRole.TextArea when node.Text is not null:
                    has |= Has.Hypertext;
                    break;
            }
            if (AtspiRoles.IsLinkInText(node)) has |= Has.Hyperlink;
            return has;
        }
    }

    /// <summary>What every interface of the bridge does alike: finds the call's object and replies.</summary>
    private abstract class AtspiInterface(AtspiBridge bridge, DBusInterfaceInfo info) : DBusInterface(info)
    {
        protected AtspiBridge Bridge { get; } = bridge;

        /// <summary>The live object at <paramref name="path"/>; the call is answered as about one that is gone otherwise.</summary>
        protected AtspiObject Target(string path) =>
            Bridge.Resolve(path) ?? throw new DBusException(Atspi.DefunctError, $"The object at {path} is gone.");

        /// <summary>The node at <paramref name="path"/>: only nodes have the interfaces that call this.</summary>
        protected AtspiNodeObject NodeAt(string path) =>
            Target(path) as AtspiNodeObject ?? throw new DBusException(DBusErrors.UnknownInterface, $"The object at {path} has no {Info.Name}.");

        protected static void Reply(DBusMethodCall call, int value)
        {
            var reply = call.CreateReply("i");
            reply.WriteInt32(value);
            call.Reply(reply);
        }

        protected static void Reply(DBusMethodCall call, bool value)
        {
            var reply = call.CreateReply("b");
            reply.WriteBoolean(value);
            call.Reply(reply);
        }

        protected static void Reply(DBusMethodCall call, string value)
        {
            var reply = call.CreateReply("s");
            reply.WriteString(value);
            call.Reply(reply);
        }

        protected void ReplyRef(DBusMethodCall call, AtspiObject? obj)
        {
            var reply = call.CreateReply("(so)");
            Bridge.WriteRef(reply, obj);
            call.Reply(reply);
        }

        protected void ReplyRefs(DBusMethodCall call, IEnumerable<AtspiObject> objects)
        {
            var reply = call.CreateReply("a(so)");
            reply.BeginArray();
            foreach (var obj in objects) Bridge.WriteRef(reply, obj);
            reply.EndArray();
            call.Reply(reply);
        }

        protected static void WriteAttributes(DBusMessageWriter writer, List<KeyValuePair<string, string>> attributes)
        {
            writer.BeginArray();
            foreach (var (key, value) in attributes)
            {
                writer.BeginDictEntry();
                writer.WriteString(key);
                writer.WriteString(value);
                writer.EndDictEntry();
            }
            writer.EndArray();
        }

        protected static DBusArgInfo Arg(string name, string signature) => new(name, signature);
    }

    // ---- Accessible -------------------------------------------------------------------------------------------

    private sealed class AccessibleInterface(AtspiBridge bridge) : AtspiInterface(bridge, s_info)
    {
        private static readonly DBusInterfaceInfo s_info = new(Atspi.AccessibleInterface,
            [
                new("GetChildAtIndex", [Arg("index", "i")], [Arg("child", "(so)")]),
                new("GetChildren", outArgs: [Arg("children", "a(so)")]),
                new("GetIndexInParent", outArgs: [Arg("index", "i")]),
                new("GetRelationSet", outArgs: [Arg("relations", "a(ua(so))")]),
                new("GetRole", outArgs: [Arg("role", "u")]),
                new("GetRoleName", outArgs: [Arg("name", "s")]),
                new("GetLocalizedRoleName", outArgs: [Arg("name", "s")]),
                new("GetState", outArgs: [Arg("states", "au")]),
                new("GetAttributes", outArgs: [Arg("attributes", "a{ss}")]),
                new("GetApplication", outArgs: [Arg("application", "(so)")]),
                new("GetInterfaces", outArgs: [Arg("interfaces", "as")]),
            ],
            properties:
            [
                new("Name", "s"), new("Description", "s"), new("Parent", "(so)"), new("ChildCount", "i"), new("Locale", "s"),
                new("AccessibleId", "s"), new("HelpText", "s"),
            ]);

        public override bool HandleCall(DBusMethodCall call)
        {
            var obj = Target(call.Path);
            switch (call.Member)
            {
                case "GetChildAtIndex":
                    ReplyRef(call, ChildAt(obj, call.GetReader().ReadInt32()));
                    return true;
                case "GetChildren":
                    ReplyRefs(call, Children(obj));
                    return true;
                case "GetIndexInParent":
                    Reply(call, IndexInParent(obj));
                    return true;
                case "GetRelationSet":
                    ReplyRelations(call, obj);
                    return true;
                case "GetRole":
                    {
                        var reply = call.CreateReply("u");
                        reply.WriteUInt32((uint)RoleOf(obj));
                        call.Reply(reply);
                        return true;
                    }
                case "GetRoleName":
                    Reply(call, AtspiRoles.RoleName(RoleOf(obj)));
                    return true;
                case "GetLocalizedRoleName":
                    Reply(call, LocalizedRoleNameOf(obj));
                    return true;
                case "GetState":
                    {
                        var states = StatesOf(obj);
                        var reply = call.CreateReply("au");
                        reply.BeginArray();
                        reply.WriteUInt32((uint)states);
                        reply.WriteUInt32((uint)(states >> 32));
                        reply.EndArray();
                        call.Reply(reply);
                        return true;
                    }
                case "GetAttributes":
                    {
                        var attributes = new List<KeyValuePair<string, string>>();
                        if (obj is AtspiNodeObject node) AtspiRoles.GetAttributes(node.Node, attributes);
                        else attributes.Add(new("toolkit", "Cis"));
                        var reply = call.CreateReply("a{ss}");
                        WriteAttributes(reply, attributes);
                        call.Reply(reply);
                        return true;
                    }
                case "GetApplication":
                    ReplyRef(call, Bridge.Root);
                    return true;
                case "GetInterfaces":
                    {
                        var reply = call.CreateReply("as");
                        reply.WriteStringArray(Bridge._interfaces.NamesOf(obj));
                        call.Reply(reply);
                        return true;
                    }
                default:
                    return false;
            }
        }

        public override void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer)
        {
            var obj = Target(path);
            switch (property.Name)
            {
                case "Name":
                    writer.WriteString(Bridge.NameOf(obj));
                    break;
                case "Description":
                case "HelpText":
                    writer.WriteString(DescriptionOf(obj));
                    break;
                case "Parent":
                    if (obj is AtspiRootObject) Bridge.WriteDesktopRef(writer);
                    else Bridge.WriteRef(writer, obj is AtspiNodeObject node ? Bridge.ParentOf(node) : Bridge.Root);
                    break;
                case "ChildCount":
                    writer.WriteInt32(ChildCount(obj));
                    break;
                case "Locale":
                    writer.WriteString(Locale("LC_MESSAGES"));
                    break;
                case "AccessibleId":
                    writer.WriteString("");
                    break;
                default:
                    base.GetProperty(path, property, writer);
                    break;
            }
        }

        private AtspiObject? ChildAt(AtspiObject obj, int index)
        {
            if (index < 0) return null;
            if (obj is AtspiRootObject)
            {
                var windows = Bridge.TellWindows();
                return index < windows.Count ? windows[index] : null;
            }
            var children = new List<IAccessibilityNode>();
            Bridge.ReadChildren(obj, children);
            TellChildren(obj, children);
            return index < children.Count ? Bridge.ChildObject(obj, children[index]) : null;
        }

        private List<AtspiObject> Children(AtspiObject obj)
        {
            if (obj is AtspiRootObject) return [.. Bridge.TellWindows()];
            var children = new List<IAccessibilityNode>();
            Bridge.ReadChildren(obj, children);
            TellChildren(obj, children);
            var objects = new List<AtspiObject>(children.Count);
            foreach (var child in children) objects.Add(Bridge.ChildObject(obj, child));
            return objects;
        }

        private int ChildCount(AtspiObject obj)
        {
            if (obj is AtspiRootObject) return Bridge.TellWindows().Count;
            var children = new List<IAccessibilityNode>();
            Bridge.ReadChildren(obj, children);
            TellChildren(obj, children);
            return children.Count;
        }

        private int IndexInParent(AtspiObject obj)
        {
            switch (obj)
            {
                case AtspiWindowObject window:
                    return Bridge.TellWindows().IndexOf(window);
                case AtspiNodeObject node:
                    var parent = Bridge.ParentOf(node);
                    var siblings = new List<IAccessibilityNode>();
                    Bridge.ReadChildren(parent, siblings);
                    TellChildren(parent, siblings);
                    return siblings.IndexOf(node.Node);
                default:
                    return -1;
            }
        }

        private void ReplyRelations(DBusMethodCall call, AtspiObject obj)
        {
            var relations = new List<(AtspiRelation Type, List<AtspiObject> Targets)>();
            if (obj is AtspiNodeObject node) Bridge.GetRelations(node, relations);
            var reply = call.CreateReply("a(ua(so))");
            reply.BeginArray();
            foreach (var (type, targets) in relations)
            {
                reply.BeginStruct();
                reply.WriteUInt32((uint)type);
                reply.BeginArray();
                foreach (var target in targets) Bridge.WriteRef(reply, target);
                reply.EndArray();
                reply.EndStruct();
            }
            reply.EndArray();
            call.Reply(reply);
        }
    }

    /// <summary>
    /// The locale of a category as the process's environment sets it (<c>LC_ALL</c>, then the category's, then
    /// <c>LANG</c>), as <c>setlocale</c> works it out; "C" when none says.
    /// </summary>
    internal static string Locale(string category)
    {
        foreach (var name in (ReadOnlySpan<string>)["LC_ALL", category, "LANG"])
        {
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value) return value;
        }
        return "C";
    }

    /// <summary>
    /// The relations of <paramref name="obj"/>: a tree item's to the item it is under and the items under it, as GTK's
    /// tree views give them; a radio button's to the radio buttons of its group.
    /// </summary>
    internal void GetRelations(AtspiNodeObject obj, List<(AtspiRelation Type, List<AtspiObject> Targets)> relations)
    {
        var node = obj.Node;
        if (node.Role is not (AccessibilityRole.TreeItem or AccessibilityRole.RadioButton)) return;
        var parent = ParentOf(obj);
        var siblings = new List<IAccessibilityNode>();
        ReadChildren(parent, siblings);
        var index = siblings.IndexOf(node);
        if (index < 0) return;
        if (node.Role == AccessibilityRole.RadioButton)
        {
            var group = new List<AtspiObject>();
            foreach (var sibling in siblings)
            {
                if (sibling.Role == AccessibilityRole.RadioButton) group.Add(Meet(obj.Window, sibling));
            }
            relations.Add((AtspiRelation.MemberOf, group));
            return;
        }
        // A tree's items are its children, each with its level: the item an item is under is the nearest before it a level up.
        var level = node.Level;
        var above = level <= 0 ? parent : null;
        for (var i = index - 1; i >= 0 && above is null; i--)
        {
            if (siblings[i].Role != AccessibilityRole.TreeItem) continue;
            if (siblings[i].Level == level - 1) above = Meet(obj.Window, siblings[i]);
            else if (siblings[i].Level < level - 1) break;
        }
        if (above is not null) relations.Add((AtspiRelation.NodeChildOf, [above]));
        var under = new List<AtspiObject>();
        for (var i = index + 1; i < siblings.Count; i++)
        {
            if (siblings[i].Role != AccessibilityRole.TreeItem) continue;
            if (siblings[i].Level <= level) break;
            if (siblings[i].Level == level + 1) under.Add(Meet(obj.Window, siblings[i]));
        }
        if (under.Count > 0) relations.Add((AtspiRelation.NodeParentOf, under));
    }

    // ---- Application ------------------------------------------------------------------------------------------

    private int _applicationId;

    private sealed class ApplicationInterface(AtspiBridge bridge) : AtspiInterface(bridge, s_info)
    {
        private static readonly DBusInterfaceInfo s_info = new(Atspi.ApplicationInterface,
            [
                new("GetLocale", [Arg("lctype", "u")], [Arg("locale", "s")]),
                new("RegisterEventListener", [Arg("event", "s")]),
                new("DeregisterEventListener", [Arg("event", "s")]),
                new("GetApplicationBusAddress", outArgs: [Arg("address", "s")]),
            ],
            properties:
            [
                new("ToolkitName", "s"), new("Version", "s"), new("AtspiVersion", "s"), new("Id", "i", DBusPropertyAccess.ReadWrite),
            ]);

        // AtspiLocaleType's categories, in its order.
        private static readonly string[] s_categories = ["LC_MESSAGES", "LC_COLLATE", "LC_CTYPE", "LC_MONETARY", "LC_NUMERIC", "LC_TIME"];

        private static readonly string s_version = typeof(AtspiBridge).Assembly.GetName().Version?.ToString(3) ?? "0";

        public override bool HandleCall(DBusMethodCall call)
        {
            _ = Target(call.Path);
            switch (call.Member)
            {
                case "GetLocale":
                    {
                        var type = call.GetReader().ReadUInt32();
                        if (type >= s_categories.Length) throw new DBusException(DBusErrors.InvalidArgs, $"There is no locale type {type}.");
                        Reply(call, Locale(s_categories[type]));
                        return true;
                    }
                case "RegisterEventListener":
                case "DeregisterEventListener":
                    // Listeners register with the registry, which tells the application (EventListenerRegistered).
                    call.ReplyEmpty();
                    return true;
                case "GetApplicationBusAddress":
                    // No bus of the application's own: assistive technology calls it on the accessibility bus.
                    Reply(call, "");
                    return true;
                default:
                    return false;
            }
        }

        public override void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer)
        {
            _ = Target(path);
            switch (property.Name)
            {
                case "ToolkitName":
                    writer.WriteString("Cis");
                    break;
                case "Version":
                    writer.WriteString(s_version);
                    break;
                case "AtspiVersion":
                    writer.WriteString(Atspi.Version);
                    break;
                case "Id":
                    writer.WriteInt32(Bridge._applicationId);
                    break;
                default:
                    base.GetProperty(path, property, writer);
                    break;
            }
        }

        public override void SetProperty(string path, DBusPropertyInfo property, DBusValue value)
        {
            _ = Target(path);
            // The registry numbers the applications it embeds.
            if (property.Name == "Id") Bridge._applicationId = value.AsInt32();
            else base.SetProperty(path, property, value);
        }
    }

    // ---- Cache ------------------------------------------------------------------------------------------------

    /// <summary>
    /// The cache libatspi reads all of an application's objects from at once, at <see cref="Atspi.CachePath"/>: empty,
    /// as GTK 4's is, so each object is read as it is met (most of a list's rows never are).
    /// </summary>
    private sealed class CacheInterface() : DBusInterface(s_info)
    {
        private const string ItemSignature = "((so)(so)(so)iiassusau)";

        private static readonly DBusInterfaceInfo s_info = new(Atspi.CacheInterface,
            [new("GetItems", outArgs: [new DBusArgInfo("items", "a" + ItemSignature)])],
            [
                new("AddAccessible", [new DBusArgInfo("item", ItemSignature)]),
                new("RemoveAccessible", [new DBusArgInfo("item", "(so)")]),
            ]);

        public override bool HandleCall(DBusMethodCall call)
        {
            if (call.Member != "GetItems") return false;
            var reply = call.CreateReply("a" + ItemSignature);
            reply.BeginArray();
            reply.EndArray();
            call.Reply(reply);
            return true;
        }
    }

    // ---- Component --------------------------------------------------------------------------------------------

    private sealed class ComponentInterface(AtspiBridge bridge) : AtspiInterface(bridge, s_info)
    {
        private static readonly DBusInterfaceInfo s_info = new(Atspi.ComponentInterface,
            [
                new("Contains", [Arg("x", "i"), Arg("y", "i"), Arg("coord_type", "u")], [Arg("contains", "b")]),
                new("GetAccessibleAtPoint", [Arg("x", "i"), Arg("y", "i"), Arg("coord_type", "u")], [Arg("child", "(so)")]),
                new("GetExtents", [Arg("coord_type", "u")], [Arg("extents", "(iiii)")]),
                new("GetPosition", [Arg("coord_type", "u")], [Arg("x", "i"), Arg("y", "i")]),
                new("GetSize", outArgs: [Arg("width", "i"), Arg("height", "i")]),
                new("GetLayer", outArgs: [Arg("layer", "u")]),
                new("GetMDIZOrder", outArgs: [Arg("order", "n")]),
                new("GrabFocus", outArgs: [Arg("focused", "b")]),
                new("GetAlpha", outArgs: [Arg("alpha", "d")]),
                new("SetExtents", [Arg("x", "i"), Arg("y", "i"), Arg("width", "i"), Arg("height", "i"), Arg("coord_type", "u")], [Arg("done", "b")]),
                new("SetPosition", [Arg("x", "i"), Arg("y", "i"), Arg("coord_type", "u")], [Arg("done", "b")]),
                new("SetSize", [Arg("width", "i"), Arg("height", "i")], [Arg("done", "b")]),
                new("ScrollTo", [Arg("type", "u")], [Arg("done", "b")]),
                new("ScrollToPoint", [Arg("coord_type", "u"), Arg("x", "i"), Arg("y", "i")], [Arg("done", "b")]),
            ]);

        public override bool HandleCall(DBusMethodCall call)
        {
            var obj = Target(call.Path);
            var reader = call.GetReader();
            switch (call.Member)
            {
                case "Contains":
                    {
                        int x = reader.ReadInt32(), y = reader.ReadInt32();
                        var origin = OriginFor(obj, reader.ReadUInt32());
                        Reply(call, BoundsOf(obj).Contains(new Point(x + origin.X, y + origin.Y)));
                        return true;
                    }
                case "GetAccessibleAtPoint":
                    {
                        int x = reader.ReadInt32(), y = reader.ReadInt32();
                        var origin = OriginFor(obj, reader.ReadUInt32());
                        ReplyRef(call, Bridge.ChildAt(obj, new Point(x + origin.X, y + origin.Y)));
                        return true;
                    }
                case "GetExtents":
                    {
                        var origin = OriginFor(obj, reader.ReadUInt32());
                        var reply = call.CreateReply("(iiii)");
                        reply.BeginStruct();
                        WriteRect(reply, BoundsOf(obj), origin);
                        reply.EndStruct();
                        call.Reply(reply);
                        return true;
                    }
                case "GetPosition":
                    {
                        var origin = OriginFor(obj, reader.ReadUInt32());
                        var bounds = BoundsOf(obj);
                        var reply = call.CreateReply("ii");
                        reply.WriteInt32(Whole(Math.Floor(bounds.X - origin.X)));
                        reply.WriteInt32(Whole(Math.Floor(bounds.Y - origin.Y)));
                        call.Reply(reply);
                        return true;
                    }
                case "GetSize":
                    {
                        var bounds = BoundsOf(obj);
                        var reply = call.CreateReply("ii");
                        reply.WriteInt32(Whole(Math.Ceiling(bounds.Right) - Math.Floor(bounds.X)));
                        reply.WriteInt32(Whole(Math.Ceiling(bounds.Bottom) - Math.Floor(bounds.Y)));
                        call.Reply(reply);
                        return true;
                    }
                case "GetLayer":
                    {
                        var reply = call.CreateReply("u");
                        reply.WriteUInt32((uint)(obj is AtspiWindowObject ? AtspiLayer.Window : AtspiLayer.Widget));
                        call.Reply(reply);
                        return true;
                    }
                case "GetMDIZOrder":
                    {
                        var reply = call.CreateReply("n");
                        reply.WriteInt16(0);
                        call.Reply(reply);
                        return true;
                    }
                case "GrabFocus":
                    Reply(call, obj is AtspiNodeObject focusable && Perform(focusable.Node, AccessibilityActions.Focus));
                    return true;
                case "GetAlpha":
                    {
                        var reply = call.CreateReply("d");
                        reply.WriteDouble(1);
                        call.Reply(reply);
                        return true;
                    }
                case "SetExtents":
                case "SetPosition":
                case "SetSize":
                case "ScrollToPoint":
                    // A Wayland client doesn't place its windows, and nodes are where their layout puts them.
                    Reply(call, false);
                    return true;
                case "ScrollTo":
                    _ = reader.ReadUInt32();
                    Reply(call, obj is AtspiNodeObject scrolled && Perform(scrolled.Node, AccessibilityActions.ScrollIntoView));
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>Carries out <paramref name="action"/> if the node offers it and isn't disabled.</summary>
    internal static bool Perform(IAccessibilityNode node, AccessibilityActions action) =>
        (node.Actions & action) != 0 && (node.States & AccessibilityStates.Disabled) == 0 && node.Perform(action);

    /// <summary>
    /// The child of <paramref name="obj"/> at <paramref name="point"/> (in the window's coordinates) that holds the
    /// deepest node there, or null for none: assistive technology asks each child in turn for the one under it.
    /// </summary>
    internal AtspiObject? ChildAt(AtspiObject obj, Point point)
    {
        if (obj is AtspiRootObject) return null;
        var window = obj is AtspiNodeObject node ? node.Window : (AtspiWindowObject)obj;
        if (window.Window.Tree is not { } tree || !BoundsOf(obj).Contains(point)) return null;
        NoteTreeRead(window);
        var within = (obj as AtspiNodeObject)?.Node;
        for (var at = tree.NodeAt(point); at is not null; at = at.Parent)
        {
            if (ReferenceEquals(at.Parent, within)) return Meet(window, at);
        }
        return null;
    }

    // ---- Action -----------------------------------------------------------------------------------------------

    private sealed class ActionInterface(AtspiBridge bridge) : AtspiInterface(bridge, s_info)
    {
        private static readonly DBusInterfaceInfo s_info = new(Atspi.ActionInterface,
            [
                new("GetDescription", [Arg("index", "i")], [Arg("description", "s")]),
                new("GetName", [Arg("index", "i")], [Arg("name", "s")]),
                new("GetLocalizedName", [Arg("index", "i")], [Arg("name", "s")]),
                new("GetKeyBinding", [Arg("index", "i")], [Arg("binding", "s")]),
                new("GetActions", outArgs: [Arg("actions", "a(sss)")]),
                new("DoAction", [Arg("index", "i")], [Arg("done", "b")]),
            ],
            properties: [new("NActions", "i")]);

        public override bool HandleCall(DBusMethodCall call)
        {
            var node = NodeAt(call.Path).Node;
            Span<AccessibilityActions> actions = stackalloc AccessibilityActions[AtspiRoles.MaxActions];
            var count = AtspiRoles.GetActions(node, actions);
            switch (call.Member)
            {
                case "GetDescription":
                case "GetName":
                case "GetLocalizedName":
                case "GetKeyBinding":
                    {
                        // An index out of range names nothing.
                        var index = call.GetReader().ReadInt32();
                        var action = index >= 0 && index < count ? actions[index] : AccessibilityActions.None;
                        Reply(call, action == AccessibilityActions.None ? "" : call.Member switch
                        {
                            "GetDescription" => AtspiRoles.ActionDescription(node, action),
                            "GetName" => AtspiRoles.ActionName(node, action),
                            "GetLocalizedName" => AtspiRoles.ActionLocalizedName(node, action),
                            _ => "",
                        });
                        return true;
                    }
                case "GetActions":
                    {
                        var reply = call.CreateReply("a(sss)");
                        reply.BeginArray();
                        for (var i = 0; i < count; i++)
                        {
                            reply.BeginStruct();
                            reply.WriteString(AtspiRoles.ActionName(node, actions[i]));
                            reply.WriteString(AtspiRoles.ActionDescription(node, actions[i]));
                            reply.WriteString("");
                            reply.EndStruct();
                        }
                        reply.EndArray();
                        call.Reply(reply);
                        return true;
                    }
                case "DoAction":
                    {
                        var index = call.GetReader().ReadInt32();
                        Reply(call, index >= 0 && index < count && Perform(node, actions[index]));
                        return true;
                    }
                default:
                    return false;
            }
        }

        public override void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer)
        {
            var node = NodeAt(path).Node;
            if (property.Name != "NActions")
            {
                base.GetProperty(path, property, writer);
                return;
            }
            Span<AccessibilityActions> actions = stackalloc AccessibilityActions[AtspiRoles.MaxActions];
            writer.WriteInt32(AtspiRoles.GetActions(node, actions));
        }
    }
}
