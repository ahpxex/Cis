using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// Maps the keyboard's scan codes (set 1, as key messages carry them, with the E0 prefix as the extended bit) to
/// physical <see cref="Key"/>s, and a layout's virtual keys to logical ones.
/// </summary>
/// <remarks>The physical names follow the mapping browsers use on Windows, so the same key has the same name everywhere.</remarks>
internal static class KeyCodes
{
    /// <summary>The extended bit of a key message's scan code, as <see cref="ScanCode(nint)"/> keeps it: the E0 prefix.</summary>
    public const int Extended = 0xE000;

    private static readonly Dictionary<int, Key> s_physical = new()
    {
        [0x01] = Key.Escape,
        [0x02] = Key.Digit1,
        [0x03] = Key.Digit2,
        [0x04] = Key.Digit3,
        [0x05] = Key.Digit4,
        [0x06] = Key.Digit5,
        [0x07] = Key.Digit6,
        [0x08] = Key.Digit7,
        [0x09] = Key.Digit8,
        [0x0A] = Key.Digit9,
        [0x0B] = Key.Digit0,
        [0x0C] = Key.Minus,
        [0x0D] = Key.Equal,
        [0x0E] = Key.Backspace,
        [0x0F] = Key.Tab,
        [0x10] = Key.Q,
        [0x11] = Key.W,
        [0x12] = Key.E,
        [0x13] = Key.R,
        [0x14] = Key.T,
        [0x15] = Key.Y,
        [0x16] = Key.U,
        [0x17] = Key.I,
        [0x18] = Key.O,
        [0x19] = Key.P,
        [0x1A] = Key.BracketLeft,
        [0x1B] = Key.BracketRight,
        [0x1C] = Key.Enter,
        [0x1D] = Key.ControlLeft,
        [0x1E] = Key.A,
        [0x1F] = Key.S,
        [0x20] = Key.D,
        [0x21] = Key.F,
        [0x22] = Key.G,
        [0x23] = Key.H,
        [0x24] = Key.J,
        [0x25] = Key.K,
        [0x26] = Key.L,
        [0x27] = Key.Semicolon,
        [0x28] = Key.Quote,
        [0x29] = Key.Backquote,
        [0x2A] = Key.ShiftLeft,
        [0x2B] = Key.Backslash,
        [0x2C] = Key.Z,
        [0x2D] = Key.X,
        [0x2E] = Key.C,
        [0x2F] = Key.V,
        [0x30] = Key.B,
        [0x31] = Key.N,
        [0x32] = Key.M,
        [0x33] = Key.Comma,
        [0x34] = Key.Period,
        [0x35] = Key.Slash,
        [0x36] = Key.ShiftRight,
        [0x37] = Key.NumpadMultiply,
        [0x38] = Key.AltLeft,
        [0x39] = Key.Space,
        [0x3A] = Key.CapsLock,
        [0x3B] = Key.F1,
        [0x3C] = Key.F2,
        [0x3D] = Key.F3,
        [0x3E] = Key.F4,
        [0x3F] = Key.F5,
        [0x40] = Key.F6,
        [0x41] = Key.F7,
        [0x42] = Key.F8,
        [0x43] = Key.F9,
        [0x44] = Key.F10,
        // Pause comes as E1 1D 45, which Windows reports as 45 without the extended bit; Num Lock is E0 45.
        [0x45] = Key.Pause,
        [0x46] = Key.ScrollLock,
        [0x47] = Key.Numpad7,
        [0x48] = Key.Numpad8,
        [0x49] = Key.Numpad9,
        [0x4A] = Key.NumpadSubtract,
        [0x4B] = Key.Numpad4,
        [0x4C] = Key.Numpad5,
        [0x4D] = Key.Numpad6,
        [0x4E] = Key.NumpadAdd,
        [0x4F] = Key.Numpad1,
        [0x50] = Key.Numpad2,
        [0x51] = Key.Numpad3,
        [0x52] = Key.Numpad0,
        [0x53] = Key.NumpadDecimal,
        // Alt+Print Screen (SysRq).
        [0x54] = Key.PrintScreen,
        [0x56] = Key.IntlBackslash,
        [0x57] = Key.F11,
        [0x58] = Key.F12,
        [0x59] = Key.NumpadEqual,
        [0x64] = Key.F13,
        [0x65] = Key.F14,
        [0x66] = Key.F15,
        [0x67] = Key.F16,
        [0x68] = Key.F17,
        [0x69] = Key.F18,
        [0x6A] = Key.F19,
        [0x6B] = Key.F20,
        [0x6C] = Key.F21,
        [0x6D] = Key.F22,
        [0x6E] = Key.F23,
        [0x71] = Key.Lang2,
        [0x72] = Key.Lang1,
        [0x73] = Key.IntlRo,
        [0x76] = Key.F24,
        [0x7D] = Key.IntlYen,
        [0x7E] = Key.NumpadComma,

        [Extended | 0x1C] = Key.NumpadEnter,
        [Extended | 0x1D] = Key.ControlRight,
        [Extended | 0x20] = Key.AudioVolumeMute,
        [Extended | 0x2E] = Key.AudioVolumeDown,
        [Extended | 0x30] = Key.AudioVolumeUp,
        [Extended | 0x35] = Key.NumpadDivide,
        [Extended | 0x37] = Key.PrintScreen,
        [Extended | 0x38] = Key.AltRight,
        [Extended | 0x45] = Key.NumLock,
        // Ctrl+Break.
        [Extended | 0x46] = Key.Pause,
        [Extended | 0x47] = Key.Home,
        [Extended | 0x48] = Key.ArrowUp,
        [Extended | 0x49] = Key.PageUp,
        [Extended | 0x4B] = Key.ArrowLeft,
        [Extended | 0x4D] = Key.ArrowRight,
        [Extended | 0x4F] = Key.End,
        [Extended | 0x50] = Key.ArrowDown,
        [Extended | 0x51] = Key.PageDown,
        [Extended | 0x52] = Key.Insert,
        [Extended | 0x53] = Key.Delete,
        [Extended | 0x5B] = Key.MetaLeft,
        [Extended | 0x5C] = Key.MetaRight,
        [Extended | 0x5D] = Key.ContextMenu,
    };

