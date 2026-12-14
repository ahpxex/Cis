using Cis.Generators.OpenType;

namespace Cis.Generators.Tests;

/// <summary>
/// CFF numbers come out as fontTools 4.63 encodes them (<c>encodeFloat</c>, <c>encodeFixed</c>, <c>encodeNumber</c>);
/// the expected bytes are fontTools' for the same values. The synthetic fonts use few of these forms, so the rest are
/// checked here.
/// </summary>
public class CffEncodingTests
{
    [Theory]
    [InlineData(5e-05, "1e5c5f")]
    [InlineData(2000.0, "1e2b3f")]
    [InlineData(0.001, "1e1c3f")]
    [InlineData(-0.5, "1eea5f")]
    [InlineData(1.5, "1e1a5f")]
    [InlineData(0.039625, "1e39625c6f")]
    [InlineData(1234567.0, "1e1234567f")]
    [InlineData(123456789.0, "1e123456790f")]
    [InlineData(-2.25e-07, "1ee225c9ff")]
    [InlineData(0.0, "1e0f")]
    [InlineData(100.0, "1e100f")]
    [InlineData(0.06, "1e6c2f")]
    [InlineData(3.14159265358979, "1e3a1415927f")]
    public void A_real_is_written_as_fonttools_writes_it(double value, string expected) =>
        Assert.Equal(expected, Convert.ToHexStringLower(CffEncoding.Real(value)));

    [Theory]
    [InlineData(0.5, "ff00008000")]
    [InlineData(2.0, "8d")]
    [InlineData(-1.25, "fffffec000")]
    public void A_fraction_in_a_charstring_is_fixed_unless_whole(double value, string expected) =>
        Assert.Equal(expected, Convert.ToHexStringLower(CffEncoding.Fixed(value)));

    [Theory]
    [InlineData(0, "8b")]
    [InlineData(107, "f6")]
    [InlineData(-107, "20")]
    [InlineData(108, "f700")]
    [InlineData(1131, "faff")]
    [InlineData(-1131, "feff")]
    [InlineData(-1132, "1cfb94")]
    [InlineData(32767, "1c7fff")]
    [InlineData(40000, "1d00009c40")]
    public void An_integer_in_a_dict_takes_the_shortest_form(int value, string expected) =>
        Assert.Equal(expected, Convert.ToHexStringLower(CffEncoding.IntDict(value)));
}
