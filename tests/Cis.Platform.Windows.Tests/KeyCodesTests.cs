using System.Runtime.InteropServices;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.Tests;

public partial class KeyCodesTests
{
    [Fact]
    public void A_key_message_carries_the_scan_code_with_its_extended_bit()
    {
        // lParam: repeat count 1, scan code 0x4D, and bit 24 for the E0 prefix.
        Assert.Equal(0x4D, KeyCodes.ScanCode(1 | (0x4D << 16)));
        Assert.Equal(KeyCodes.Extended | 0x4D, KeyCodes.ScanCode(1 | (0x4D << 16) | (1 << 24)));
        Assert.Equal(Key.Numpad6, KeyCodes.Physical(KeyCodes.ScanCode(1 | (0x4D << 16))));
        Assert.Equal(Key.ArrowRight, KeyCodes.Physical(KeyCodes.ScanCode(1 | (0x4D << 16) | (1 << 24))));
        // The transition bits above don't change it.
        Assert.Equal(Key.A, KeyCodes.Physical(KeyCodes.ScanCode(unchecked((nint)(1 | (0x1E << 16) | (1L << 30) | (1L << 31))))));
    }

    [Fact]
    public void A_key_message_without_a_scan_code_is_the_key_where_the_layout_has_its_virtual_key()
    {
        using var us = Layout.Load("00000409");
        // Made of the virtual key alone (keybd_event with no scan code): the generic Alt is the left one, the right Alt
        // the extended one, a letter is where the layout has it, and Right (0x27) is the arrow key with the extended bit
        // the sender gives (KEYEVENTF_EXTENDEDKEY), the keypad's 6 without it, as that key is with Num Lock off.
        Assert.Equal(Key.AltLeft, KeyCodes.Physical(KeyCodes.ScanCode(1, VK_MENU, us.Handle)));
        Assert.Equal(Key.AltRight, KeyCodes.Physical(KeyCodes.ScanCode(1, 0xA5, us.Handle)));
        Assert.Equal(Key.A, KeyCodes.Physical(KeyCodes.ScanCode(1, 'A', us.Handle)));
        Assert.Equal(Key.ArrowRight, KeyCodes.Physical(KeyCodes.ScanCode(1 | (1 << 24), 0x27, us.Handle)));
        Assert.Equal(Key.Numpad6, KeyCodes.Physical(KeyCodes.ScanCode(1, 0x27, us.Handle)));
        // A scan code the message carries is the key's, whatever the virtual key.
        Assert.Equal(Key.Q, KeyCodes.Physical(KeyCodes.ScanCode(1 | (0x10 << 16), 'A', us.Handle)));
    }

    [Fact]
    public void The_keypad_with_Num_Lock_off_means_the_navigation_keys_its_virtual_keys_say()
    {
        using var us = Layout.Load("00000409");
        // With Num Lock on, the digits; off (the virtual keys Windows gives then), the arrows, Home and the rest.
        Assert.Equal(Key.Numpad6, KeyCodes.Logical(Key.Numpad6, VK_NUMPAD0 + 6, us.Handle));
        Assert.Equal(Key.ArrowRight, KeyCodes.Logical(Key.Numpad6, 0x27, us.Handle));
        Assert.Equal(Key.Home, KeyCodes.Logical(Key.Numpad7, 0x24, us.Handle));
        Assert.Equal(Key.Insert, KeyCodes.Logical(Key.Numpad0, 0x2D, us.Handle));
        Assert.Equal(Key.Delete, KeyCodes.Logical(Key.NumpadDecimal, 0x2E, us.Handle));
        Assert.Equal(Key.NumpadClear, KeyCodes.Logical(Key.Numpad5, 0x0C, us.Handle));
        // The arrow keys themselves stay what they are.
        Assert.Equal(Key.ArrowRight, KeyCodes.Logical(Key.ArrowRight, 0x27, us.Handle));
    }

