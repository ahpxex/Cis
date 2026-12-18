namespace Cis.Platform.Windows.Tests;

public class KeyCodesTests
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
}
