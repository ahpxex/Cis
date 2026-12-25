using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// A <see cref="LinuxShellMenuTree"/> exported as <c>com.canonical.dbusmenu</c> (version 3, the one libdbusmenu,
/// KDE's tray and GNOME's AppIndicator extension speak): the desktop reads the layout with <c>GetLayout</c>, hears
/// <c>LayoutUpdated</c> when it changed, and chooses a command with an <c>Event</c> of <c>clicked</c>.
/// </summary>
/// <remarks>
/// <para>
/// An entry is a <c>standard</c> item with its text as the <c>label</c> (an underscore doubled, as a single one marks
/// a mnemonic), its icon as a PNG (<c>icon-data</c>), <c>enabled</c> and <c>visible</c>, a check (<c>toggle-type</c> <c>checkmark</c>, <c>toggle-state</c>
/// 1) while checked, and a submenu's <c>children-display</c> <c>submenu</c>; or a <c>separator</c>. Subtitles and tooltips
/// have no property of it, and shortcuts aren't shown: such a menu doesn't take the app's keys. Any change is told as <c>LayoutUpdated</c> of the whole menu (parent
/// 0), once for the changes made together, and the desktop reads the layout again.
/// </para>
/// <para>
/// A command chosen runs on the UI thread once the desktop has closed its menu (posted), only if it is still in the
/// menu, shown and enabled, as are its submenus: an event for an entry that is gone does nothing.
/// </para>
/// </remarks>
internal sealed class DBusMenuExport : IDisposable
{
    public const string InterfaceName = "com.canonical.dbusmenu";

    private static readonly DBusInterfaceInfo s_info = new(InterfaceName,
        methods:
        [
            new("GetLayout", [new("parentId", "i"), new("recursionDepth", "i"), new("propertyNames", "as")], [new("revision", "u"), new("layout", "(ia{sv}av)")]),
            new("GetGroupProperties", [new("ids", "ai"), new("propertyNames", "as")], [new("properties", "a(ia{sv})")]),
            new("GetProperty", [new("id", "i"), new("name", "s")], [new("value", "v")]),
            new("Event", [new("id", "i"), new("eventId", "s"), new("data", "v"), new("timestamp", "u")]),
            new("EventGroup", [new("events", "a(isvu)")], [new("idErrors", "ai")]),
            new("AboutToShow", [new("id", "i")], [new("needUpdate", "b")]),
            new("AboutToShowGroup", [new("ids", "ai")], [new("updatesNeeded", "ai"), new("idErrors", "ai")]),
        ],
        signals:
        [
            new("ItemsPropertiesUpdated", [new("updatedProps", "a(ia{sv})"), new("removedProps", "a(ias)")]),
            new("LayoutUpdated", [new("revision", "u"), new("parent", "i")]),
            new("ItemActivationRequested", [new("id", "i"), new("timestamp", "u")]),
        ],
        properties:
        [
            new("Version", "u"),
            new("TextDirection", "s"),
            new("Status", "s"),
            new("IconThemePath", "as"),
        ]);

    private readonly DBusConnection _connection;
    private readonly LinuxShellMenuTree _tree;
    private readonly Func<bool> _canChoose;
    private readonly IDisposable _registration;
    private bool _disposed;

    /// <summary>Exports <paramref name="tree"/> on <paramref name="connection"/> at <paramref name="path"/> until disposed.</summary>
    /// <param name="canChoose">Whether a command chosen may still run (the app hasn't failed, the item is still there).</param>
    public DBusMenuExport(DBusConnection connection, string path, LinuxShellMenuTree tree, Func<bool> canChoose)
    {
        _connection = connection;
        _tree = tree;
        _canChoose = canChoose;
        Path = path;
        _registration = connection.RegisterObject(path, DBusObject.Of(new Interface(this)));
        tree.LayoutChanged += OnLayoutChanged;
    }

