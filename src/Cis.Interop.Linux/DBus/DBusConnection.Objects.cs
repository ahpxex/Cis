using System.Security;
using System.Text;

namespace Cis.Interop.Linux;

// Exported objects: registrations by path and by subtree, dispatching calls to them, and the standard interfaces
// (Peer on every path; Introspectable and Properties on every exported object).
internal sealed partial class DBusConnection
{
    public const string PeerInterface = "org.freedesktop.DBus.Peer";
    public const string IntrospectableInterface = "org.freedesktop.DBus.Introspectable";
    public const string PropertiesInterface = "org.freedesktop.DBus.Properties";

    private static string? s_machineId;

    private readonly Dictionary<string, DBusObject> _objects = new(StringComparer.Ordinal);

    /// <summary>The subtrees, deepest first, so the first that contains a path is the one it belongs to.</summary>
    private (string Path, DBusObject Object)[] _trees = [];

    internal bool IsDisposed
    {
        get
        {
            lock (_stateLock) return _disposed;
        }
    }

    /// <summary>
    /// Exports <paramref name="obj"/> at exactly <paramref name="path"/> until the result is disposed: calls to the
    /// path go to its interfaces, and others can introspect it.
    /// </summary>
    public IDisposable RegisterObject(string path, DBusObject obj)
    {
        DBusNames.ValidateObjectPath(path, nameof(path));
        ArgumentNullException.ThrowIfNull(obj);
        lock (_stateLock)
        {
            if (!_objects.TryAdd(path, obj)) throw new InvalidOperationException($"An object is already registered at {path}.");
        }
        return new Registration(this, path, obj, tree: false);
    }

    /// <summary>
    /// Exports <paramref name="obj"/> for <paramref name="path"/> and every path under it (an object registered at
    /// exactly a path under it takes that path), until the result is disposed: the object says for each path whether
    /// there is an object there and with what interfaces.
    /// </summary>
    public IDisposable RegisterObjectTree(string path, DBusObject obj)
    {
        DBusNames.ValidateObjectPath(path, nameof(path));
        ArgumentNullException.ThrowIfNull(obj);
        lock (_stateLock)
        {
            foreach (var tree in _trees)
                if (tree.Path == path) throw new InvalidOperationException($"A tree is already registered at {path}.");
            _trees = [.. _trees.Append((Path: path, Object: obj)).OrderByDescending(tree => tree.Path.Length)];
        }
        return new Registration(this, path, obj, tree: true);
    }

    /// <summary>
    /// Emits <c>org.freedesktop.DBus.Properties.PropertiesChanged</c> for the object at <paramref name="path"/>: the
    /// new values of <paramref name="changed"/>, and the names of <paramref name="invalidated"/> properties whose
    /// new values aren't sent.
    /// </summary>
    public void EmitPropertiesChanged(string path, string @interface, ReadOnlySpan<KeyValuePair<string, DBusValue>> changed, ReadOnlySpan<string> invalidated = default)
    {
        var signal = DBusMessageWriter.Signal(path, PropertiesInterface, "PropertiesChanged", "sa{sv}as");
        try
        {
            signal.WriteString(@interface);
            signal.BeginArray();
            foreach (var (name, value) in changed)
            {
                signal.BeginDictEntry();
                signal.WriteString(name);
                signal.WriteVariant(value);
                signal.EndDictEntry();
            }
            signal.EndArray();
            signal.WriteStringArray(invalidated);
        }
        catch
        {
            signal.Dispose();
            throw;
        }
        Send(signal);
    }

    private void Unregister(Registration registration)
    {
        lock (_stateLock)
        {
            if (!registration.Tree)
            {
                if (_objects.TryGetValue(registration.Path, out var current) && current == registration.Object) _objects.Remove(registration.Path);
                return;
            }
            _trees = [.. _trees.Where(tree => tree.Path != registration.Path || tree.Object != registration.Object)];
        }
    }

