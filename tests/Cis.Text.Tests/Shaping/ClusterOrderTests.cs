using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// Clusters merged into order where HarfBuzz leaves them out of it (<see cref="GlyphBuffer.OrderClusters"/>), and left
/// alone where they are in order.
/// </summary>
public class ClusterOrderTests
{
    public static TheoryData<int[], bool, int[]> Orders { get; } = new()
    {
        // In order already, with glyphs that share a cluster.
        { [0, 1, 1, 2], false, [0, 1, 1, 2] },
        { [2, 2, 2], false, [2, 2, 2] },
        { [3, 2, 2, 0], true, [3, 2, 2, 0] },
        // What a deleted glyph before an Indic syllable leaves.
        { [1, 1, 0, 0], false, [0, 0, 0, 0] },
        // Cluster 2's second glyph is in order, but its first isn't: both go into cluster 1, not just the first.
        { [0, 2, 1, 2, 3], false, [0, 1, 1, 1, 3] },
        // Two separate disorders, and one nested in a larger one.
        { [0, 3, 1, 2, 4, 6, 5], false, [0, 1, 1, 1, 4, 5, 5] },
        { [0, 4, 2, 1, 3, 5], false, [0, 1, 1, 1, 1, 5] },
        // Falling, right to left.
        { [5, 5, 6, 3], true, [5, 5, 5, 3] },
        { [4, 2, 3, 1, 0], true, [4, 2, 2, 1, 0] },
        { [0, 1, 2], true, [0, 0, 0] },
    };

    [Theory]
    [MemberData(nameof(Orders))]
    public void Clusters_out_of_order_merge_into_the_lowest_of_them(int[] clusters, bool falling, int[] expected)
    {
        var buffer = Buffer(clusters);
        buffer.OrderClusters(falling);
        Assert.Equal(expected, buffer.Info.AsSpan(0, buffer.Length).ToArray().Select(g => g.Cluster));
    }

    [Fact]
    public void A_merged_cluster_is_unsafe_to_break_before_if_any_of_its_glyphs_was()
    {
        var buffer = Buffer([1, 0, 2, 3]);
        buffer.Info[1].Mask = GlyphFlags.UnsafeToBreak;
        buffer.OrderClusters(falling: false);
        Assert.Equal([GlyphFlags.UnsafeToBreak, GlyphFlags.UnsafeToBreak, 0u, 0u], buffer.Info.AsSpan(0, 4).ToArray().Select(g => g.Mask));
    }

    [Fact]
    public void Ordering_clusters_in_a_steady_state_allocates_nothing()
    {
        var buffer = Buffer([3, 1, 2, 0, 4]);
        var before = buffer.Info.AsSpan(0, buffer.Length).ToArray();
        void Run()
        {
            before.CopyTo(buffer.Info, 0);
            buffer.OrderClusters(falling: false);
        }
        Run();
        Assert.Equal(0, Allocations.Measure(Run));
    }

    /// <summary>
    /// Noto Sans Devanagari, a syllable of 34 consonants: HarfBuzz reorders the first 64 glyphs on their own, and puts
    /// the left matra (cluster 66) before Ka (64), which <c>hb-shape --verify</c> rejects. Merged, they take 64.
    /// </summary>
    [Fact]
    public void A_syllable_too_long_to_reorder_at_once_comes_out_in_order()
    {
        var typeface = new Typeface(FontFile.Load(File.ReadAllBytes(TestFonts.Font("NotoSansDevanagari-Subset.ttf"))).Faces[0]);
        var text = string.Concat(Enumerable.Repeat("क्", 33)) + "कि";
        var shaper = new TextShaper();
        int[] expected = [.. Enumerable.Range(0, 31).Select(i => 2 * i), 62, 62, 64, 64, 64];

        shaper.OrderClusters = false;
        shaper.Shape(typeface, text, 0, text.Length, Script.Devanagari, TextDirection.LeftToRight);
        var raw = shaper.Glyphs.ToArray();
        Assert.Equal([.. expected[..^3], 66, 64, 66], raw.Select(g => g.Cluster));

        shaper.OrderClusters = true;
        shaper.Shape(typeface, text, 0, text.Length, Script.Devanagari, TextDirection.LeftToRight);
        Assert.Equal(expected, shaper.Glyphs.ToArray().Select(g => g.Cluster));
        Assert.Equal(raw.Select(g => g.Codepoint), shaper.Glyphs.ToArray().Select(g => g.Codepoint));
    }

    private static GlyphBuffer Buffer(int[] clusters)
    {
        var buffer = new GlyphBuffer();
        buffer.FitTo(clusters.Length);
        foreach (var cluster in clusters) buffer.Add('a', cluster);
        return buffer;
    }
}