    /// <summary>The menu's object path.</summary>
    public string Path { get; }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tree.LayoutChanged -= OnLayoutChanged;
        _registration.Dispose();
    }

    private void OnLayoutChanged()
    {
        if (_disposed || !_connection.IsConnected) return;
        var signal = DBusMessageWriter.Signal(Path, InterfaceName, "LayoutUpdated", "ui");
        signal.WriteUInt32(_tree.Revision);
        signal.WriteInt32(0);
        _connection.TrySend(signal);
    }

    /// <summary>The label of <paramref name="text"/>: an underscore marks a mnemonic, so one meant as text is doubled.</summary>
    internal static string Label(string text) => text.Replace("_", "__", StringComparison.Ordinal);

    /// <summary>Whether <paramref name="item"/> can be chosen now: it and the submenus it is in are in the menu, shown and enabled.</summary>
    private bool IsChoosable(LinuxShellMenuItem item) =>
        item.Kind == NativeMenuItemKind.Command && item.IsVisible && item.IsEnabled && IsReachable(_tree.Root, item);

    private static bool IsReachable(LinuxShellMenu menu, LinuxShellMenuItem target)
    {
        foreach (var item in menu.Items)
        {
            if (item == target) return true;
            if (item.Children is { } submenu && item.IsVisible && item.IsEnabled && IsReachable(submenu, target)) return true;
        }
        return false;
    }

    private void Choose(int id)
    {
        if (_tree.Find(id) is not { } item || !IsChoosable(item)) return;
        // Once the desktop's menu has closed, on the UI thread, if it can still be chosen then.
        _tree.Dispatcher.Post(() =>
        {
            if (!_disposed && _canChoose() && IsChoosable(item)) item.Choose();
        });
    }

    private void WriteLayout(DBusMessageWriter writer, int id, LinuxShellMenuItem? item, int depth, PropertyNames names)
    {
        writer.BeginStruct();
        writer.WriteInt32(id);
        writer.BeginArray();
        WriteProperties(writer, item, names);
        writer.EndArray();
        writer.BeginArray();
        var children = item is null ? _tree.Root : item.Children;
        if (children is not null && depth != 0)
        {
            foreach (var child in children.Items)
            {
                writer.BeginVariant("(ia{sv}av)");
                WriteLayout(writer, child.Id, child, depth - 1, names);
                writer.EndVariant();
            }
        }
        writer.EndArray();
        writer.EndStruct();
    }

    /// <summary>The properties of <paramref name="item"/> (null for the root) that differ from dbusmenu's defaults, as <c>a{sv}</c> entries.</summary>
    private static void WriteProperties(DBusMessageWriter writer, LinuxShellMenuItem? item, PropertyNames names)
    {
        if (item is null)
        {
            Write(writer, names, "children-display", DBusValue.String("submenu"));
            return;
        }
        if (item.Kind == NativeMenuItemKind.Separator)
        {
            Write(writer, names, "type", DBusValue.String("separator"));
        }
        else
        {
            Write(writer, names, "label", DBusValue.String(Label(item.Text)));
            if (!item.IsEnabled) Write(writer, names, "enabled", DBusValue.Boolean(false));
            if (names.Includes("icon-data") && item.IconData() is { } icon) Write(writer, names, "icon-data", DBusValue.Bytes(icon));
        }
        if (!item.IsVisible) Write(writer, names, "visible", DBusValue.Boolean(false));
        if (item.Kind == NativeMenuItemKind.Command && item.IsChecked)
        {
            Write(writer, names, "toggle-type", DBusValue.String("checkmark"));
            Write(writer, names, "toggle-state", DBusValue.Int32(1));
        }
        if (item.Kind == NativeMenuItemKind.Submenu) Write(writer, names, "children-display", DBusValue.String("submenu"));
    }

    private static void Write(DBusMessageWriter writer, PropertyNames names, string name, DBusValue value)
    {
        if (!names.Includes(name)) return;
        writer.BeginDictEntry();
        writer.WriteString(name);
        writer.WriteVariant(value);
        writer.EndDictEntry();
    }

    /// <summary>The property names a call asks for: all of them when none is named.</summary>
    private readonly struct PropertyNames(HashSet<string>? names)
    {
        public bool Includes(string name) => names is null || names.Contains(name);

        public static PropertyNames Read(ref DBusMessageReader reader)
        {
            HashSet<string>? names = null;
            var end = reader.BeginArray(DBusType.String);
            while (reader.HasNext(end)) (names ??= new(StringComparer.Ordinal)).Add(reader.ReadString());
            return new PropertyNames(names);
        }
    }

    private sealed class Interface(DBusMenuExport export) : DBusInterface(s_info)
    {
        public override bool HandleCall(DBusMethodCall call)
        {
            var tree = export._tree;
            var reader = call.GetReader();
            switch (call.Member)
            {
                case "GetLayout":
                    {
                        var parent = reader.ReadInt32();
                        var depth = reader.ReadInt32();
                        var names = PropertyNames.Read(ref reader);
                        var item = parent == 0 ? null : tree.Find(parent) ?? throw UnknownId(parent);
                        var reply = call.CreateReply("u(ia{sv}av)");
                        reply.WriteUInt32(tree.Revision);
                        export.WriteLayout(reply, parent, item, depth < 0 ? -1 : depth, names);
                        call.Reply(reply);
                        return true;
                    }
                case "GetGroupProperties":
                    {
                        var ids = ReadIds(ref reader);
                        var names = PropertyNames.Read(ref reader);
                        var reply = call.CreateReply("a(ia{sv})");
                        reply.BeginArray();
                        foreach (var id in ids)
                        {
                            var item = id == 0 ? null : tree.Find(id);
                            if (id != 0 && item is null) continue;
                            reply.BeginStruct();
                            reply.WriteInt32(id);
                            reply.BeginArray();
                            WriteProperties(reply, item, names);
                            reply.EndArray();
                            reply.EndStruct();
                        }
                        reply.EndArray();
                        call.Reply(reply);
                        return true;
                    }
                case "GetProperty":
                    {
                        var id = reader.ReadInt32();
                        var name = reader.ReadString();
                        var item = id == 0 ? null : tree.Find(id) ?? throw UnknownId(id);
                        var value = PropertyOf(item, name) ?? throw new DBusException(DBusErrors.InvalidArgs, $"The entry {id} has no property {name}.");
                        var reply = call.CreateReply("v");
                        reply.WriteVariant(value);
                        call.Reply(reply);
                        return true;
                    }
                case "Event":
                    {
                        var id = reader.ReadInt32();
                        var eventId = reader.ReadString();
                        if (id != 0 && tree.Find(id) is null) throw UnknownId(id);
                        if (eventId == "clicked") export.Choose(id);
                        call.ReplyEmpty();
                        return true;
                    }
                case "EventGroup":
                    {
                        var errors = new List<int>();
                        var end = reader.BeginArray(DBusType.Struct);
                        while (reader.HasNext(end))
                        {
                            reader.BeginStruct();
                            var id = reader.ReadInt32();
                            var eventId = reader.ReadString();
                            _ = reader.ReadVariant();
                            _ = reader.ReadUInt32();
                            if (id != 0 && tree.Find(id) is null)
                            {
                                errors.Add(id);
                                continue;
                            }
                            if (eventId == "clicked") export.Choose(id);
                        }
                        var reply = call.CreateReply("ai");
                        WriteIds(reply, errors);
                        call.Reply(reply);
                        return true;
                    }
                case "AboutToShow":
                    {
                        var id = reader.ReadInt32();
                        if (id != 0 && tree.Find(id) is null) throw UnknownId(id);
                        // The layout is always up to date: nothing to read again.
                        var reply = call.CreateReply("b");
                        reply.WriteBoolean(false);
                        call.Reply(reply);
                        return true;
                    }
                case "AboutToShowGroup":
                    {
                        var ids = ReadIds(ref reader);
                        var reply = call.CreateReply("aiai");
                        WriteIds(reply, []);
                        WriteIds(reply, [.. ids.Where(id => id != 0 && tree.Find(id) is null)]);
                        call.Reply(reply);
                        return true;
                    }
                default:
                    return false;
            }
        }

        public override void GetProperty(string path, DBusPropertyInfo property, DBusMessageWriter writer)
        {
            switch (property.Name)
            {
                case "Version":
                    writer.WriteUInt32(3);
                    break;
                case "TextDirection":
                    writer.WriteString(System.Globalization.CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? "rtl" : "ltr");
                    break;
                case "Status":
                    writer.WriteString("normal");
                    break;
                case "IconThemePath":
                    writer.WriteStringArray([]);
                    break;
                default:
                    base.GetProperty(path, property, writer);
                    break;
            }
        }

        private static DBusValue? PropertyOf(LinuxShellMenuItem? item, string name)
        {
            // The property as GetLayout would write it, or dbusmenu's default where it writes none.
            return (item, name) switch
            {
                (null, "children-display") => DBusValue.String("submenu"),
                (null, _) => null,
                ({ Kind: NativeMenuItemKind.Separator }, "type") => DBusValue.String("separator"),
                (_, "type") => DBusValue.String("standard"),
                ({ Kind: not NativeMenuItemKind.Separator }, "label") => DBusValue.String(Label(item.Text)),
                ({ Kind: not NativeMenuItemKind.Separator }, "icon-data") => item.IconData() is { } icon ? DBusValue.Bytes(icon) : null,
                (_, "enabled") => DBusValue.Boolean(item.IsEnabled),
                (_, "visible") => DBusValue.Boolean(item.IsVisible),
                ({ Kind: NativeMenuItemKind.Command, IsChecked: true }, "toggle-type") => DBusValue.String("checkmark"),
                ({ Kind: NativeMenuItemKind.Command, IsChecked: true }, "toggle-state") => DBusValue.Int32(1),
                ({ Kind: NativeMenuItemKind.Submenu }, "children-display") => DBusValue.String("submenu"),
                _ => null,
            };
        }

        private static List<int> ReadIds(ref DBusMessageReader reader)
        {
            var ids = new List<int>();
            var end = reader.BeginArray(DBusType.Int32);
            while (reader.HasNext(end)) ids.Add(reader.ReadInt32());
            return ids;
        }

        private static void WriteIds(DBusMessageWriter writer, List<int> ids)
        {
            writer.BeginArray();
            foreach (var id in ids) writer.WriteInt32(id);
            writer.EndArray();
        }

        private static DBusException UnknownId(int id) => new(DBusErrors.InvalidArgs, $"The menu has no entry {id}.");
    }
}
