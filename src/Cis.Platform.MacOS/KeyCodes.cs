namespace Cis.Platform.MacOS;

/// <summary>Maps macOS virtual key codes (<c>kVK_*</c> in Carbon's Events.h) and layout characters to <see cref="Key"/>.</summary>
/// <remarks>The physical names follow the mapping browsers use on macOS, so the same key has the same name everywhere.</remarks>
internal static class KeyCodes
{

    /// <summary>The key at the position of <paramref name="keyCode"/>.</summary>
    public static Key Physical(ushort keyCode) => keyCode < s_physical.Length ? s_physical[keyCode] : Key.Unidentified;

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

    /// <summary>
    /// The modifier a modifier key changes, and the device-dependent flag that is set while that particular key (left
    /// or right) is down; (None, 0) for other keys.
    /// </summary>
    public static (KeyModifiers Modifier, nint DeviceFlag) ModifierOf(Key key) => key switch
    {
        Key.ShiftLeft => (KeyModifiers.Shift, NS.DeviceLeftShift),
        Key.ShiftRight => (KeyModifiers.Shift, NS.DeviceRightShift),
        Key.ControlLeft => (KeyModifiers.Control, NS.DeviceLeftControl),
        Key.ControlRight => (KeyModifiers.Control, NS.DeviceRightControl),
        Key.AltLeft => (KeyModifiers.Alt, NS.DeviceLeftOption),
        Key.AltRight => (KeyModifiers.Alt, NS.DeviceRightOption),
        Key.MetaLeft => (KeyModifiers.Meta, NS.DeviceLeftCommand),
        Key.MetaRight => (KeyModifiers.Meta, NS.DeviceRightCommand),
        _ => (KeyModifiers.None, 0),
    };

    /// <summary>The device-dependent flags of both keys of <paramref name="modifier"/>.</summary>
    public static nint DeviceFlagsOf(KeyModifiers modifier) => modifier switch
    {
        KeyModifiers.Shift => NS.DeviceLeftShift | NS.DeviceRightShift,
        KeyModifiers.Control => NS.DeviceLeftControl | NS.DeviceRightControl,
        KeyModifiers.Alt => NS.DeviceLeftOption | NS.DeviceRightOption,
        KeyModifiers.Meta => NS.DeviceLeftCommand | NS.DeviceRightCommand,
        _ => 0,
    };

    /// <summary>The virtual key code of the key at the position of <paramref name="physical"/>, or -1 when no key has it.</summary>
    public static int CodeOf(Key physical)
    {
        foreach (var (code, key) in s_table)
        {
            if (key == physical) return code;
        }
        return -1;
    }

    /// <summary>The virtual key codes of the keys that type a character from the layout (<see cref="TypesCharacter"/>).</summary>
    public static IEnumerable<int> CharacterCodes()
    {
        foreach (var (code, key) in s_table)
        {
            if (TypesCharacter(key)) yield return code;
        }
    }

    /// <summary>
    /// The characters AppKit gives a key event of <paramref name="key"/>, for keys whose characters don't come from
    /// the layout (Enter, Tab, the arrows, the function keys), and the flags AppKit sets on their events (the arrows
    /// are on the numeric pad and function keys; Home, End and the like are function keys).
    /// </summary>
    /// <returns>False for a key whose characters the layout gives, or that has none.</returns>
    public static bool FixedCharacters(Key key, out string characters, out nint flags)
    {
        const nint Function = NS.ModifierFunction, Arrow = NS.ModifierFunction | NS.ModifierNumericPad;
        (characters, flags) = key switch
        {
            Key.Enter => ("\r", 0),
            Key.NumpadEnter => ("\u0003", NS.ModifierNumericPad),
            Key.Tab => ("\t", 0),
            Key.Space => (" ", 0),
            Key.Backspace => ("\u007F", 0),
            Key.Escape => ("\u001B", 0),
            Key.ArrowUp => ("\uF700", Arrow),
            Key.ArrowDown => ("\uF701", Arrow),
            Key.ArrowLeft => ("\uF702", Arrow),
            Key.ArrowRight => ("\uF703", Arrow),
            >= Key.F1 and <= Key.F20 => (((char)(0xF704 + (key - Key.F1))).ToString(), Function),
            Key.Delete => ("\uF728", Function),
            Key.Home => ("\uF729", Function),
            Key.End => ("\uF72B", Function),
            Key.PageUp => ("\uF72C", Function),
            Key.PageDown => ("\uF72D", Function),
            Key.Help => ("\uF746", Function),
            Key.ContextMenu => ("\uF735", Function),
            Key.NumpadClear => ("\uF739", NS.ModifierNumericPad),
            _ => ("", 0),
        };
        return characters.Length > 0;
    }

