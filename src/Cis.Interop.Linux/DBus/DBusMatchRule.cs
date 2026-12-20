using System.Text;

namespace Cis.Interop.Linux;

/// <summary>
/// Which signals a subscription takes (a match rule of type <c>signal</c>): any of sender, interface, member, path or
/// path namespace, destination, string arguments by index, object-path arguments and an argument-0 namespace. The bus
/// sends the connection what any of its rules match; the connection then gives each subscription the signals its own
/// rule matches, judged the way the bus judges.
/// </summary>
internal sealed class DBusMatchRule
{
    /// <summary>The highest argument index a rule can name.</summary>
    public const int MaxArgIndex = 63;

    /// <summary>The sending connection: a unique name, or a well-known name, which matches its current owner.</summary>
    public string? Sender { get; init; }

    public string? Interface { get; init; }

    public string? Member { get; init; }

    /// <summary>The emitting object's exact path.</summary>
    public string? Path { get; init; }

    /// <summary>The emitting object's path, or one under it (<c>/a</c> matches <c>/a</c> and <c>/a/b</c>, not <c>/ab</c>).</summary>
    public string? PathNamespace { get; init; }

    /// <summary>The connection a unicast signal is addressed to.</summary>
    public string? Destination { get; init; }

    /// <summary>String arguments that must be equal, by index (<c>argN</c>).</summary>
    public Dictionary<int, string> Args { get; } = [];

    /// <summary>
    /// String or object-path arguments that must be equal, or where either ends in <c>/</c>, one a prefix of the
    /// other (<c>argNpath</c>).
    /// </summary>
    public Dictionary<int, string> ArgPaths { get; } = [];

    /// <summary>A string first argument that is this bus or interface name, or one under it after a dot (<c>arg0namespace</c>).</summary>
    public string? Arg0Namespace { get; init; }

    /// <summary>Throws <see cref="ArgumentException"/> unless every part of the rule is well formed.</summary>
    public void Validate()
    {
        if (Sender is not null) DBusNames.ValidateBusName(Sender, nameof(Sender));
        if (Interface is not null) DBusNames.ValidateInterfaceName(Interface, nameof(Interface));
        if (Member is not null) DBusNames.ValidateMemberName(Member, nameof(Member));
        if (Path is not null) DBusNames.ValidateObjectPath(Path, nameof(Path));
        if (PathNamespace is not null) DBusNames.ValidateObjectPath(PathNamespace, nameof(PathNamespace));
        if (Path is not null && PathNamespace is not null) throw new ArgumentException("A rule has a path or a path namespace, not both.");
        if (Destination is not null) DBusNames.ValidateBusName(Destination, nameof(Destination));
        foreach (var (index, value) in Args.Concat(ArgPaths))
        {
            if (index is < 0 or > MaxArgIndex) throw new ArgumentException($"Argument indexes are 0 to {MaxArgIndex}, not {index}.");
            DBusMessageWriter.ValidateString(value, "value");
        }
        foreach (var index in Args.Keys)
            if (ArgPaths.ContainsKey(index)) throw new ArgumentException($"Argument {index} is matched as a string and as a path.");
        if (Arg0Namespace is not null)
        {
            if (Args.ContainsKey(0) || ArgPaths.ContainsKey(0)) throw new ArgumentException("Argument 0 is matched twice.");
            // A namespace is a bus or interface name, or a single element of one.
            if (!DBusNames.IsBusName(Arg0Namespace) && !DBusNames.IsMemberName(Arg0Namespace))
                throw new ArgumentException($"\"{Arg0Namespace}\" isn't a name namespace.", nameof(Arg0Namespace));
        }
    }

    /// <summary>Whether <paramref name="sender"/> is a name that signals carry as is: a unique name, or the bus's own.</summary>
    internal static bool IsLiteralSender(string sender) => DBusNames.IsUniqueName(sender) || sender == DBusConnection.BusName;