    /// <summary>Answers a call to an exported object; on the delivery context. Disposes the message.</summary>
    private void DispatchCall(DBusMessage message)
    {
        var call = new DBusMethodCall(this, message);
        try
        {
            if (!IsDisposed) HandleCall(call);
        }
        catch (DBusException exception)
        {
            call.ReplyError(exception.ErrorName, exception.ErrorMessage);
        }
        catch (InvalidDBusMessageException exception)
        {
            // The handler read arguments the caller didn't send.
            call.ReplyError(DBusErrors.InvalidArgs, exception.Message);
        }
        catch (Exception)
        {
            // The application's handler failed, a bug in it: the caller hears only that it failed (the exception's
            // message may tell another process what isn't its business), and the failure goes on to the application,
            // on the delivery context, as any of its bugs does.
            call.ReplyError(DBusErrors.Failed, "The method failed.");
            throw;
        }
        finally
        {
            message.Dispose();
        }
    }

    private void HandleCall(DBusMethodCall call)
    {
        var message = call.Message;
        var @interface = call.Interface;
        // Peer works on any path, object or not.
        if (@interface == PeerInterface || (@interface is null && call.Member is "Ping" or "GetMachineId"))
        {
            HandlePeer(call);
            return;
        }
        var obj = FindObject(call.Path);
        var interfaces = obj?.GetInterfaces(call.Path);
        if (interfaces is null)
        {
            // Only the nodes above exported objects are there, to be introspected on the way to them.
            var children = ChildNodes(call.Path, obj);
            if (@interface == IntrospectableInterface && call.Member == "Introspect" && children.Count > 0)
            {
                ReplyIntrospection(call, interfaces: null, children);
                return;
            }
            call.ReplyError(DBusErrors.UnknownObject, $"There is no object at {call.Path}.");
            return;
        }
        if (@interface == IntrospectableInterface || (@interface is null && call.Member == "Introspect"))
        {
            if (call.Member != "Introspect") throw UnknownMethod(call);
            ReplyIntrospection(call, interfaces, ChildNodes(call.Path, obj));
            return;
        }
        if (@interface == PropertiesInterface)
        {
            HandleProperties(call, interfaces);
            return;
        }
        foreach (var candidate in interfaces)
        {
            if (@interface is not null && candidate.Info.Name != @interface) continue;
            var method = candidate.Info.FindMethod(call.Member);
            if (method is null && @interface is null) continue;
            if (method is not null && !message.HasSignature(method.InSignature))
                throw new DBusException(DBusErrors.InvalidArgs, $"{candidate.Info.Name}.{call.Member} takes \"{method.InSignature}\", not \"{message.Signature}\".");
            if (!candidate.HandleCall(call)) throw UnknownMethod(call);
            return;
        }
        if (@interface is not null) throw new DBusException(DBusErrors.UnknownInterface, $"The object at {call.Path} has no interface {@interface}.");
        throw UnknownMethod(call);
    }

    private static DBusException UnknownMethod(DBusMethodCall call) =>
        new(DBusErrors.UnknownMethod, $"The object at {call.Path} has no method {(call.Interface is null ? "" : call.Interface + ".")}{call.Member} taking \"{call.Message.Signature}\".");

    private static void HandlePeer(DBusMethodCall call)
    {
        switch (call.Member)
        {
            case "Ping" when call.Message.HasSignature(""):
                call.ReplyEmpty();
                return;
            case "GetMachineId" when call.Message.HasSignature(""):
                var id = MachineId() ?? throw new DBusException(DBusErrors.Failed, "This machine has no machine ID (/etc/machine-id).");
                var reply = call.CreateReply("s");
                reply.WriteString(id);
                call.Reply(reply);
                return;
            default:
                throw UnknownMethod(call);
        }
    }