    /// <summary>The scan code of a key message's <c>lParam</c>, with the E0 prefix as <see cref="Extended"/>.</summary>
    public static int ScanCode(nint lParam)
    {
        var code = (int)((lParam >> 16) & 0xFF);
        return (lParam & (1 << 24)) != 0 ? code | Extended : code;
    }

    /// <summary>
    /// The scan code of a key message (<see cref="ScanCode(nint)"/>), or where it carries none, the scan code the
    /// layout gives its virtual key <paramref name="virtualKey"/>: a key made of its virtual key alone (as
    /// <c>keybd_event</c> and <c>SendInput</c> without <c>KEYEVENTF_SCANCODE</c> make it, which some automation, remote
    /// control and accessibility tools send) is the key at the position the layout has that virtual key, so a generic
    /// Alt, Shift or Control is the left one. The message's extended bit stays, as the sender sets it for the keys a
    /// keyboard sends with the E0 prefix (<c>KEYEVENTF_EXTENDEDKEY</c>), which the layout's mapping doesn't say for the
    /// navigation keys: the arrow keys without it are the keypad's, as with Num Lock off.
    /// </summary>
    public static int ScanCode(nint lParam, int virtualKey, nint layout)
    {
        var code = ScanCode(lParam);
        if ((code & 0xFF) != 0) return code;
        // The E0 (or E1) prefix in the high byte, for the extended keys the layout knows as such (the right Control and Alt).
        var mapped = MapVirtualKeyExW((uint)virtualKey, MAPVK_VK_TO_VSC_EX, layout);
        return (int)(mapped & 0xFF) | (code & Extended) | ((mapped >> 8) is 0xE0 or 0xE1 ? Extended : 0);
    }

    /// <summary>The key at the position of <paramref name="scanCode"/> (<see cref="ScanCode(nint)"/>).</summary>
    public static Key Physical(int scanCode) => s_physical.GetValueOrDefault(scanCode, Key.Unidentified);

    /// <summary>Every scan code that names a key, and the key: for the tests, and to synthesize key messages.</summary>
    public static IReadOnlyDictionary<int, Key> Positions => s_physical;

