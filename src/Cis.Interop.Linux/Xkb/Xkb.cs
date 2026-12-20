using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

/// <summary>
/// The functions of <c>libxkbcommon.so.0</c> the backend calls: the compositor's keymap, the keyboard's state (which
/// level and layout a key is at, which modifiers are on), the keysyms and text of keys, and dead keys and compose
/// sequences.
/// </summary>
internal static unsafe partial class Xkb
{
    private const string Library = "libxkbcommon.so.0";

    public const int XKB_KEYMAP_FORMAT_TEXT_V1 = 1;
    public const uint XKB_KEYCODE_INVALID = 0xffffffff;
    public const uint XKB_MOD_INVALID = 0xffffffff;
    public const int XKB_STATE_MODS_EFFECTIVE = 1 << 3;
    public const int XKB_STATE_MODS_DEPRESSED = 1 << 0;
    public const int XKB_STATE_MODS_LATCHED = 1 << 1;
    public const int XKB_STATE_MODS_LOCKED = 1 << 2;
    public const int XKB_STATE_LAYOUT_EFFECTIVE = 1 << 7;

    public const int XKB_COMPOSE_NOTHING = 0;
    public const int XKB_COMPOSE_COMPOSING = 1;
    public const int XKB_COMPOSE_COMPOSED = 2;
    public const int XKB_COMPOSE_CANCELLED = 3;
    public const int XKB_COMPOSE_FEED_IGNORED = 0;
    public const int XKB_COMPOSE_FEED_ACCEPTED = 1;

    [LibraryImport(Library)]
    public static partial nint xkb_context_new(int flags);

    [LibraryImport(Library)]
    public static partial void xkb_context_unref(nint context);

    [LibraryImport(Library)]
    public static partial nint xkb_keymap_new_from_string(nint context, byte* text, int format, int flags);

    [LibraryImport(Library)]
    public static partial nint xkb_keymap_new_from_buffer(nint context, byte* buffer, nuint length, int format, int flags);

    /// <summary>A keymap from rule names; null <paramref name="names"/> takes the defaults (the environment's <c>XKB_DEFAULT_*</c>, else US English).</summary>
    [LibraryImport(Library)]
    public static partial nint xkb_keymap_new_from_names(nint context, void* names, int flags);

    [LibraryImport(Library)]
    public static partial void xkb_keymap_unref(nint keymap);

    /// <summary>The keymap as text, which the caller frees with the C library's <c>free</c>.</summary>
    [LibraryImport(Library)]
    public static partial byte* xkb_keymap_get_as_string(nint keymap, int format);

    [LibraryImport(Library)]
    public static partial uint xkb_keymap_mod_get_index(nint keymap, byte* name);

    [LibraryImport(Library)]
    public static partial int xkb_keymap_key_repeats(nint keymap, uint key);

    [LibraryImport(Library)]
    public static partial uint xkb_keymap_num_layouts(nint keymap);

    [LibraryImport(Library)]
    public static partial int xkb_keymap_key_get_syms_by_level(nint keymap, uint key, uint layout, uint level, uint** syms);

    [LibraryImport(Library)]
    public static partial nint xkb_state_new(nint keymap);

    [LibraryImport(Library)]
    public static partial void xkb_state_unref(nint state);

    [LibraryImport(Library)]
    public static partial int xkb_state_update_mask(nint state, uint depressedMods, uint latchedMods, uint lockedMods, uint depressedLayout, uint latchedLayout, uint lockedLayout);

    [LibraryImport(Library)]
    public static partial uint xkb_state_key_get_one_sym(nint state, uint key);

    [LibraryImport(Library)]
    public static partial uint xkb_state_serialize_mods(nint state, int components);

    [LibraryImport(Library)]
    public static partial uint xkb_state_serialize_layout(nint state, int components);

    [LibraryImport(Library)]
    public static partial int xkb_state_key_get_utf8(nint state, uint key, byte* buffer, nuint size);

    [LibraryImport(Library)]
    public static partial uint xkb_state_key_get_layout(nint state, uint key);

    [LibraryImport(Library)]
    public static partial int xkb_state_mod_index_is_active(nint state, uint index, int type);

    [LibraryImport(Library)]
    public static partial int xkb_keysym_to_utf8(uint keysym, byte* buffer, nuint size);

    [LibraryImport(Library)]
    public static partial uint xkb_keysym_to_utf32(uint keysym);

    [LibraryImport(Library)]
    public static partial uint xkb_keysym_to_lower(uint keysym);

    [LibraryImport(Library)]
    public static partial nint xkb_compose_table_new_from_locale(nint context, byte* locale, int flags);

    [LibraryImport(Library)]
    public static partial void xkb_compose_table_unref(nint table);

    [LibraryImport(Library)]
    public static partial nint xkb_compose_state_new(nint table, int flags);

    [LibraryImport(Library)]
    public static partial void xkb_compose_state_unref(nint state);

    [LibraryImport(Library)]
    public static partial int xkb_compose_state_feed(nint state, uint keysym);

    [LibraryImport(Library)]
    public static partial void xkb_compose_state_reset(nint state);

    [LibraryImport(Library)]
    public static partial int xkb_compose_state_get_status(nint state);

    [LibraryImport(Library)]
    public static partial int xkb_compose_state_get_utf8(nint state, byte* buffer, nuint size);
}