    private static string? MachineId()
    {
        if (s_machineId is not null) return s_machineId;
        foreach (var path in (ReadOnlySpan<string>)["/etc/machine-id", "/var/lib/dbus/machine-id"])
        {
            try
            {
                var id = File.ReadAllText(path).Trim();
                if (id.Length == 32 && id.All(char.IsAsciiHexDigit)) return s_machineId = id;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
        return null;
    }

    private static void HandleProperties(DBusMethodCall call, IReadOnlyList<DBusInterface> interfaces)
    {
        var message = call.Message;
        var reader = message.GetReader();
        switch (call.Member)
        {
            case "Get" when message.HasSignature("ss"):
                {
                    var (target, property) = FindProperty(call, interfaces, reader.ReadString(), reader.ReadString());
                    if (!property.IsReadable) throw new DBusException(DBusErrors.AccessDenied, $"{target.Info.Name}.{property.Name} can't be read.");
                    var reply = call.CreateReply("v");
                    try
                    {
                        reply.BeginVariant(property.Signature);
                        target.GetProperty(call.Path, property, reply);
                        reply.EndVariant();
                    }
                    catch
                    {
                        reply.Dispose();
                        throw;
                    }
                    call.Reply(reply);
                    return;
                }
            case "GetAll" when message.HasSignature("s"):
                {
                    var name = reader.ReadString();
                    var target = interfaces.FirstOrDefault(candidate => candidate.Info.Name == name)
                        ?? throw new DBusException(DBusErrors.UnknownInterface, $"The object at {call.Path} has no interface {name}.");
                    var reply = call.CreateReply("a{sv}");
                    try
                    {
                        reply.BeginArray();
                        foreach (var property in target.Info.Properties)
                        {
                            if (!property.IsReadable) continue;
                            reply.BeginDictEntry();
                            reply.WriteString(property.Name);
                            reply.BeginVariant(property.Signature);
                            target.GetProperty(call.Path, property, reply);
                            reply.EndVariant();
                            reply.EndDictEntry();
                        }
                        reply.EndArray();
                    }
                    catch
                    {
                        reply.Dispose();
                        throw;
                    }
                    call.Reply(reply);
                    return;
                }
            case "Set" when message.HasSignature("ssv"):
                {
                    var (target, property) = FindProperty(call, interfaces, reader.ReadString(), reader.ReadString());
                    if (!property.IsWritable) throw new DBusException(DBusErrors.PropertyReadOnly, $"{target.Info.Name}.{property.Name} can't be set.");
                    var value = reader.ReadVariant();
                    if (value.Signature != property.Signature)
                        throw new DBusException(DBusErrors.InvalidArgs, $"{target.Info.Name}.{property.Name} is of type \"{property.Signature}\", not \"{value.Signature}\".");
                    target.SetProperty(call.Path, property, value);
                    call.ReplyEmpty();
                    return;
                }
            default:
                throw UnknownMethod(call);
        }
    }

    private static (DBusInterface Interface, DBusPropertyInfo Property) FindProperty(DBusMethodCall call, IReadOnlyList<DBusInterface> interfaces, string interfaceName, string name)
    {
        foreach (var candidate in interfaces)
        {
            if (candidate.Info.Name != interfaceName) continue;
            var property = candidate.Info.FindProperty(name) ?? throw new DBusException(DBusErrors.UnknownProperty, $"{interfaceName} has no property {name}.");
            return (candidate, property);
        }
        throw new DBusException(DBusErrors.UnknownInterface, $"The object at {call.Path} has no interface {interfaceName}.");
    }

    /// <summary>The object registered at <paramref name="path"/>, or the tree it is in.</summary>
    private DBusObject? FindObject(string path)
    {
        lock (_stateLock)
        {
            if (_objects.TryGetValue(path, out var obj)) return obj;
            foreach (var (treePath, tree) in _trees)
                if (IsAtOrUnder(path, treePath)) return tree;
        }
        return null;
    }

    /// <summary>The names of the nodes just under <paramref name="path"/>: registered objects and trees below it, and what its tree lists.</summary>
    private SortedSet<string> ChildNodes(string path, DBusObject? obj)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        var prefix = path == "/" ? "/" : path + "/";
        lock (_stateLock)
        {
            foreach (var registered in _objects.Keys) AddChild(names, prefix, registered);
            foreach (var (treePath, _) in _trees) AddChild(names, prefix, treePath);
        }
        obj?.GetChildNodes(path, names);
        return names;
    }

    private static void AddChild(SortedSet<string> names, string prefix, string registered)
    {
        if (registered.Length <= prefix.Length || !registered.StartsWith(prefix, StringComparison.Ordinal)) return;
        var end = registered.IndexOf('/', prefix.Length);
        names.Add(end < 0 ? registered[prefix.Length..] : registered[prefix.Length..end]);
    }

    private static bool IsAtOrUnder(string path, string ancestor) =>
        ancestor == "/" || path == ancestor || (path.Length > ancestor.Length && path.StartsWith(ancestor, StringComparison.Ordinal) && path[ancestor.Length] == '/');

    private static void ReplyIntrospection(DBusMethodCall call, IReadOnlyList<DBusInterface>? interfaces, SortedSet<string> children)
    {
        var xml = new StringBuilder();
        xml.Append("<!DOCTYPE node PUBLIC \"-//freedesktop//DTD D-BUS Object Introspection 1.0//EN\"\n");
        xml.Append(" \"http://www.freedesktop.org/standards/dbus/1.0/introspect.dtd\">\n");
        xml.Append("<node>\n");
        if (interfaces is not null)
        {
            foreach (var info in s_standardInterfaces) AppendInterface(xml, info);
            foreach (var candidate in interfaces) AppendInterface(xml, candidate.Info);
        }
        foreach (var child in children) xml.Append("  <node name=\"").Append(Escape(child)).Append("\"/>\n");
        xml.Append("</node>\n");
        var reply = call.CreateReply("s");
        reply.WriteString(xml.ToString());
        call.Reply(reply);
    }

    private static void AppendInterface(StringBuilder xml, DBusInterfaceInfo info)
    {
        xml.Append("  <interface name=\"").Append(info.Name).Append("\">\n");
        foreach (var method in info.Methods)
        {
            xml.Append("    <method name=\"").Append(method.Name).Append("\">\n");
            foreach (var arg in method.InArgs) AppendArg(xml, arg, "in");
            foreach (var arg in method.OutArgs) AppendArg(xml, arg, "out");
            xml.Append("    </method>\n");
        }
        foreach (var signal in info.Signals)
        {
            xml.Append("    <signal name=\"").Append(signal.Name).Append("\">\n");
            foreach (var arg in signal.Args) AppendArg(xml, arg, direction: null);
            xml.Append("    </signal>\n");
        }
        foreach (var property in info.Properties)
        {
            var access = property.Access switch
            {
                DBusPropertyAccess.Read => "read",
                DBusPropertyAccess.Write => "write",
                _ => "readwrite",
            };
            xml.Append("    <property name=\"").Append(property.Name).Append("\" type=\"").Append(Escape(property.Signature))
                .Append("\" access=\"").Append(access).Append("\"/>\n");
        }
        xml.Append("  </interface>\n");
    }

    private static void AppendArg(StringBuilder xml, DBusArgInfo arg, string? direction)
    {
        xml.Append("      <arg name=\"").Append(Escape(arg.Name)).Append("\" type=\"").Append(Escape(arg.Signature)).Append('"');
        if (direction is not null) xml.Append(" direction=\"").Append(direction).Append('"');
        xml.Append("/>\n");
    }

    private static string Escape(string text) => SecurityElement.Escape(text);

    /// <summary>The standard interfaces every exported object has, as introspection lists them.</summary>
    private static readonly DBusInterfaceInfo[] s_standardInterfaces =
    [
        new(PeerInterface,
            [new("Ping"), new("GetMachineId", outArgs: [new("machine_uuid", "s")])]),
        new(IntrospectableInterface,
            [new("Introspect", outArgs: [new("xml_data", "s")])]),
        new(PropertiesInterface,
            [
                new("Get", [new("interface_name", "s"), new("property_name", "s")], [new("value", "v")]),
                new("GetAll", [new("interface_name", "s")], [new("properties", "a{sv}")]),
                new("Set", [new("interface_name", "s"), new("property_name", "s"), new("value", "v")]),
            ],
            [new("PropertiesChanged", [new("interface_name", "s"), new("changed_properties", "a{sv}"), new("invalidated_properties", "as")])]),
    ];

    private sealed class Registration(DBusConnection connection, string path, DBusObject obj, bool tree) : IDisposable
    {
        private int _disposed;

        public string Path { get; } = path;

        public DBusObject Object { get; } = obj;

        public bool Tree { get; } = tree;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) connection.Unregister(this);
        }
    }
}
