using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Cis.Generators;

/// <summary>
/// Writes the C# bindings of the Wayland protocols the Linux backend speaks, from their XML descriptions, as
/// <c>wayland-scanner</c> writes C: for each interface, its table (<c>struct wl_interface</c>) in native memory, a
/// method for each request, an interface of default-implemented methods for its events with the dispatcher that
/// calls them, and its enums.
/// </summary>
/// <remarks>
/// <para>
/// The XML is checked in under <c>tools/Cis.Generators/Wayland</c>: <c>Protocols</c> are the ones the framework uses
/// (the core protocol from libwayland, the rest from wayland-protocols), written into Cis.Interop.Linux;
/// <c>TestProtocols</c> are what only the window tests speak, to stand in for the user's devices and input method
/// (from wlroots and wlr-protocols), written into the window tests.
/// </para>
/// <para>
/// The core protocol's tables are generated too, rather than taken from the ones libwayland-client exports: a request
/// is marshalled by the table of the object it is sent on, so the backend knows the messages of the versions it binds
/// even where the system's libwayland is older than they are. libwayland compares interfaces by name, so objects EGL
/// makes with its own tables mix with these.
/// </para>
/// <para>
/// Requests go through <c>wl_proxy_marshal_array_flags</c> (not the variadic <c>wl_proxy_marshal_flags</c>) and events
/// come through one dispatcher (<c>wl_proxy_add_dispatcher</c>), so the bindings need no native code. An event's
/// default handler releases what the event hands over: it closes a file descriptor and destroys a new object.
/// </para>
/// </remarks>
internal static class WaylandProtocols
{
    public const string LibraryDirectory = "tools/Cis.Generators/Wayland/Protocols";
    public const string TestDirectory = "tools/Cis.Generators/Wayland/TestProtocols";
    public const string LibraryOutput = "src/Cis.Interop.Linux/Wayland/Protocols";
    public const string TestOutput = "tests/Cis.Platform.Linux.WindowTests/Protocols";

    public static string Run(string[] args)
    {
        if (args.Length != 0) throw GeneratorException.Usage();
        var files = Generate();
        foreach (var (path, text) in files) Sources.Write(path, text);
        return $"{files.Count} files: {string.Join(", ", files.Keys)}";
    }

