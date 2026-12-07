namespace Cis.Text.Tests;

/// <summary>
/// Spot checks of the generated character tables against values read from the UCD files, covering each property,
/// the defaults of unlisted code points, and the sparse mappings. The conformance tests (grapheme, line and bidi)
/// then exercise the tables across the whole code space.
/// </summary>
public class CharacterDataTests
{
    [Fact]
    public void Properties_of_letters_marks_and_symbols()
    {
        var a = CharacterData.Get('A');
        Assert.Equal((GeneralCategory.UppercaseLetter, BidiClass.L, LineBreakClass.AL, Script.Latin), (a.GeneralCategory, a.BidiClass, a.LineBreakClass, a.Script));
        Assert.Equal(EastAsianWidth.Narrow, a.EastAsianWidth);

        var alef = CharacterData.Get(0x05D0);
        Assert.Equal((BidiClass.R, LineBreakClass.HL, Script.Hebrew), (alef.BidiClass, alef.LineBreakClass, alef.Script));

        var arabicAlef = CharacterData.Get(0x0627);
        Assert.Equal((BidiClass.AL, JoiningType.RightJoining, Script.Arabic), (arabicAlef.BidiClass, arabicAlef.JoiningType, arabicAlef.Script));
        Assert.Equal(JoiningType.DualJoining, CharacterData.Get(0x0628).JoiningType);

        var acute = CharacterData.Get(0x0301);
        Assert.Equal((GeneralCategory.NonspacingMark, BidiClass.NSM, Script.Inherited, (byte)230), (acute.GeneralCategory, acute.BidiClass, acute.Script, acute.CombiningClass));
        Assert.Equal((GraphemeClusterBreak.Extend, IndicConjunctBreak.Extend), (acute.GraphemeClusterBreak, acute.IndicConjunctBreak));
        Assert.Equal(JoiningType.Transparent, acute.JoiningType);

        var virama = CharacterData.Get(0x094D);
        Assert.Equal((IndicConjunctBreak.Linker, LineBreakClass.CM, (byte)9), (virama.IndicConjunctBreak, virama.LineBreakClass, virama.CombiningClass));
        Assert.Equal(IndicConjunctBreak.Consonant, CharacterData.Get(0x0915).IndicConjunctBreak);

        var ideograph = CharacterData.Get(0x6C38);
        Assert.Equal((LineBreakClass.ID, Script.Han, EastAsianWidth.Wide), (ideograph.LineBreakClass, ideograph.Script, ideograph.EastAsianWidth));
        Assert.Equal(GraphemeClusterBreak.LV, CharacterData.Get(0xAC00).GraphemeClusterBreak);
        Assert.Equal(GraphemeClusterBreak.LVT, CharacterData.Get(0xAC01).GraphemeClusterBreak);
    }

    [Fact]
    public void Properties_that_changed_in_this_version()
    {
        // Unicode 18 moved U+2012 and U+2013 from HH to BA, and U+00AD from BA to HH.
        Assert.Equal(LineBreakClass.HH, CharacterData.Get(0x00AD).LineBreakClass);
        Assert.Equal(LineBreakClass.BA, CharacterData.Get(0x2012).LineBreakClass);
        Assert.Equal(LineBreakClass.BA, CharacterData.Get(0x2013).LineBreakClass);
        Assert.Equal("18.0.0", CharacterData.UnicodeVersion);
    }

    [Fact]
    public void Emoji_and_joiner_properties()
    {
        var grinning = CharacterData.Get(0x1F600);
        Assert.True(grinning.IsExtendedPictographic && grinning.IsEmoji && grinning.IsEmojiPresentation);
        Assert.Equal(LineBreakClass.ID, grinning.LineBreakClass);
        var skinTone = CharacterData.Get(0x1F3FB);
        Assert.True(skinTone.IsEmojiModifier);
        Assert.Equal(GraphemeClusterBreak.Extend, skinTone.GraphemeClusterBreak);
        Assert.True(CharacterData.Get(0x1F44D).IsEmojiModifierBase);
        var heart = CharacterData.Get(0x2764);
        Assert.True(heart.IsEmoji && !heart.IsEmojiPresentation);

        var zwj = CharacterData.Get(0x200D);
        Assert.Equal((GraphemeClusterBreak.ZWJ, LineBreakClass.ZWJ), (zwj.GraphemeClusterBreak, zwj.LineBreakClass));
        Assert.True(zwj.IsDefaultIgnorable);
        Assert.Equal(GraphemeClusterBreak.RegionalIndicator, CharacterData.Get(0x1F1E6).GraphemeClusterBreak);
        Assert.True(CharacterData.Get(0xE0001).IsDefaultIgnorable);
        Assert.False(CharacterData.Get('a').IsDefaultIgnorable);
    }