    [Fact]
    public void Each_key_has_one_position_but_the_two_that_Windows_reports_two_ways()
    {
        var positions = KeyCodes.Positions.GroupBy(p => p.Value).Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.Count());
        // Pause is 45 alone, and E0 46 with Ctrl (Break); Print Screen is E0 37, and 54 with Alt (SysRq).
        Assert.Equal(new Dictionary<Key, int> { [Key.Pause] = 2, [Key.PrintScreen] = 2 }, positions);
        Assert.Equal(Key.Unidentified, KeyCodes.Physical(0x7F));
    }

    [Fact]
    public void Every_key_a_layout_types_a_character_with_has_a_position()
    {
        var named = KeyCodes.Positions.Values.ToHashSet();
        var missing = Enum.GetValues<Key>().Where(LayoutKeys.TypesCharacter).Where(key => !named.Contains(key)).ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void A_key_is_located_where_the_layout_has_it()
    {
        // The US layout, loaded for the test only if the session hasn't it (then unloaded): positions as named.
        using var us = Layout.Load("00000409");
        Assert.True(KeyCodes.Locate(Key.A, us.Handle, out var physical, out var scanCode, out var virtualKey));
        Assert.Equal((Key.A, 0x1E, (int)'A'), (physical, scanCode, virtualKey));
        Assert.True(KeyCodes.Locate(Key.Slash, us.Handle, out physical, out scanCode, out _));
        Assert.Equal((Key.Slash, 0x35), (physical, scanCode));
        // A key that types nothing is at its own position; the extended bit tells the arrows from the keypad.
        Assert.True(KeyCodes.Locate(Key.ArrowRight, us.Handle, out physical, out scanCode, out virtualKey));
        Assert.Equal((Key.ArrowRight, KeyCodes.Extended | 0x4D, 0x27), (physical, scanCode, virtualKey));
        Assert.True(KeyCodes.Locate(Key.Enter, us.Handle, out _, out scanCode, out virtualKey));
        Assert.Equal((0x1C, VK_RETURN), (scanCode, virtualKey));
        // The keypad's digits type theirs, as with Num Lock on.
        Assert.True(KeyCodes.Locate(Key.Numpad5, us.Handle, out physical, out scanCode, out virtualKey));
        Assert.Equal((Key.Numpad5, 0x4C, VK_NUMPAD0 + 5), (physical, scanCode, virtualKey));
        Assert.True(KeyCodes.Locate(Key.NumpadDecimal, us.Handle, out _, out _, out virtualKey));
        Assert.Equal(VK_DECIMAL, virtualKey);
        // A PC keyboard has no Fn key the system sees, nor the Apple keypad's Clear.
        Assert.False(KeyCodes.Locate(Key.Fn, us.Handle, out _, out _, out _));
        Assert.False(KeyCodes.Locate(Key.NumpadClear, us.Handle, out _, out _, out _));
    }

    [Fact]
    public void A_key_that_types_a_character_is_found_by_what_it_types()
    {
        // French AZERTY: A is at Q's position, Q at A's, M at the semicolon's; the digits are shifted, so no key types
        // a digit without Shift.
        using var french = Layout.Load("0000040C");
        Assert.True(KeyCodes.Locate(Key.A, french.Handle, out var physical, out _, out var virtualKey));
        Assert.Equal((Key.Q, (int)'A'), (physical, virtualKey));
        Assert.True(KeyCodes.Locate(Key.Q, french.Handle, out physical, out _, out _));
        Assert.Equal(Key.A, physical);
        Assert.True(KeyCodes.Locate(Key.M, french.Handle, out physical, out _, out _));
        Assert.Equal(Key.Semicolon, physical);
        Assert.False(KeyCodes.Locate(Key.Digit1, french.Handle, out _, out _, out _));
        // What types nothing stays where it is.
        Assert.True(KeyCodes.Locate(Key.Escape, french.Handle, out physical, out _, out _));
        Assert.Equal(Key.Escape, physical);
    }

    /// <summary>A keyboard layout loaded for a test: unloaded after only if the session didn't have it before.</summary>
    private sealed unsafe partial class Layout : IDisposable
    {
        private readonly bool _loaded;

        private Layout(nint handle, bool loaded) => (Handle, _loaded) = (handle, loaded);

        public nint Handle { get; }

        public static Layout Load(string id)
        {
            var before = Loaded();
            // Not activated, and the shell isn't told: the session's input switcher stays as it was.
            var handle = LoadKeyboardLayoutW(id, KLF_NOTELLSHELL);
            Assert.NotEqual(0, handle);
            return new Layout(handle, !before.Contains(handle));
        }

        private static nint[] Loaded()
        {
            var count = GetKeyboardLayoutList(0, null);
            var list = new nint[count];
            fixed (nint* items = list) count = GetKeyboardLayoutList(count, items);
            return list[..count];
        }

        public void Dispose()
        {
            if (_loaded) _ = UnloadKeyboardLayout(Handle);
        }

        private const uint KLF_NOTELLSHELL = 0x80;

        [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial nint LoadKeyboardLayoutW(string id, uint flags);

        [LibraryImport("user32.dll")]
        private static partial int UnloadKeyboardLayout(nint layout);

        [LibraryImport("user32.dll")]
        private static partial int GetKeyboardLayoutList(int count, nint* list);
    }
}
