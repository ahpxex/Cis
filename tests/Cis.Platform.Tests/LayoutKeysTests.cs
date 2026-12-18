namespace Cis.Platform.Tests;

public class LayoutKeysTests
{
    [Fact]
    public void Layout_characters_name_logical_keys()
    {
        Assert.Equal(Key.Q, LayoutKeys.FromCharacter('q'));
        Assert.Equal(Key.Z, LayoutKeys.FromCharacter('Z'));
        Assert.Equal(Key.Digit0, LayoutKeys.FromCharacter('0'));
        Assert.Equal(Key.Slash, LayoutKeys.FromCharacter('/'));
        Assert.Equal(Key.Unidentified, LayoutKeys.FromCharacter('é'));
        Assert.Equal(Key.Unidentified, LayoutKeys.FromCharacter('')); // a private-use character, as AppKit gives arrows
        Assert.True(LayoutKeys.TypesCharacter(Key.Semicolon));
        Assert.True(LayoutKeys.TypesCharacter(Key.IntlRo));
        Assert.False(LayoutKeys.TypesCharacter(Key.Space));
        Assert.False(LayoutKeys.TypesCharacter(Key.Numpad1));
    }
}