    [Fact]
    public void Unlisted_code_points_take_their_ranges_defaults()
    {
        // Unassigned code points in right-to-left blocks are right-to-left (DerivedBidiClass's @missing lines).
        Assert.Equal(BidiClass.R, CharacterData.Get(0x05FF).BidiClass);
        Assert.Equal(BidiClass.AL, CharacterData.Get(0x07BF).BidiClass);
        var unassigned = CharacterData.Get(0x10FFFF);
        Assert.Equal((GeneralCategory.Unassigned, LineBreakClass.XX, Script.Unknown), (unassigned.GeneralCategory, unassigned.LineBreakClass, unassigned.Script));
        // Values outside the code space read as unassigned.
        Assert.Equal(GeneralCategory.Unassigned, CharacterData.Get(-1).GeneralCategory);
        Assert.Equal(GeneralCategory.Unassigned, CharacterData.Get(0x110000).GeneralCategory);
        Assert.Equal(GeneralCategory.Surrogate, CharacterData.Get(0xD800).GeneralCategory);
    }

    [Fact]
    public void Brackets_mirrors_and_script_extensions()
    {
        Assert.Equal(BidiPairedBracketType.Open, CharacterData.Get('(').BidiPairedBracketType);
        Assert.Equal(BidiPairedBracketType.Close, CharacterData.Get(']').BidiPairedBracketType);
        Assert.Equal(')', CharacterData.PairedBracket('('));
        Assert.Equal(0x232A, CharacterData.PairedBracket(0x2329));
        Assert.Equal(-1, CharacterData.PairedBracket('a'));
        Assert.Equal(')', CharacterData.MirroredGlyph('('));
        Assert.Equal('<', CharacterData.MirroredGlyph('>'));
        Assert.True(CharacterData.Get('(').IsBidiMirrored);
        Assert.Equal(-1, CharacterData.MirroredGlyph('a'));

        Assert.Equal([Script.Arabic, Script.Thaana, Script.Yezidi], CharacterData.ScriptExtensions(0x0660).ToArray().Select(s => (Script)s).Order());
        Assert.Equal(21, CharacterData.ScriptExtensions(0x0964).Length);
        Assert.True(CharacterData.Get(0x0964).HasScriptExtensions);
        Assert.True(CharacterData.ScriptExtensions('A').IsEmpty);
        Assert.Equal("Latn", CharacterData.ScriptCode(Script.Latin));
        Assert.Equal("Hani", CharacterData.ScriptCode(Script.Han));
        Assert.Equal("Zinh", CharacterData.ScriptCode(Script.Inherited));
    }

    [Fact]
    public void Canonical_decomposition_and_composition()
    {
        Assert.True(CharacterData.TryDecompose(0x00E9, out var first, out var second));
        Assert.Equal(('e', 0x0301), (first, second));
        Assert.True(CharacterData.TryCompose('e', 0x0301, out var composite));
        Assert.Equal(0x00E9, composite);
        // A singleton decomposition, which never recomposes.
        Assert.True(CharacterData.TryDecompose(0x2329, out first, out second));
        Assert.Equal((0x3008, 0), (first, second));
        Assert.False(CharacterData.TryCompose(0x3008, 0, out _));
        // A composition exclusion decomposes but does not recompose: U+0958 DEVANAGARI LETTER QA.
        Assert.True(CharacterData.TryDecompose(0x0958, out first, out second));
        Assert.False(CharacterData.TryCompose(first, second, out _));
        Assert.False(CharacterData.TryDecompose('a', out _, out _));

        // Hangul: 각 = ᄀ + ᅡ + ᆨ, through the LV syllable 가.
        Assert.True(CharacterData.TryDecompose(0xAC01, out first, out second));
        Assert.Equal((0xAC00, 0x11A8), (first, second));
        Assert.True(CharacterData.TryDecompose(0xAC00, out first, out second));
        Assert.Equal((0x1100, 0x1161), (first, second));
        Assert.True(CharacterData.TryCompose(0x1100, 0x1161, out composite));
        Assert.Equal(0xAC00, composite);
        Assert.True(CharacterData.TryCompose(0xAC00, 0x11A8, out composite));
        Assert.Equal(0xAC01, composite);
        Assert.False(CharacterData.TryCompose(0xAC01, 0x11A8, out _));
        Assert.False(CharacterData.TryCompose(-5, 0x301, out _));
    }
}
