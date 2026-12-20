namespace Cis.Interop.Linux;

/// <summary>
/// The rules for D-Bus names: object paths, interface and error names, member names and bus names (unique and
/// well-known). All are ASCII; all but object paths are at most 255 characters.
/// </summary>
internal static class DBusNames
{
    public const int MaxNameLength = 255;

    /// <summary>
    /// An object path: <c>/</c> alone, or elements of <c>[A-Za-z0-9_]</c>, each after a <c>/</c>, with no empty
    /// element and no trailing <c>/</c>.
    /// </summary>
    public static bool IsObjectPath(ReadOnlySpan<byte> path)
    {
        if (path.IsEmpty || path[0] != (byte)'/') return false;
        if (path.Length == 1) return true;
        var elementLength = 0;
        for (var i = 1; i < path.Length; i++)
        {
            var c = path[i];
            if (c == (byte)'/')
            {
                if (elementLength == 0) return false;
                elementLength = 0;
            }
            else if (IsElementCharacter(c, digitFirst: true, dash: false))
            {
                elementLength++;
            }
            else
            {
                return false;
            }
        }
        return elementLength > 0;
    }

    /// <summary>An interface (or error) name: two or more elements of <c>[A-Za-z_][A-Za-z0-9_]*</c> joined by dots.</summary>
    public static bool IsInterfaceName(ReadOnlySpan<byte> name) => IsDottedName(name, digitFirst: false, dash: false);

    /// <summary>An error name follows the rules of interface names.</summary>
    public static bool IsErrorName(ReadOnlySpan<byte> name) => IsInterfaceName(name);

    /// <summary>A member (method or signal) name: <c>[A-Za-z_][A-Za-z0-9_]*</c>, at most 255 characters.</summary>
    public static bool IsMemberName(ReadOnlySpan<byte> name)
    {
        if (name.IsEmpty || name.Length > MaxNameLength) return false;
        if (!IsElementCharacter(name[0], digitFirst: false, dash: false)) return false;
        foreach (var c in name)
            if (!IsElementCharacter(c, digitFirst: true, dash: false)) return false;
        return true;
    }

    /// <summary>
    /// A bus name: unique (<c>:</c>, then two or more dot-joined elements of <c>[A-Za-z0-9_-]</c>) or well-known (two
    /// or more dot-joined elements of <c>[A-Za-z_-][A-Za-z0-9_-]*</c>).
    /// </summary>
    public static bool IsBusName(ReadOnlySpan<byte> name)
    {
        if (name.Length > MaxNameLength) return false;
        return !name.IsEmpty && name[0] == (byte)':'
            ? IsDottedName(name[1..], digitFirst: true, dash: true, limit: MaxNameLength - 1)
            : IsDottedName(name, digitFirst: false, dash: true);
    }

    /// <summary>Whether <paramref name="name"/> is a unique connection name (it starts with <c>:</c>).</summary>
    public static bool IsUniqueName(ReadOnlySpan<char> name) => !name.IsEmpty && name[0] == ':';

    public static bool IsObjectPath(string path) => Check(path, IsObjectPath, int.MaxValue);

    public static bool IsInterfaceName(string name) => Check(name, IsInterfaceName, MaxNameLength);

    public static bool IsMemberName(string name) => Check(name, IsMemberName, MaxNameLength);

    public static bool IsBusName(string name) => Check(name, IsBusName, MaxNameLength);

    public static bool IsErrorName(string name) => Check(name, IsErrorName, MaxNameLength);

    public static void ValidateObjectPath(string path, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(path, parameterName);
        if (!IsObjectPath(path)) throw new ArgumentException($"\"{path}\" isn't a valid D-Bus object path.", parameterName);
    }

    public static void ValidateInterfaceName(string name, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(name, parameterName);
        if (!IsInterfaceName(name)) throw new ArgumentException($"\"{name}\" isn't a valid D-Bus interface name.", parameterName);
    }

    public static void ValidateMemberName(string name, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(name, parameterName);
        if (!IsMemberName(name)) throw new ArgumentException($"\"{name}\" isn't a valid D-Bus member name.", parameterName);
    }

    public static void ValidateBusName(string name, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(name, parameterName);
        if (!IsBusName(name)) throw new ArgumentException($"\"{name}\" isn't a valid D-Bus bus name.", parameterName);
    }

    public static void ValidateErrorName(string name, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(name, parameterName);
        if (!IsErrorName(name)) throw new ArgumentException($"\"{name}\" isn't a valid D-Bus error name.", parameterName);
    }

    private static bool IsDottedName(ReadOnlySpan<byte> name, bool digitFirst, bool dash, int limit = MaxNameLength)
    {
        if (name.IsEmpty || name.Length > limit) return false;
        var elements = 1;
        var elementLength = 0;
        foreach (var c in name)
        {
            if (c == (byte)'.')
            {
                if (elementLength == 0) return false;
                elements++;
                elementLength = 0;
            }
            else if (IsElementCharacter(c, digitFirst || elementLength > 0, dash))
            {
                elementLength++;
            }
            else
            {
                return false;
            }
        }
        return elementLength > 0 && elements >= 2;
    }

    private static bool IsElementCharacter(byte c, bool digitFirst, bool dash) =>
        c is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or (byte)'_'
        || (digitFirst && c is >= (byte)'0' and <= (byte)'9')
        || (dash && c == (byte)'-');

    private delegate bool SpanRule(ReadOnlySpan<byte> name);

    private static bool Check(string text, SpanRule rule, int limit)
    {
        if (text.Length > limit || !System.Text.Ascii.IsValid(text)) return false;
        Span<byte> stack = stackalloc byte[256];
        var bytes = text.Length <= stack.Length ? stack[..text.Length] : new byte[text.Length];
        for (var i = 0; i < text.Length; i++) bytes[i] = (byte)text[i];
        return rule(bytes);
    }
}
