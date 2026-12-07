namespace Cis.Text.Tests;

/// <summary>
/// CFF DICT operands the test fonts do not all reach: real numbers in every notation, and the bytes and nibbles the
/// format reserves.
/// </summary>
public sealed class CffDictTests
{
    /// <summary>The CharStrings operator, used here as any operator that takes one number.</summary>
    private const byte Operator = 17;

    [Theory]
    [InlineData(new byte[] { 0x1E, 0xE2, 0xA5, 0xC3, 0xFF }, -2.5e-3)] // -2.5E-3
    [InlineData(new byte[] { 0x1E, 0x2B, 0x3F }, 2000)] // 2E3
    [InlineData(new byte[] { 0x1E, 0xA0, 0x5F }, 0.05)] // .05
    [InlineData(new byte[] { 0x1E, 0x1A, 0x25, 0xFF }, 1.25)] // 1.25
    public void Real_operands_decode_in_every_notation(byte[] operand, double expected)
    {
        var dict = Dict.Parse(new FontBytes((byte[])[.. operand, Operator]), cff2: false);
        Assert.Equal(expected, dict.Number(Operator, double.NaN), 12);
    }

    [Theory]
    [InlineData(new byte[] { 31, Operator })] // reserved operand byte
    [InlineData(new byte[] { 255, 0, 0, 0, 0, Operator })] // a CFF2 charstring's fixed-point operand, not a DICT one
    [InlineData(new byte[] { 0x1E, 0x1D, 0xFF, Operator })] // reserved nibble D in a real
    public void Reserved_encodings_are_rejected(byte[] data) =>
        Assert.Throws<InvalidFontException>(() => Dict.Parse(new FontBytes(data), cff2: false));

    [Theory]
    [InlineData(new byte[] { 140, 22 })] // vsindex 1 in a font without variation data
    [InlineData(new byte[] { 139 - 1, 22 })] // vsindex -1
    [InlineData(new byte[] { 23 })] // blend without a count
    [InlineData(new byte[] { 139, 141, 23 })] // blend of two values with one there
    public void Variation_operators_that_name_missing_data_are_rejected(byte[] data) =>
        Assert.Throws<InvalidFontException>(() => Dict.Parse(new FontBytes(data), cff2: true));
}
