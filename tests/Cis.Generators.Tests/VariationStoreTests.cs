using Cis.Generators.OpenType.Layout;

namespace Cis.Generators.Tests;

/// <summary>
/// Item variation stores and delta-set index maps compile to the bytes fontTools 4.63 writes for the same input
/// (<c>buildVarStore</c>, <c>buildVarData(..., optimize=False)</c>, <c>buildDeltaSetIndexMap</c>, compiled with an
/// <c>OTTableWriter</c>).
/// </summary>
public class VariationStoreTests
{
    [Fact]
    public void A_store_of_narrow_deltas_is_written_as_fonttools_writes_it()
    {
        var store = new VariationStore(
            ["wght"],
            [Region(("wght", 0, 1, 1)), Region(("wght", -1, -1, 0))],
            [new VariationData([0], []), new VariationData([0, 1], [])]);
        Assert.Equal(
            "0001000000100002000000200000002800010002000040004000c000c0000000000000000001000000000000000200000001",
            Convert.ToHexStringLower(store.Compile()));
    }

    [Fact]
    public void Wide_columns_come_first_and_long_words_are_flagged()
    {
        var store = new VariationStore(
            ["wght", "wdth"],
            [Region(("wght", 0, 1, 1)), Region(("wdth", -1, -0.5, 0), ("wght", 0, 0.3, 1))],
            [new VariationData([0, 1], [[5, -300], [100000, 2], [0, 0]]), new VariationData([1], [[-1], [127]])]);
        Assert.Equal(
            "00010000001000020000002c0000004800020002000040004000000000000000000013334000c000e00000000003800100020000000100000005fed4000186a000020000000000000002000000010001ff7f",
            Convert.ToHexStringLower(store.Compile()));
    }

    [Theory]
    [InlineData(new long[] { 1, 0, 65537, 3 }, "0001000401000503")]
    [InlineData(new long[] { 0x20005, 7 }, "000200021507")]
    [InlineData(new long[] { 5, 5, 5 }, "00020003050505")]
    public void An_index_map_is_as_narrow_as_its_indices_allow(long[] mapping, string expected)
    {
        var map = DeltaSetIndexMap.Build(mapping);
        Assert.NotNull(map);
        Assert.Equal(expected, Convert.ToHexStringLower(map.Compile(new GlyphMap([]))));
    }

    [Fact]
    public void An_identity_map_is_left_out() => Assert.Null(DeltaSetIndexMap.Build([0, 1, 2]));

    private static Dictionary<string, RegionAxis> Region(params (string Tag, double Start, double Peak, double End)[] axes) =>
        axes.ToDictionary(a => a.Tag, a => new RegionAxis(a.Start, a.Peak, a.End));
}
