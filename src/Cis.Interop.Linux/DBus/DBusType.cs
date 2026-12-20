namespace Cis.Interop.Linux;

/// <summary>A D-Bus type code: the character that stands for the type in a signature.</summary>
internal enum DBusType : byte
{
    Invalid = 0,
    Byte = (byte)'y',
    Boolean = (byte)'b',
    Int16 = (byte)'n',
    UInt16 = (byte)'q',
    Int32 = (byte)'i',
    UInt32 = (byte)'u',
    Int64 = (byte)'x',
    UInt64 = (byte)'t',
    Double = (byte)'d',
    String = (byte)'s',
    ObjectPath = (byte)'o',
    Signature = (byte)'g',
    UnixFd = (byte)'h',
    Array = (byte)'a',
    Variant = (byte)'v',

    /// <summary>A struct; its signature is in parentheses, <c>(...)</c>.</summary>
    Struct = (byte)'(',

    /// <summary>A dictionary entry, only as an array's element; its signature is in braces, <c>{kv}</c>.</summary>
    DictEntry = (byte)'{',
}

/// <summary>Facts about <see cref="DBusType"/> codes.</summary>
internal static class DBusTypes
{
    /// <summary>Whether <paramref name="code"/> is a basic type: one that can be a dictionary's key.</summary>
    public static bool IsBasic(byte code) => code switch
    {
        (byte)'y' or (byte)'b' or (byte)'n' or (byte)'q' or (byte)'i' or (byte)'u' or (byte)'x' or (byte)'t' or (byte)'d'
            or (byte)'s' or (byte)'o' or (byte)'g' or (byte)'h' => true,
        _ => false,
    };

    /// <summary>
    /// The boundary a value of the type starting with <paramref name="code"/> is aligned to in a message, from the
    /// start of the message (equally the body, which starts on 8).
    /// </summary>
    public static int Alignment(byte code) => code switch
    {
        (byte)'y' or (byte)'g' or (byte)'v' => 1,
        (byte)'n' or (byte)'q' => 2,
        (byte)'b' or (byte)'i' or (byte)'u' or (byte)'h' or (byte)'s' or (byte)'o' or (byte)'a' => 4,
        (byte)'x' or (byte)'t' or (byte)'d' or (byte)'(' or (byte)'{' => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(code), $"'{(char)code}' isn't a D-Bus type code."),
    };

    /// <summary>The size of a fixed-size basic type's value, 0 for the others.</summary>
    public static int FixedSize(byte code) => code switch
    {
        (byte)'y' => 1,
        (byte)'n' or (byte)'q' => 2,
        (byte)'b' or (byte)'i' or (byte)'u' or (byte)'h' => 4,
        (byte)'x' or (byte)'t' or (byte)'d' => 8,
        _ => 0,
    };

    /// <summary>The number of bytes to add to <paramref name="offset"/> to reach the next multiple of <paramref name="alignment"/>.</summary>
    public static int Padding(int offset, int alignment) => (alignment - (offset & (alignment - 1))) & (alignment - 1);
}
