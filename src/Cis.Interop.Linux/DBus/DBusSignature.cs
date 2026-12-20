namespace Cis.Interop.Linux;

/// <summary>
/// Type signatures: a sequence of complete types, each a basic type, a variant, an array of a complete type, a struct
/// of one or more complete types, or (only as an array's element) a dictionary entry of a basic key and a complete
/// value. A signature is at most 255 characters, nests at most 32 arrays and 32 structs (dictionary entries count as
/// structs), and contains no empty struct.
/// </summary>
internal static class DBusSignature
{
    public const int MaxLength = 255;

    public const int MaxArrayDepth = 32;

    public const int MaxStructDepth = 32;

    /// <summary>
    /// How deeply a value's containers (arrays, structs, dictionary entries and variants) may nest. A signature alone
    /// can't nest deeper than 64, but variants inside variants could without end, so values are held to it too.
    /// </summary>
    public const int MaxValueDepth = 64;

    /// <summary>Whether <paramref name="signature"/> is a valid signature: any number of complete types, none at all included.</summary>
    public static bool IsValid(ReadOnlySpan<byte> signature)
    {
        if (signature.Length > MaxLength) return false;
        var index = 0;
        while (index < signature.Length)
            if (!TryCompleteType(signature, ref index, 0, 0)) return false;
        return true;
    }

    /// <summary>Whether <paramref name="signature"/> is a valid signature of exactly one complete type (a variant's).</summary>
    public static bool IsSingleCompleteType(ReadOnlySpan<byte> signature)
    {
        if (signature.Length is 0 or > MaxLength) return false;
        var index = 0;
        return TryCompleteType(signature, ref index, 0, 0) && index == signature.Length;
    }

    /// <inheritdoc cref="IsValid(ReadOnlySpan{byte})"/>
    public static bool IsValid(string signature) => IsAscii(signature) && IsValid(ToAscii(signature, stackalloc byte[Math.Min(signature.Length, MaxLength + 1)]));

    /// <inheritdoc cref="IsSingleCompleteType(ReadOnlySpan{byte})"/>
    public static bool IsSingleCompleteType(string signature) =>
        IsAscii(signature) && IsSingleCompleteType(ToAscii(signature, stackalloc byte[Math.Min(signature.Length, MaxLength + 1)]));

    /// <summary>Throws <see cref="ArgumentException"/> unless <paramref name="signature"/> is valid.</summary>
    public static void Validate(string signature, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(signature, parameterName);
        if (!IsValid(signature)) throw new ArgumentException($"\"{signature}\" isn't a valid D-Bus signature.", parameterName);
    }

    /// <summary>Throws <see cref="ArgumentException"/> unless <paramref name="signature"/> is one complete type.</summary>
    public static void ValidateSingle(string signature, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(signature, parameterName);
        if (!IsSingleCompleteType(signature)) throw new ArgumentException($"\"{signature}\" isn't a single complete D-Bus type.", parameterName);
    }

    /// <summary>
    /// The index just past the complete type that starts at <paramref name="start"/> in a signature already known
    /// to be valid.
    /// </summary>
    public static int CompleteTypeEnd(ReadOnlySpan<byte> signature, int start)
    {
        var index = start;
        var open = 0;
        while (true)
        {
            var code = signature[index++];
            if (code is (byte)'(' or (byte)'{') open++;
            else if (code is (byte)')' or (byte)'}') open--;
            // An array's element follows it, so the 'a' alone never ends a complete type.
            else if (code == (byte)'a') continue;
            if (open == 0) return index;
        }
    }

    /// <inheritdoc cref="CompleteTypeEnd(ReadOnlySpan{byte}, int)"/>
    public static int CompleteTypeEnd(string signature, int start)
    {
        var index = start;
        var open = 0;
        while (true)
        {
            var code = signature[index++];
            if (code is '(' or '{') open++;
            else if (code is ')' or '}') open--;
            else if (code == 'a') continue;
            if (open == 0) return index;
        }
    }

    /// <summary>How many complete types <paramref name="signature"/> (valid) holds.</summary>
    public static int CountCompleteTypes(ReadOnlySpan<byte> signature)
    {
        var count = 0;
        for (var index = 0; index < signature.Length; index = CompleteTypeEnd(signature, index)) count++;
        return count;
    }

    private static bool TryCompleteType(ReadOnlySpan<byte> signature, ref int index, int arrays, int structs)
    {
        if (index >= signature.Length) return false;
        var code = signature[index++];
        if (DBusTypes.IsBasic(code) || code == (byte)'v') return true;
        switch (code)
        {
            case (byte)'a':
                if (++arrays > MaxArrayDepth || index >= signature.Length) return false;
                if (signature[index] != (byte)'{') return TryCompleteType(signature, ref index, arrays, structs);
                // A dictionary entry: a basic key, then one complete value, then the closing brace.
                index++;
                if (++structs > MaxStructDepth || index >= signature.Length || !DBusTypes.IsBasic(signature[index])) return false;
                index++;
                if (!TryCompleteType(signature, ref index, arrays, structs)) return false;
                return index < signature.Length && signature[index++] == (byte)'}';
            case (byte)'(':
                if (++structs > MaxStructDepth) return false;
                if (index < signature.Length && signature[index] == (byte)')') return false;
                while (index < signature.Length && signature[index] != (byte)')')
                    if (!TryCompleteType(signature, ref index, arrays, structs)) return false;
                return index < signature.Length && signature[index++] == (byte)')';
            default:
                return false;
        }
    }

    private static bool IsAscii(string text) => System.Text.Ascii.IsValid(text);

    /// <summary>The ASCII bytes of <paramref name="text"/>, at most <paramref name="buffer"/>'s length of them (a longer one is invalid anyway).</summary>
    private static ReadOnlySpan<byte> ToAscii(string text, Span<byte> buffer)
    {
        var count = Math.Min(text.Length, buffer.Length);
        for (var i = 0; i < count; i++) buffer[i] = (byte)text[i];
        return buffer[..count];
    }
}