    /// <summary>
    /// What the key at <paramref name="physical"/> means in the active layout: for a key that types a character
    /// (<see cref="LayoutKeys.TypesCharacter"/>), the logical key of the character the layout gives
    /// <paramref name="virtualKey"/> without modifiers (unidentified for a dead key, which types nothing yet); a keypad
    /// key that moves rather than types (Num Lock off, or Shift held with it on), the navigation key its virtual key
    /// says (its 6 is the Right arrow, its 0 Insert, its 5 Clear); any other key means what its position says.
    /// </summary>
    /// <remarks>
    /// <c>MapVirtualKeyExW</c> reads the layout without changing its state, unlike <c>ToUnicodeEx</c>, which would take
    /// a pending dead key and break the character the next key types.
    /// </remarks>
    public static Key Logical(Key physical, int virtualKey, nint layout)
    {
        if (physical is >= Key.Numpad0 and <= Key.Numpad9 or Key.NumpadDecimal && KeypadNavigation(virtualKey) is { } moves) return moves;
        if (!LayoutKeys.TypesCharacter(physical)) return physical;
        var mapped = MapVirtualKeyExW((uint)virtualKey, MAPVK_VK_TO_CHAR, layout);
        // The top bit marks a dead key.
        if (mapped == 0 || (mapped & 0x80000000) != 0) return Key.Unidentified;
        return LayoutKeys.FromCharacter((char)(mapped & 0xFFFF));
    }

    /// <summary>
    /// Where the active layout has the logical <paramref name="key"/>, to press it as a keyboard would: the physical
    /// key, its scan code (<see cref="ScanCode(nint)"/>'s form) and the virtual key the layout makes of it. A key that types a
    /// character is found by what it types (<see cref="Logical"/>: on AZERTY, A is at Q's position); any other is at
    /// its own position. The keypad's digits and decimal point are their Num Lock meanings, as they type them.
    /// </summary>
    /// <returns>False when the layout has no key that means <paramref name="key"/>, or a PC keyboard has no such key.</returns>
    public static bool Locate(Key key, nint layout, out Key physical, out int scanCode, out int virtualKey)
    {
        var typesCharacter = LayoutKeys.TypesCharacter(key);
        foreach (var (code, position) in s_physical)
        {
            if (typesCharacter ? !LayoutKeys.TypesCharacter(position) : position != key) continue;
            var vk = (int)MapVirtualKeyExW((uint)code, MAPVK_VSC_TO_VK_EX, layout);
            if (typesCharacter && Logical(position, vk, layout) != key) continue;
            (physical, scanCode, virtualKey) = (position, code, KeypadVirtualKey(position) ?? vk);
            return true;
        }
        (physical, scanCode, virtualKey) = (Key.Unidentified, 0, 0);
        return false;
    }

    /// <summary>The navigation key a keypad key's virtual key is with Num Lock off; null for any other virtual key.</summary>
    private static Key? KeypadNavigation(int virtualKey) => virtualKey switch
    {
        0x21 => Key.PageUp,
        0x22 => Key.PageDown,
        0x23 => Key.End,
        0x24 => Key.Home,
        0x25 => Key.ArrowLeft,
        0x26 => Key.ArrowUp,
        0x27 => Key.ArrowRight,
        0x28 => Key.ArrowDown,
        0x2D => Key.Insert,
        0x2E => Key.Delete,
        0x0C => Key.NumpadClear,
        _ => null,
    };

    /// <summary>The virtual key a keypad digit or decimal point has with Num Lock on (the scan code alone gives the navigation key).</summary>
    private static int? KeypadVirtualKey(Key physical) => physical switch
    {
        >= Key.Numpad0 and <= Key.Numpad9 => VK_NUMPAD0 + (physical - Key.Numpad0),
        Key.NumpadDecimal => VK_DECIMAL,
        _ => null,
    };

    /// <summary>The modifiers down now, as the thread's key state says at the message being handled.</summary>
    public static KeyModifiers Modifiers()
    {
        var modifiers = KeyModifiers.None;
        if (GetKeyState(VK_SHIFT) < 0) modifiers |= KeyModifiers.Shift;
        if (GetKeyState(VK_CONTROL) < 0) modifiers |= KeyModifiers.Control;
        if (GetKeyState(VK_MENU) < 0) modifiers |= KeyModifiers.Alt;
        if (GetKeyState(VK_LWIN) < 0 || GetKeyState(VK_RWIN) < 0) modifiers |= KeyModifiers.Meta;
        return modifiers;
    }
}
