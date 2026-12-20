using System.Text;
using Cis.Interop.Linux;
using static Cis.Interop.Linux.Xkb;

namespace Cis.Platform.Linux;

/// <summary>
/// What the compositor's keymap makes of keys: their logical keys, the modifiers, the text they type, through the
/// compose sequences of the user's locale (dead keys and the Compose key).
/// </summary>
/// <remarks>
/// The compositor sends the keymap (an XKB keymap in text) and the modifiers' and layout's state; libxkbcommon reads
/// both, so a key means here what it means to every other app on the desktop. Keycodes are XKB's: the event code
/// plus 8.
/// </remarks>
internal sealed unsafe class XkbKeyboard : IDisposable
{
    // Keysyms of the keypad with Num Lock off, and the dead keys' range.
    private const uint KP_Home = 0xff95, KP_Left = 0xff96, KP_Up = 0xff97, KP_Right = 0xff98, KP_Down = 0xff99;
    private const uint KP_Prior = 0xff9a, KP_Next = 0xff9b, KP_End = 0xff9c, KP_Begin = 0xff9d, KP_Insert = 0xff9e, KP_Delete = 0xff9f;
    private const uint DeadFirst = 0xfe50, DeadLast = 0xfe93;

    private nint _keymap;
    private nint _state;
    private nint _compose;
    // A second state, for what a key types with modifiers other than those held (automation's).
    private nint _scratch;
    private readonly uint _shift, _control, _alt, _meta;

    private XkbKeyboard(nint keymap, nint state, nint compose)
    {
        _keymap = keymap;
        _state = state;
        _compose = compose;
        _shift = ModIndex(keymap, "Shift"u8);
        _control = ModIndex(keymap, "Control"u8);
        // XKB's real modifiers: Alt is Mod1 and the logo key Mod4 in every standard keymap.
        _alt = ModIndex(keymap, "Mod1"u8);
        _meta = ModIndex(keymap, "Mod4"u8);
    }

    /// <summary>
    /// Reads the keymap the compositor sent (<c>wl_keyboard.keymap</c>, text in a file to map); null where it isn't
    /// one libxkbcommon reads. The file is closed either way.
    /// </summary>
    public static XkbKeyboard? FromKeymap(nint context, nint composeTable, int fd, uint size)
    {
        try
        {
            if (size == 0) return null;
            var map = Libc.mmap(0, size, Libc.PROT_READ, Libc.MAP_PRIVATE, fd, 0);
            if (map == Libc.MAP_FAILED) return null;
            nint keymap;
            try
            {
                // The text ends in a NUL, which the buffer's length leaves out.
                var bytes = (byte*)map;
                var length = (nuint)size;
                if (bytes[length - 1] == 0) length--;
                keymap = xkb_keymap_new_from_buffer(context, bytes, length, XKB_KEYMAP_FORMAT_TEXT_V1, 0);
            }
            finally
            {
                _ = Libc.munmap(map, size);
            }
            if (keymap == 0) return null;
            var state = xkb_state_new(keymap);
            if (state == 0)
            {
                xkb_keymap_unref(keymap);
                return null;
            }
            var compose = composeTable != 0 ? xkb_compose_state_new(composeTable, 0) : 0;
            return new XkbKeyboard(keymap, state, compose);
        }
        finally
        {
            _ = Libc.close(fd);
        }
    }

    /// <summary>
    /// A keyboard of the default keymap (the environment's <c>XKB_DEFAULT_LAYOUT</c> and others, else US English), for
    /// automation where no seat has a keyboard; null where libxkbcommon finds no keymap data.
    /// </summary>
    public static XkbKeyboard? FromDefaults(nint context)
    {
        var keymap = xkb_keymap_new_from_names(context, null, 0);
        if (keymap == 0) return null;
        var state = xkb_state_new(keymap);
        if (state != 0) return new XkbKeyboard(keymap, state, 0);
        xkb_keymap_unref(keymap);
        return null;
    }

