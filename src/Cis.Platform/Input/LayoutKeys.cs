namespace Cis.Platform;

/// <summary>
/// What a keyboard layout makes of a key, the same on every backend: whether the key's meaning depends on the layout,
/// and the logical key the character it types names.
/// </summary>
internal static class LayoutKeys
{
    /// <summary>
    /// Whether the meaning of the key at this position depends on the keyboard layout (it types a character). Its
    /// logical key then comes from the layout's character; every other key means what its position says.
    /// </summary>
    public static bool TypesCharacter(Key physical) =>
        physical is >= Key.A and <= Key.IntlRo;

    /// <summary>The logical key for the character a layout gives a key without modifiers, or Unidentified.</summary>
    public static Key FromCharacter(char c) => c switch
    {
        >= 'a' and <= 'z' => (Key)((int)Key.A + (c - 'a')),
        >= 'A' and <= 'Z' => (Key)((int)Key.A + (c - 'A')),
        >= '0' and <= '9' => (Key)((int)Key.Digit0 + (c - '0')),
        '-' => Key.Minus,
        '=' => Key.Equal,
        '[' => Key.BracketLeft,
        ']' => Key.BracketRight,
        '\\' => Key.Backslash,
        ';' => Key.Semicolon,
        '\'' => Key.Quote,
        '`' => Key.Backquote,
        ',' => Key.Comma,
        '.' => Key.Period,
        '/' => Key.Slash,
        _ => Key.Unidentified,
    };
}