    /// <summary>
    /// The generated files, by their path in the repository. The checked-in files must be these
    /// (<c>Cis.Generators.Tests</c> checks).
    /// </summary>
    public static SortedDictionary<string, string> Generate()
    {
        var library = Load(LibraryDirectory);
        var tests = Load(TestDirectory);
        var enums = new Dictionary<string, string>(StringComparer.Ordinal);
        var classes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var protocol in library.Concat(tests))
        {
            foreach (var iface in protocol.Interfaces)
            {
                if (!classes.TryAdd(iface.Name, ClassName(iface.Name))) throw new GeneratorException($"interface {iface.Name} defined twice");
                foreach (var e in iface.Enums) enums[$"{iface.Name}.{e.Name}"] = $"{ClassName(iface.Name)}.{Pascal(e.Name)}";
            }
        }
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var protocol in library) files[$"{LibraryOutput}/{protocol.FileName}.g.cs"] = Write(protocol, LibraryDirectory, classes, enums);
        foreach (var protocol in tests) files[$"{TestOutput}/{protocol.FileName}.g.cs"] = Write(protocol, TestDirectory, classes, enums);
        return files;
    }

    // ---- the model --------------------------------------------------------------------------------------------

    private sealed record Protocol(string FileName, string Name, Interface[] Interfaces);

    private sealed record Interface(string Name, int Version, string? Summary, Message[] Requests, Message[] Events, Enum[] Enums);

    private sealed record Message(string Name, string? Type, int Since, string? Summary, Arg[] Args);

    private sealed record Arg(string Name, string Type, string? Interface, bool AllowNull, string? Enum, string? Summary);

    private sealed record Enum(string Name, bool Bitfield, string? Summary, Entry[] Entries);

    private sealed record Entry(string Name, uint Value, string? Summary);

    private static List<Protocol> Load(string directory)
    {
        var path = Sources.InRepository(directory);
        if (!Directory.Exists(path)) throw new GeneratorException($"{directory} is missing");
        var protocols = new List<Protocol>();
        foreach (var file in Directory.GetFiles(path, "*.xml").Order(StringComparer.Ordinal))
        {
            var root = XDocument.Load(file).Root ?? throw new GeneratorException($"{file} is empty");
            if (root.Name != "protocol") throw new GeneratorException($"{file} isn't a Wayland protocol");
            var interfaces = root.Elements("interface").Where(i => !s_deprecated.Contains(Attribute(i, "name"))).Select(i => new Interface(
                Attribute(i, "name"),
                int.Parse(Attribute(i, "version"), CultureInfo.InvariantCulture),
                Summary(i),
                [.. i.Elements("request").Select(LoadMessage)],
                [.. i.Elements("event").Select(LoadMessage)],
                [.. i.Elements("enum").Select(LoadEnum)])).ToArray();
            protocols.Add(new Protocol(Path.GetFileNameWithoutExtension(file), Attribute(root, "name"), interfaces));
        }
        return protocols;
    }

    /// <summary>Interfaces of the core protocol replaced long ago (by xdg-shell), never bound, so not written.</summary>
    private static readonly HashSet<string> s_deprecated = new(StringComparer.Ordinal) { "wl_shell", "wl_shell_surface" };

    private static Message LoadMessage(XElement m) => new(
        Attribute(m, "name"),
        (string?)m.Attribute("type"),
        m.Attribute("since") is { } since ? int.Parse(since.Value, CultureInfo.InvariantCulture) : 1,
        Summary(m),
        [.. m.Elements("arg").Select(a => new Arg(
            Attribute(a, "name"),
            Attribute(a, "type"),
            (string?)a.Attribute("interface"),
            (string?)a.Attribute("allow-null") == "true",
            (string?)a.Attribute("enum"),
            (string?)a.Attribute("summary")))]);

    private static Enum LoadEnum(XElement e) => new(
        Attribute(e, "name"),
        (string?)e.Attribute("bitfield") == "true",
        Summary(e),
        [.. e.Elements("entry").Select(x => new Entry(Attribute(x, "name"), ParseValue(Attribute(x, "value")), (string?)x.Attribute("summary")))]);

    private static uint ParseValue(string value) =>
        value.StartsWith("0x", StringComparison.Ordinal)
            ? uint.Parse(value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : uint.Parse(value, CultureInfo.InvariantCulture);

    private static string Attribute(XElement element, string name) =>
        (string?)element.Attribute(name) ?? throw new GeneratorException($"<{element.Name}> without {name}");

    private static string? Summary(XElement element) =>
        (string?)element.Element("description")?.Attribute("summary") ?? (string?)element.Attribute("summary");

    // ---- writing ----------------------------------------------------------------------------------------------

    private static string Write(Protocol protocol, string directory, Dictionary<string, string> classes, Dictionary<string, string> enums)
    {
        var o = new StringBuilder();
        o.Append(CultureInfo.InvariantCulture, $"""
            // <auto-generated>
            // Generated by tools/Cis.Generators (wayland-protocols) from {directory}/{protocol.FileName}.xml,
            // the protocol {protocol.Name}.
            // </auto-generated>

            #nullable enable

            namespace Cis.Interop.Linux;

            """);
        foreach (var iface in protocol.Interfaces) WriteInterface(o, iface, classes, enums);
        return o.ToString();
    }

    private static void WriteInterface(StringBuilder o, Interface iface, Dictionary<string, string> classes, Dictionary<string, string> enums)
    {
        var name = classes[iface.Name];
        var members = new HashSet<string>(StringComparer.Ordinal) { "Interface", "Version", "Listen", "IEvents", "Dispatcher" };
        o.Append('\n');
        Doc(o, "", iface.Summary ?? iface.Name, $"The interface <c>{iface.Name}</c>, version {iface.Version}.");
        o.Append(CultureInfo.InvariantCulture, $$"""
            internal static unsafe partial class {{name}}
            {
                /// <summary>The interface's table, for objects made with it.</summary>
                public static readonly WlInterface* Interface = WaylandProxies.Allocate();

                /// <summary>The highest version of the interface these bindings speak.</summary>
                public const uint Version = {{iface.Version}};

                static {{name}}() => WaylandProxies.Define(Interface, "{{iface.Name}}", {{iface.Version}},
                    [{{MessageTable(iface.Requests, classes)}}],
                    [{{MessageTable(iface.Events, classes)}}]);

            """);
        for (var i = 0; i < iface.Requests.Length; i++) WriteRequest(o, iface, iface.Requests[i], i, classes, enums, members);
        if (iface.Events.Length > 0) WriteEvents(o, iface, enums);
        foreach (var e in iface.Enums)
        {
            var enumName = Pascal(e.Name);
            if (!members.Add(enumName)) throw new GeneratorException($"{iface.Name}: enum {e.Name} has the name of another member");
            o.Append('\n');
            Doc(o, "    ", e.Summary ?? e.Name, null);
            if (e.Bitfield) o.Append("    [Flags]\n");
            o.Append(CultureInfo.InvariantCulture, $"    public enum {enumName} : uint\n    {{\n");
            foreach (var entry in e.Entries)
            {
                if (entry.Summary is not null) Doc(o, "        ", entry.Summary, null);
                var entryName = Pascal(entry.Name);
                if (char.IsDigit(entryName[0])) entryName = "_" + entryName;
                o.Append(CultureInfo.InvariantCulture, $"        {entryName} = {entry.Value},\n");
            }
            o.Append("    }\n");
        }
        o.Append("}\n");
    }

    private static string MessageTable(Message[] messages, Dictionary<string, string> classes)
    {
        if (messages.Length == 0) return "";
        var o = new StringBuilder();
        foreach (var m in messages)
        {
            var signature = new StringBuilder();
            if (m.Since > 1) signature.Append(m.Since.ToString(CultureInfo.InvariantCulture));
            var types = new List<string>();
            foreach (var a in m.Args)
            {
                if (a.AllowNull) signature.Append('?');
                if (a.Type == "new_id" && a.Interface is null)
                {
                    signature.Append("sun");
                    types.AddRange(["null", "null", "null"]);
                    continue;
                }
                signature.Append(a.Type switch
                {
                    "int" => 'i',
                    "uint" => 'u',
                    "fixed" => 'f',
                    "string" => 's',
                    "object" => 'o',
                    "new_id" => 'n',
                    "array" => 'a',
                    "fd" => 'h',
                    _ => throw new GeneratorException($"{m.Name}: argument type {a.Type}"),
                });
                types.Add(a.Interface is null ? "null" : $"{Class(classes, a.Interface)}.Interface");
            }
            o.Append(CultureInfo.InvariantCulture, $"\n            new(\"{m.Name}\", \"{signature}\", [{string.Join(", ", types)}]),");
        }
        o.Append("\n        ");
        return o.ToString();
    }

    private static void WriteRequest(
        StringBuilder o, Interface iface, Message m, int opcode, Dictionary<string, string> classes, Dictionary<string, string> enums,
        HashSet<string> members)
    {
        var name = Pascal(m.Name);
        if (!members.Add(name)) throw new GeneratorException($"{iface.Name}: request {m.Name} has the name of another member");
        var newId = m.Args.FirstOrDefault(a => a.Type == "new_id");
        var untyped = newId is not null && newId.Interface is null;
        var parameters = new List<string> { "nint proxy" };
        foreach (var a in m.Args)
        {
            if (a.Type == "new_id")
            {
                if (untyped) parameters.AddRange(["WlInterface* iface", "uint version"]);
                continue;
            }
            parameters.Add($"{RequestType(iface, a, enums)} {Identifier(a.Name)}");
        }
        if (m.Since > 1)
        {
            o.Append('\n');
            o.Append(CultureInfo.InvariantCulture, $"    /// <summary>The version from which <see cref=\"{name}\"/> may be sent.</summary>\n");
            o.Append(CultureInfo.InvariantCulture, $"    public const uint {name}Since = {m.Since};\n");
            members.Add(name + "Since");
        }
        o.Append('\n');
        Doc(o, "    ", m.Summary ?? m.Name, m.Type == "destructor" ? "Destroys the object." : null);
        o.Append(CultureInfo.InvariantCulture, $"    public static {(newId is null ? "void" : "nint")} {name}({string.Join(", ", parameters)})\n    {{\n");
        var count = m.Args.Sum(a => a.Type == "new_id" && untyped ? 4 : 1);
        o.Append(CultureInfo.InvariantCulture, $"        var args = stackalloc WlArgument[{Math.Max(count, 1)}];\n");
        var indent = "        ";
        var index = 0;
        var body = new StringBuilder();
        foreach (var a in m.Args)
        {
            var id = Identifier(a.Name);
            var local = id.TrimStart('@');
            switch (a.Type)
            {
                case "string":
                    o.Append(CultureInfo.InvariantCulture, $"{indent}Span<byte> {local}Buffer = stackalloc byte[256];\n");
                    o.Append(CultureInfo.InvariantCulture, $"{indent}fixed (byte* {local}Utf8 = {id} is null ? default : WaylandProxies.Utf8({id}, {local}Buffer))\n{indent}{{\n");
                    indent += "    ";
                    body.Append(CultureInfo.InvariantCulture, $"args[{index++}].S = {local}Utf8;\n");
                    break;
                case "array":
                    o.Append(CultureInfo.InvariantCulture, $"{indent}fixed (byte* {local}Data = {id})\n{indent}{{\n");
                    indent += "    ";
                    o.Append(CultureInfo.InvariantCulture, $"{indent}var {local}Array = new WlArray {{ Size = (nuint){id}.Length, Alloc = (nuint){id}.Length, Data = {local}Data }};\n");
                    body.Append(CultureInfo.InvariantCulture, $"args[{index++}].A = &{local}Array;\n");
                    break;
                case "new_id" when untyped:
                    body.Append(CultureInfo.InvariantCulture, $"args[{index++}].S = iface->Name;\n");
                    body.Append(CultureInfo.InvariantCulture, $"args[{index++}].U = version;\n");
                    body.Append(CultureInfo.InvariantCulture, $"args[{index++}].O = 0;\n");
                    break;
                case "new_id":
                    body.Append(CultureInfo.InvariantCulture, $"args[{index++}].O = 0;\n");
                    break;
                case "int":
                    body.Append(CultureInfo.InvariantCulture, $"args[{index++}].I = {(a.Enum is not null && Resolve(iface, a.Enum, enums) is not null ? $"(int){id}" : id)};\n");
                    break;
                case "uint":
                    body.Append(CultureInfo.InvariantCulture, $"args[{index++}].U = {(a.Enum is not null && Resolve(iface, a.Enum, enums) is not null ? $"(uint){id}" : id)};\n");
                    break;
                case "fixed":
                    body.Append(CultureInfo.InvariantCulture, $"args[{index++}].I = WlArgument.ToFixed({id});\n");
                    break;
                case "fd":
                    body.Append(CultureInfo.InvariantCulture, $"args[{index++}].I = {id};\n");
                    break;
                case "object":
                    body.Append(CultureInfo.InvariantCulture, $"args[{index++}].O = {id};\n");
                    break;
                default:
                    throw new GeneratorException($"{m.Name}: argument type {a.Type}");
            }
        }
        foreach (var line in body.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)) o.Append(indent).Append(line).Append('\n');
        var created = newId is null ? "null" : untyped ? "iface" : $"{Class(classes, newId.Interface!)}.Interface";
        var version = untyped ? "version" : "WaylandProxies.VersionOf(proxy)";
        var flags = m.Type == "destructor" ? "WaylandClient.MarshalFlagDestroy" : "0";
        if (m.Type == "destructor") o.Append(indent).Append("WaylandProxies.Forget(proxy);\n");
        o.Append(indent).Append(newId is null ? "" : "return ")
            .Append(CultureInfo.InvariantCulture, $"WaylandClient.wl_proxy_marshal_array_flags(proxy, {opcode}, {created}, {version}, {flags}, args);\n");
        while (indent.Length > 8)
        {
            indent = indent[..^4];
            o.Append(indent).Append("}\n");
        }
        o.Append("    }\n");
    }

    private static void WriteEvents(StringBuilder o, Interface iface, Dictionary<string, string> enums)
    {
        o.Append('\n');
        o.Append(CultureInfo.InvariantCulture, $"    /// <summary>The events of <c>{iface.Name}</c>; each one not handled releases what it hands over.</summary>\n");
        o.Append("    public interface IEvents\n    {\n");
        var first = true;
        foreach (var m in iface.Events)
        {
            if (!first) o.Append('\n');
            first = false;
            Doc(o, "        ", m.Summary ?? m.Name, null);
            var parameters = new List<string> { "nint proxy" };
            parameters.AddRange(m.Args.Select(a => $"{EventType(iface, a, enums)} {Identifier(a.Name)}"));
            var release = m.Args.FirstOrDefault(a => a.Type is "fd" or "new_id");
            var body = release is null ? "{ }"
                : release.Type == "fd" ? $"=> WaylandProxies.CloseUnhandled({Identifier(release.Name)});"
                : $"=> WaylandProxies.DestroyUnhandled({Identifier(release.Name)});";
            if (m.Args.Count(a => a.Type is "fd" or "new_id") > 1) throw new GeneratorException($"{iface.Name}.{m.Name}: more than one argument to release");
            o.Append(CultureInfo.InvariantCulture, $"        void {Pascal(m.Name)}({string.Join(", ", parameters)}) {body}\n");
        }
        o.Append("    }\n\n");
        o.Append("    /// <summary>Makes <paramref name=\"events\"/> receive the events of <paramref name=\"proxy\"/>.</summary>\n");
        o.Append("    public static void Listen(nint proxy, IEvents events) => WaylandProxies.Listen(proxy, new Dispatcher(events));\n\n");
        o.Append("    private sealed class Dispatcher(IEvents events) : IWaylandDispatcher\n    {\n");
        o.Append("        public void Dispatch(nint proxy, uint opcode, WlArgument* args)\n        {\n            switch (opcode)\n            {\n");
        for (var i = 0; i < iface.Events.Length; i++)
        {
            var m = iface.Events[i];
            var values = new List<string> { "proxy" };
            for (var a = 0; a < m.Args.Length; a++) values.Add(EventValue(iface, m.Args[a], a, enums));
            o.Append(CultureInfo.InvariantCulture, $"                case {i}:\n                    events.{Pascal(m.Name)}({string.Join(", ", values)});\n                    break;\n");
        }
        o.Append("            }\n        }\n    }\n");
    }

    private static string RequestType(Interface iface, Arg a, Dictionary<string, string> enums)
    {
        if (a.Enum is not null && a.Type is "int" or "uint" && Resolve(iface, a.Enum, enums) is { } e) return e;
        return a.Type switch
        {
            "int" => "int",
            "uint" => "uint",
            "fixed" => "double",
            "string" => a.AllowNull ? "string?" : "string",
            "object" => "nint",
            "array" => "ReadOnlySpan<byte>",
            "fd" => "int",
            _ => throw new GeneratorException($"argument type {a.Type}"),
        };
    }

    private static string EventType(Interface iface, Arg a, Dictionary<string, string> enums)
    {
        if (a.Enum is not null && a.Type is "int" or "uint" && Resolve(iface, a.Enum, enums) is { } e) return e;
        return a.Type switch
        {
            "int" => "int",
            "uint" => "uint",
            "fixed" => "double",
            "string" => "string?",
            "object" => "nint",
            "new_id" => "nint",
            "array" => "ReadOnlySpan<byte>",
            "fd" => "int",
            _ => throw new GeneratorException($"argument type {a.Type}"),
        };
    }

    private static string EventValue(Interface iface, Arg a, int index, Dictionary<string, string> enums)
    {
        if (a.Enum is not null && a.Type is "int" or "uint" && Resolve(iface, a.Enum, enums) is { } e)
            return a.Type == "int" ? $"({e})args[{index}].I" : $"({e})args[{index}].U";
        return a.Type switch
        {
            "int" or "fd" => $"args[{index}].I",
            "uint" => $"args[{index}].U",
            "fixed" => $"WlArgument.FromFixed(args[{index}].I)",
            "string" => $"WaylandProxies.String(args[{index}].S)",
            "object" or "new_id" => $"args[{index}].O",
            "array" => $"WlArray.Bytes(args[{index}].A)",
            _ => throw new GeneratorException($"argument type {a.Type}"),
        };
    }

    /// <summary>An enum's name qualified by its interface: unqualified ones are the message's own interface's.</summary>
    private static string QualifiedEnum(string iface, string name) => name.Contains('.', StringComparison.Ordinal) ? name : $"{iface}.{name}";

    private static string? Resolve(Interface iface, string name, Dictionary<string, string> enums) =>
        enums.TryGetValue(QualifiedEnum(iface.Name, name), out var e) ? e : throw new GeneratorException($"{iface.Name}: no enum {name}");

    private static string Class(Dictionary<string, string> classes, string iface) =>
        classes.TryGetValue(iface, out var name) ? name : throw new GeneratorException($"no interface {iface}");

    private static string ClassName(string name) => Pascal(name);

    private static string Pascal(string name)
    {
        var o = new StringBuilder();
        foreach (var part in name.Split('_', StringSplitOptions.RemoveEmptyEntries))
            o.Append(char.ToUpperInvariant(part[0])).Append(part.AsSpan(1));
        return o.ToString();
    }

    private static readonly HashSet<string> s_keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
        "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
        "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected",
        "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
        "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort",
        "using", "virtual", "void", "volatile", "while",
    };

    /// <summary>Names the generated methods use themselves, which an argument's name is suffixed not to hide.</summary>
    private static readonly HashSet<string> s_taken = new(StringComparer.Ordinal) { "proxy", "args", "events", "iface", "version" };

    private static string Identifier(string name)
    {
        var p = Pascal(name);
        var camel = char.ToLowerInvariant(p[0]) + p[1..];
        if (s_taken.Contains(camel)) return camel + "Value";
        return s_keywords.Contains(camel) ? "@" + camel : camel;
    }

    private static void Doc(StringBuilder o, string indent, string summary, string? remarks)
    {
        var text = Escape(summary.Trim());
        if (text.Length > 0) text = char.ToUpperInvariant(text[0]) + text[1..];
        if (!text.EndsWith('.')) text += ".";
        o.Append(CultureInfo.InvariantCulture, $"{indent}/// <summary>{text}{(remarks is null ? "" : " " + remarks)}</summary>\n");
    }

    private static string Escape(string text) =>
        string.Join(' ', text.Split([' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);
}