    /// <summary>
    /// Where the active layout has the logical <paramref name="key"/>, to press it as a keyboard would: the event code.
    /// A key that types a character is found by what it means there (<see cref="Logical"/>: on AZERTY, A is at Q's
    /// position); any other is at its own position.
    /// </summary>
    /// <returns>False when the layout has no key that means <paramref name="key"/>, or a Linux keyboard has no such key.</returns>
    public bool Locate(Key key, out Key physical, out uint code)
    {
        if (!LayoutKeys.TypesCharacter(key))
        {
            code = EvdevKeys.Code(key);
            physical = key;
            return code != 0;
        }
        for (var position = Key.A; position <= Key.IntlRo; position++)
        {
            var candidate = EvdevKeys.Code(position);
            if (candidate == 0 || Logical(candidate, position) != key) continue;
            (physical, code) = (position, candidate);
            return true;
        }
        (physical, code) = (Key.Unidentified, 0);
        return false;
    }

    /// <summary>
    /// What the key at <paramref name="code"/> types with <paramref name="modifiers"/> held instead of those that are
    /// (the layout and locks as they are), without a compose sequence: none for a dead key, a control character, or
    /// with Control, Alt or the logo key held.
    /// </summary>
    public string? TypeWith(uint code, KeyModifiers modifiers)
    {
        if ((modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0) return null;
        if (_scratch == 0)
        {
            _scratch = xkb_state_new(_keymap);
            if (_scratch == 0) return null;
        }
        var depressed = (modifiers & KeyModifiers.Shift) != 0 && _shift != XKB_MOD_INVALID ? 1u << (int)_shift : 0;
        var locked = xkb_state_serialize_mods(_state, XKB_STATE_MODS_LOCKED);
        var layout = xkb_state_serialize_layout(_state, XKB_STATE_LAYOUT_EFFECTIVE);
        _ = xkb_state_update_mask(_scratch, depressed, 0, locked, 0, 0, layout);
        var buffer = stackalloc byte[64];
        return Text(buffer, xkb_state_key_get_utf8(_scratch, code + 8, buffer, 64));
    }

    /// <summary>The compositor's modifiers and layout (<c>wl_keyboard.modifiers</c>).</summary>
    public void UpdateMask(uint depressed, uint latched, uint locked, uint group) =>
        _ = xkb_state_update_mask(_state, depressed, latched, locked, 0, 0, group);

    /// <summary>The modifiers in effect.</summary>
    public KeyModifiers Modifiers
    {
        get
        {
            var modifiers = KeyModifiers.None;
            if (IsActive(_shift)) modifiers |= KeyModifiers.Shift;
            if (IsActive(_control)) modifiers |= KeyModifiers.Control;
            if (IsActive(_alt)) modifiers |= KeyModifiers.Alt;
            if (IsActive(_meta)) modifiers |= KeyModifiers.Meta;
            return modifiers;
        }
    }

    private bool IsActive(uint index) => index != XKB_MOD_INVALID && xkb_state_mod_index_is_active(_state, index, XKB_STATE_MODS_EFFECTIVE) > 0;

    /// <summary>Whether the key repeats while held, as the keymap says (modifiers and locks don't).</summary>
    public bool Repeats(uint code) => xkb_keymap_key_repeats(_keymap, code + 8) != 0;

    /// <summary>
    /// The logical key of the key at <paramref name="code"/>. A key whose meaning depends on the layout is the key its
    /// character names: the character of the active layout without modifiers, or with Shift where that one names no
    /// key (the digits of AZERTY); a dead key is none (Unidentified). A layout without such characters (Cyrillic,
    /// Greek) borrows them from another layout the user has that does, and else is its position. The keypad's
    /// digits mean, with Num Lock off, the navigation keys they then are. Any other key is its position.
    /// </summary>
    public Key Logical(uint code, Key physical)
    {
        var keycode = code + 8;
        if (physical is >= Key.Numpad0 and <= Key.Numpad9 or Key.NumpadDecimal && KeypadNavigation(xkb_state_key_get_one_sym(_state, keycode)) is { } moves)
            return moves;
        if (!LayoutKeys.TypesCharacter(physical)) return physical;
        var layout = xkb_state_key_get_layout(_state, keycode);
        var layouts = xkb_keymap_num_layouts(_keymap);
        if (layout < layouts)
        {
            var unshifted = Sym(keycode, layout, 0);
            if (unshifted is >= DeadFirst and <= DeadLast) return Key.Unidentified;
            if (KeyOf(unshifted) is var key and not Key.Unidentified) return key;
            if (KeyOf(Sym(keycode, layout, 1)) is var shifted and not Key.Unidentified) return shifted;
        }
        for (var other = 0u; other < layouts; other++)
        {
            if (other == layout) continue;
            if (KeyOf(Sym(keycode, other, 0)) is var borrowed and not Key.Unidentified) return borrowed;
        }
        return physical;
    }

    private uint Sym(uint keycode, uint layout, uint level)
    {
        uint* syms;
        return xkb_keymap_key_get_syms_by_level(_keymap, keycode, layout, level, &syms) > 0 ? syms[0] : 0;
    }

    private static Key KeyOf(uint sym)
    {
        if (sym == 0) return Key.Unidentified;
        var c = xkb_keysym_to_utf32(xkb_keysym_to_lower(sym));
        return c is > 0 and < 0x10000 ? LayoutKeys.FromCharacter((char)c) : Key.Unidentified;
    }

    private static Key? KeypadNavigation(uint sym) => sym switch
    {
        KP_Home => Key.Home,
        KP_Left => Key.ArrowLeft,
        KP_Up => Key.ArrowUp,
        KP_Right => Key.ArrowRight,
        KP_Down => Key.ArrowDown,
        KP_Prior => Key.PageUp,
        KP_Next => Key.PageDown,
        KP_End => Key.End,
        KP_Begin => Key.NumpadClear,
        KP_Insert => Key.Insert,
        KP_Delete => Key.Delete,
        _ => null,
    };

    /// <summary>
    /// The text a key nothing used types: through the compose sequences (a dead key or the Compose key starts one,
    /// which types nothing until it ends in its character, or is cancelled), else the key's own character with the
    /// modifiers in effect. Control characters (Backspace, Enter, Control with a letter) are keys, never text; null
    /// when the key types nothing.
    /// </summary>
    public string? Type(uint code)
    {
        var keycode = code + 8;
        var sym = xkb_state_key_get_one_sym(_state, keycode);
        var buffer = stackalloc byte[64];
        int length;
        if (_compose != 0 && xkb_compose_state_feed(_compose, sym) == XKB_COMPOSE_FEED_ACCEPTED)
        {
            switch (xkb_compose_state_get_status(_compose))
            {
                case XKB_COMPOSE_COMPOSING:
                    return null;
                case XKB_COMPOSE_CANCELLED:
                    xkb_compose_state_reset(_compose);
                    return null;
                case XKB_COMPOSE_COMPOSED:
                    length = xkb_compose_state_get_utf8(_compose, buffer, 64);
                    xkb_compose_state_reset(_compose);
                    return Text(buffer, length);
            }
        }
        length = xkb_state_key_get_utf8(_state, keycode, buffer, 64);
        return Text(buffer, length);
    }

    /// <summary>Forgets a compose sequence begun: the keyboard left the window.</summary>
    public void ResetCompose()
    {
        if (_compose != 0) xkb_compose_state_reset(_compose);
    }

    private static string? Text(byte* buffer, int length)
    {
        if (length <= 0 || length >= 64) return null;
        var text = Encoding.UTF8.GetString(buffer, length);
        foreach (var c in text)
        {
            if (char.IsControl(c)) return null;
        }
        return text;
    }

    private static uint ModIndex(nint keymap, ReadOnlySpan<byte> name)
    {
        var bytes = stackalloc byte[name.Length + 1];
        name.CopyTo(new Span<byte>(bytes, name.Length));
        bytes[name.Length] = 0;
        return xkb_keymap_mod_get_index(keymap, bytes);
    }

    public void Dispose()
    {
        if (_compose != 0) xkb_compose_state_unref(_compose);
        if (_scratch != 0) xkb_state_unref(_scratch);
        _scratch = 0;
        if (_state != 0) xkb_state_unref(_state);
        if (_keymap != 0) xkb_keymap_unref(_keymap);
        _compose = _state = _keymap = 0;
    }
}