    private static Key[] BuildPhysical()
    {
        var map = new Key[0x80];
        foreach (var (code, key) in s_table) map[code] = key;
        return map;
    }

    /// <summary>Virtual key code, key.</summary>
    private static readonly (int Code, Key Key)[] s_table =
    [
        (0x00, Key.A), (0x01, Key.S), (0x02, Key.D), (0x03, Key.F), (0x04, Key.H), (0x05, Key.G), (0x06, Key.Z),
        (0x07, Key.X), (0x08, Key.C), (0x09, Key.V), (0x0A, Key.IntlBackslash), (0x0B, Key.B), (0x0C, Key.Q),
        (0x0D, Key.W), (0x0E, Key.E), (0x0F, Key.R), (0x10, Key.Y), (0x11, Key.T), (0x12, Key.Digit1),
        (0x13, Key.Digit2), (0x14, Key.Digit3), (0x15, Key.Digit4), (0x16, Key.Digit6), (0x17, Key.Digit5),
        (0x18, Key.Equal), (0x19, Key.Digit9), (0x1A, Key.Digit7), (0x1B, Key.Minus), (0x1C, Key.Digit8),
        (0x1D, Key.Digit0), (0x1E, Key.BracketRight), (0x1F, Key.O), (0x20, Key.U), (0x21, Key.BracketLeft),
        (0x22, Key.I), (0x23, Key.P), (0x24, Key.Enter), (0x25, Key.L), (0x26, Key.J), (0x27, Key.Quote),
        (0x28, Key.K), (0x29, Key.Semicolon), (0x2A, Key.Backslash), (0x2B, Key.Comma), (0x2C, Key.Slash),
        (0x2D, Key.N), (0x2E, Key.M), (0x2F, Key.Period), (0x30, Key.Tab), (0x31, Key.Space), (0x32, Key.Backquote),
        (0x33, Key.Backspace), (0x35, Key.Escape), (0x36, Key.MetaRight), (0x37, Key.MetaLeft),
        (0x38, Key.ShiftLeft), (0x39, Key.CapsLock), (0x3A, Key.AltLeft), (0x3B, Key.ControlLeft),
        (0x3C, Key.ShiftRight), (0x3D, Key.AltRight), (0x3E, Key.ControlRight), (0x3F, Key.Fn), (0x40, Key.F17),
        (0x41, Key.NumpadDecimal), (0x43, Key.NumpadMultiply), (0x45, Key.NumpadAdd), (0x47, Key.NumpadClear),
        (0x48, Key.AudioVolumeUp), (0x49, Key.AudioVolumeDown), (0x4A, Key.AudioVolumeMute),
        (0x4B, Key.NumpadDivide), (0x4C, Key.NumpadEnter), (0x4E, Key.NumpadSubtract), (0x4F, Key.F18),
        (0x50, Key.F19), (0x51, Key.NumpadEqual), (0x52, Key.Numpad0), (0x53, Key.Numpad1), (0x54, Key.Numpad2),
        (0x55, Key.Numpad3), (0x56, Key.Numpad4), (0x57, Key.Numpad5), (0x58, Key.Numpad6), (0x59, Key.Numpad7),
        (0x5A, Key.F20), (0x5B, Key.Numpad8), (0x5C, Key.Numpad9), (0x5D, Key.IntlYen), (0x5E, Key.IntlRo),
        (0x5F, Key.NumpadComma), (0x60, Key.F5), (0x61, Key.F6), (0x62, Key.F7), (0x63, Key.F3), (0x64, Key.F8),
        (0x65, Key.F9), (0x66, Key.Lang2), (0x67, Key.F11), (0x68, Key.Lang1), (0x69, Key.F13), (0x6A, Key.F16),
        (0x6B, Key.F14), (0x6D, Key.F10), (0x6E, Key.ContextMenu), (0x6F, Key.F12), (0x71, Key.F15),
        (0x72, Key.Help), (0x73, Key.Home), (0x74, Key.PageUp), (0x75, Key.Delete), (0x76, Key.F4), (0x77, Key.End),
        (0x78, Key.F2), (0x79, Key.PageDown), (0x7A, Key.F1), (0x7B, Key.ArrowLeft), (0x7C, Key.ArrowRight),
        (0x7D, Key.ArrowDown), (0x7E, Key.ArrowUp),
    ];

    private static readonly Key[] s_physical = BuildPhysical();
}