    /// <summary>
    /// Whether the rule matches <paramref name="message"/>, a signal; <paramref name="senderOwner"/> is the current
    /// owner of a well-known <see cref="Sender"/> (null when it has none).
    /// </summary>
    public bool Matches(DBusMessage message, string? senderOwner)
    {
        if (message.Type != DBusMessageType.Signal) return false;
        if (Sender is not null)
        {
            var expected = IsLiteralSender(Sender) ? Sender : senderOwner;
            if (expected is null || !Ascii.Equals(message.SenderUtf8, expected)) return false;
        }
        if (Interface is not null && !Ascii.Equals(message.InterfaceUtf8, Interface)) return false;
        if (Member is not null && !Ascii.Equals(message.MemberUtf8, Member)) return false;
        if (Path is not null && !Ascii.Equals(message.PathUtf8, Path)) return false;
        if (PathNamespace is not null && !IsInPathNamespace(message.PathUtf8, PathNamespace)) return false;
        if (Destination is not null && message.Destination != Destination) return false;
        return (Args.Count == 0 && ArgPaths.Count == 0 && Arg0Namespace is null) || ArgumentsMatch(message);
    }

    private bool ArgumentsMatch(DBusMessage message)
    {
        var reader = message.GetReader();
        var signature = message.SignatureUtf8;
        var remaining = Args.Count + ArgPaths.Count + (Arg0Namespace is null ? 0 : 1);
        var index = 0;
        for (var start = 0; start < signature.Length && remaining > 0; index++)
        {
            var end = DBusSignature.CompleteTypeEnd(signature, start);
            var type = signature[start];
            var wanted = Args.TryGetValue(index, out var arg);
            var wantedPath = ArgPaths.TryGetValue(index, out var argPath);
            var wantedNamespace = index == 0 && Arg0Namespace is not null;
            if (!wanted && !wantedPath && !wantedNamespace)
            {
                reader.Skip(signature[start..end]);
                start = end;
                continue;
            }
            remaining--;
            if (wanted)
            {
                if (type != (byte)'s' || reader.ReadString() != arg) return false;
            }
            else if (wantedPath)
            {
                if (type is not ((byte)'s' or (byte)'o')) return false;
                var value = type == (byte)'s' ? reader.ReadString() : reader.ReadObjectPath();
                if (!PathsMatch(value, argPath!)) return false;
            }
            else
            {
                if (type != (byte)'s') return false;
                var value = reader.ReadString();
                if (value != Arg0Namespace && !(value.StartsWith(Arg0Namespace!, StringComparison.Ordinal) && value.Length > Arg0Namespace!.Length && value[Arg0Namespace.Length] == '.'))
                    return false;
            }
            start = end;
        }
        // An argument the rule names but the signal doesn't have means no match.
        return remaining == 0;
    }

    private static bool PathsMatch(string value, string rule) =>
        value == rule
        || (rule.EndsWith('/') && value.StartsWith(rule, StringComparison.Ordinal))
        || (value.EndsWith('/') && rule.StartsWith(value, StringComparison.Ordinal));

    private static bool IsInPathNamespace(ReadOnlySpan<byte> path, string space)
    {
        if (space == "/") return true;
        if (path.Length < space.Length || !Ascii.Equals(path[..space.Length], space)) return false;
        return path.Length == space.Length || path[space.Length] == (byte)'/';
    }

    /// <summary>The rule as the bus's <c>AddMatch</c> takes it.</summary>
    public override string ToString()
    {
        var text = new StringBuilder("type='signal'");
        Append(text, "sender", Sender);
        Append(text, "interface", Interface);
        Append(text, "member", Member);
        Append(text, "path", Path);
        Append(text, "path_namespace", PathNamespace);
        Append(text, "destination", Destination);
        foreach (var (index, value) in Args.OrderBy(pair => pair.Key)) Append(text, $"arg{index}", value);
        foreach (var (index, value) in ArgPaths.OrderBy(pair => pair.Key)) Append(text, $"arg{index}path", value);
        Append(text, "arg0namespace", Arg0Namespace);
        return text.ToString();
    }

    private static void Append(StringBuilder text, string key, string? value)
    {
        if (value is null) return;
        // Within quotes nothing is special; an apostrophe ends the quote, is written escaped, and the quote reopens.
        text.Append(',').Append(key).Append("='").Append(value.Replace("'", "'\\''", StringComparison.Ordinal)).Append('\'');
    }
}
