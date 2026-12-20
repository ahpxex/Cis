namespace Cis.Platform.Linux;

/// <summary>
/// The physical keys by their Linux input event codes (<c>linux/input-event-codes.h</c>), which Wayland's key events
/// carry: the position on the keyboard, whatever the layout. An XKB keycode is the event code plus 8.
/// </summary>
internal static class EvdevKeys
{
    private static readonly (ushort Code, Key Key)[] s_keys =
    [
        (1, Key.Escape),
        (2, Key.Digit1), (3, Key.Digit2), (4, Key.Digit3), (5, Key.Digit4), (6, Key.Digit5),
        (7, Key.Digit6), (8, Key.Digit7), (9, Key.Digit8), (10, Key.Digit9), (11, Key.Digit0),
        (12, Key.Minus), (13, Key.Equal), (14, Key.Backspace), (15, Key.Tab),
        (16, Key.Q), (17, Key.W), (18, Key.E), (19, Key.R), (20, Key.T), (21, Key.Y), (22, Key.U), (23, Key.I),
        (24, Key.O), (25, Key.P), (26, Key.BracketLeft), (27, Key.BracketRight), (28, Key.Enter), (29, Key.ControlLeft),
        (30, Key.A), (31, Key.S), (32, Key.D), (33, Key.F), (34, Key.G), (35, Key.H), (36, Key.J), (37, Key.K),
        (38, Key.L), (39, Key.Semicolon), (40, Key.Quote), (41, Key.Backquote), (42, Key.ShiftLeft), (43, Key.Backslash),
        (44, Key.Z), (45, Key.X), (46, Key.C), (47, Key.V), (48, Key.B), (49, Key.N), (50, Key.M),
        (51, Key.Comma), (52, Key.Period), (53, Key.Slash), (54, Key.ShiftRight), (55, Key.NumpadMultiply),
        (56, Key.AltLeft), (57, Key.Space), (58, Key.CapsLock),
        (59, Key.F1), (60, Key.F2), (61, Key.F3), (62, Key.F4), (63, Key.F5),
        (64, Key.F6), (65, Key.F7), (66, Key.F8), (67, Key.F9), (68, Key.F10),
        (69, Key.NumLock), (70, Key.ScrollLock),
        (71, Key.Numpad7), (72, Key.Numpad8), (73, Key.Numpad9), (74, Key.NumpadSubtract),
        (75, Key.Numpad4), (76, Key.Numpad5), (77, Key.Numpad6), (78, Key.NumpadAdd),
        (79, Key.Numpad1), (80, Key.Numpad2), (81, Key.Numpad3), (82, Key.Numpad0), (83, Key.NumpadDecimal),
        (86, Key.IntlBackslash), (87, Key.F11), (88, Key.F12), (89, Key.IntlRo),
        (96, Key.NumpadEnter), (97, Key.ControlRight), (98, Key.NumpadDivide), (99, Key.PrintScreen), (100, Key.AltRight),
        (102, Key.Home), (103, Key.ArrowUp), (104, Key.PageUp), (105, Key.ArrowLeft), (106, Key.ArrowRight),
        (107, Key.End), (108, Key.ArrowDown), (109, Key.PageDown), (110, Key.Insert), (111, Key.Delete),
        (113, Key.AudioVolumeMute), (114, Key.AudioVolumeDown), (115, Key.AudioVolumeUp),
        (117, Key.NumpadEqual), (119, Key.Pause), (121, Key.NumpadComma),
        // KEY_HANGEUL and KEY_HANJA: the Korean keys, which the web's codes name Lang1 and Lang2.
        (122, Key.Lang1), (123, Key.Lang2), (124, Key.IntlYen),
        (125, Key.MetaLeft), (126, Key.MetaRight), (127, Key.ContextMenu), (138, Key.Help),
        (183, Key.F13), (184, Key.F14), (185, Key.F15), (186, Key.F16), (187, Key.F17), (188, Key.F18),
        (189, Key.F19), (190, Key.F20), (191, Key.F21), (192, Key.F22), (193, Key.F23), (194, Key.F24),
        (464, Key.Fn),
    ];

    private static readonly Key[] s_byCode = ByCode();
    private static readonly ushort[] s_byKey = ByKey();

    /// <summary>The physical key at an event code; Unidentified for a code with none.</summary>
    public static Key Physical(uint code) => code < (uint)s_byCode.Length ? s_byCode[code] : Key.Unidentified;

    /// <summary>The event code of a physical key; 0 for a key a Linux keyboard has no code for.</summary>
    public static uint Code(Key key) => (uint)key < (uint)s_byKey.Length ? s_byKey[(int)key] : 0u;

    private static Key[] ByCode()
    {
        var table = new Key[465];
        foreach (var (code, key) in s_keys) table[code] = key;
        return table;
    }

    private static ushort[] ByKey()
    {
        var table = new ushort[Enum.GetValues<Key>().Length];
        foreach (var (code, key) in s_keys) table[(int)key] = code;
        return table;
    }
}
