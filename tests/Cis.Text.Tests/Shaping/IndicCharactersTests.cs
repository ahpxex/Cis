namespace Cis.Text.Tests;

/// <summary>
/// Spot checks of the table <c>Cis.Generators indic-tables</c> generates, against the values HarfBuzz 14.6.0's
/// <c>hb_indic_get_categories</c> returns (the generator compares every code point when given a dump of HarfBuzz's table).
/// </summary>
public class IndicCharactersTests
{
    [Theory]
    [InlineData(0x0915, (int)IndicCategory.C, (int)IndicPosition.BaseC)] // DEVANAGARI LETTER KA
    [InlineData(0x0930, (int)IndicCategory.Ra, (int)IndicPosition.BaseC)] // DEVANAGARI LETTER RA
    [InlineData(0x093F, (int)IndicCategory.M, (int)IndicPosition.PreM)] // DEVANAGARI VOWEL SIGN I
    [InlineData(0x094D, (int)IndicCategory.H, (int)IndicPosition.BelowC)] // DEVANAGARI SIGN VIRAMA
    [InlineData(0x179A, (int)IndicCategory.Ra, (int)IndicPosition.BaseC)] // KHMER LETTER RO
    [InlineData(0x17C1, (int)IndicCategory.VPre, (int)IndicPosition.PreC)] // KHMER VOWEL SIGN E
    [InlineData(0x17D2, (int)IndicCategory.H, (int)IndicPosition.End)] // KHMER SIGN COENG
    [InlineData(0x1000, (int)IndicCategory.C, (int)IndicPosition.BaseC)] // MYANMAR LETTER KA
    [InlineData(0x103A, (int)IndicCategory.As, (int)IndicPosition.End)] // MYANMAR SIGN ASAT
    [InlineData(0x25CC, (int)IndicCategory.DottedCircle, (int)IndicPosition.BaseC)]
    [InlineData(0x00A0, (int)IndicCategory.Placeholder, (int)IndicPosition.BaseC)]
    [InlineData(0x0030, (int)IndicCategory.Placeholder, (int)IndicPosition.BaseC)]
    [InlineData(0x200C, (int)IndicCategory.Zwnj, (int)IndicPosition.End)]
    [InlineData(0xFE00, (int)IndicCategory.VS, (int)IndicPosition.End)] // outside the allowed blocks, by an override
    [InlineData(0x11301, (int)IndicCategory.SM, (int)IndicPosition.SmVd)] // GRANTHA SIGN CANDRABINDU, used in Tamil
    [InlineData(0x1CE2, (int)IndicCategory.A, (int)IndicPosition.SmVd)]
    [InlineData(0x0041, (int)IndicCategory.X, (int)IndicPosition.End)]
    [InlineData(0x10FFFF, (int)IndicCategory.X, (int)IndicPosition.End)]
    public void Characters_take_harfbuzzs_category_and_position(int u, int category, int position)
    {
        var value = IndicCharacters.Get(u);
        Assert.Equal((IndicCategory)category, (IndicCategory)(value & 0xFF));
        Assert.Equal((IndicPosition)position, (IndicPosition)(value >> 8));
        Assert.Equal((IndicCategory)category, IndicCharacters.CategoryOf(u));
    }
}
