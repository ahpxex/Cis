using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// Whether a lookup would substitute a sequence of glyphs taken alone (HarfBuzz's
/// <c>hb_ot_layout_lookup_would_substitute</c>), which the syllabic shapers ask to learn how a font treats a pair of
/// glyphs: each GSUB lookup type and format of NotoSans-Synthetic.ttf (<c>synthetic.fea</c>), and the stage a plan
/// asks in, on NotoSansMyanmar-Synthetic.ttf (<c>synthetic-myanmar.fea</c>).
/// </summary>
public class WouldSubstituteTests
{
    private static readonly Typeface s_synthetic = Load("NotoSans-Synthetic.ttf");
    private static readonly Typeface s_myanmar = Load("NotoSansMyanmar-Synthetic.ttf");

    [Theory]
    // Single substitution: one glyph it covers, and nothing longer.
    [InlineData("ss01", "a", false, true)]
    [InlineData("ss01", "y", false, true)]
    [InlineData("ss01", "e", false, false)]
    [InlineData("ss01", "ab", false, false)]
    // Multiple substitution, into nothing too.
    [InlineData("ss02", "q", false, true)]
    [InlineData("ss02", "z", false, true)]
    [InlineData("ss02", "a", false, false)]
    // Alternates.
    [InlineData("ss03", "e", false, true)]
    [InlineData("ss03", "b", false, false)]
    // Ligatures: exactly the components, not a prefix or more of them.
    [InlineData("ss04", "ffi", false, true)]
    [InlineData("ss04", "ff", false, true)]
    [InlineData("ss04", "fl", false, true)]
    [InlineData("ss04", "xyz", false, true)]
    [InlineData("ss04", "f", false, false)]
    [InlineData("ss04", "xy", false, false)]
    [InlineData("ss04", "ffl", false, false)]
    [InlineData("ss04", "fii", false, false)]
    // Chained rules by glyph: the input alone decides, unless context is ruled out and the rule needs some.
    [InlineData("ss05", "a", false, true)]
    [InlineData("ss05", "a", true, false)]
    [InlineData("ss05", "d", false, false)]
    // Chained rules by class.
    [InlineData("ss06", "a", false, true)]
    [InlineData("ss06", "a", true, false)]
    [InlineData("ss06", "A", false, false)]
    // Chained rules by coverage; the second has no context.
    [InlineData("ss07", "bd", false, true)]
    [InlineData("ss07", "ce", false, true)]
    [InlineData("ss07", "bd", true, false)]
    [InlineData("ss07", "ba", false, false)]
    [InlineData("ss07", "b", false, false)]
    [InlineData("ss07", "no", true, true)]
    [InlineData("ss07", "n", false, false)]
    [InlineData("ss07", "noo", false, false)]
    // Plain context rules by glyph, which have no context to rule out.
    [InlineData("ss18", "abc", true, true)]
    [InlineData("ss18", "de", true, true)]
    [InlineData("ss18", "nn", true, true)]
    [InlineData("ss18", "ab", false, false)]
    [InlineData("ss18", "n", false, false)]
    [InlineData("ss18", "ac", false, false)]
    // By class: R1 R2 and R2 R1 are rules, R1 R1 isn't.
    [InlineData("ss19", "af", true, true)]
    [InlineData("ss19", "fa", true, true)]
    [InlineData("ss19", "dq", true, true)]
    [InlineData("ss19", "aa", false, false)]
    [InlineData("ss19", "a", false, false)]
    // By coverage.
    [InlineData("ss20", "emt", true, true)]
    [InlineData("ss20", "and", true, true)]
    [InlineData("ss20", "em", false, false)]
    [InlineData("ss20", "eat", false, false)]
    // Format 3 doesn't check the first glyph against its coverage; the lookup's digest screens it, as in HarfBuzz.
    [InlineData("ss20", "xmt", false, false)]
    public void A_lookup_would_substitute_the_sequences_its_subtables_take(string feature, string text, bool zeroContext, bool expected)
    {
        var table = s_synthetic.Face.Layout.Substitution!;
        var glyphs = Glyphs(s_synthetic, text);
        var lookups = table.FeatureLookups(table.FindFeature(Tags.Make(feature)), LayoutTable.NotFound);
        Assert.NotEmpty(lookups);
        Assert.Equal(expected, lookups.Any(index => table.GetLookup(index)!.WouldApply(glyphs, zeroContext)));
    }

    [Fact]
    public void Nothing_would_be_substituted_for_no_glyphs()
    {
        var table = s_synthetic.Face.Layout.Substitution!;
        for (var i = 0; i < table.LookupCount; i++) Assert.False(table.GetLookup(i)?.WouldApply([], false) ?? false);
    }

    [Fact]
    public void A_positioning_lookup_substitutes_nothing()
    {
        var table = s_synthetic.Face.Layout.Positioning!;
        var glyphs = Glyphs(s_synthetic, "a");
        foreach (var index in table.FeatureLookups(table.FindFeature(Tags.Make("ss22")), LayoutTable.NotFound))
            Assert.False(table.GetLookup(index)!.WouldApply(glyphs, false));
    }

    [Theory]
    // Each of these features is a stage of its own, and asks only that stage's lookups: on U+1001, rphf makes U+1002,
    // pref U+1003 of that, blwf U+1004 and pstf U+1005.
    [InlineData("rphf", 0x1001, true)]
    [InlineData("rphf", 0x1002, false)]
    [InlineData("pref", 0x1002, true)]
    [InlineData("pref", 0x1001, false)]
    [InlineData("blwf", 0x1003, true)]
    [InlineData("pstf", 0x1004, true)]
    [InlineData("pstf", 0x1005, false)]
    // psts shares its stage with pres, abvs and blws, which the font doesn't have.
    [InlineData("psts", 0x1005, true)]
    // A feature the plan doesn't have, because the font doesn't.
    [InlineData("vatu", 0x1001, false)]
    // A feature the shaper doesn't ask for.
    [InlineData("ss01", 0x1001, false)]
    public void A_plan_asks_the_lookups_of_the_features_stage(string feature, int codePoint, bool expected)
    {
        var plan = s_myanmar.Face.Layout.GetPlan(Script.Myanmar, TextDirection.LeftToRight, OpenTypeLanguage.Default, [], s_myanmar.Layout);
        Assert.True(s_myanmar.Face.TryGetGlyph(codePoint, out var glyph));
        Assert.Equal(expected, plan.WouldSubstitute(Tags.Make(feature), [glyph], zeroContext: true));
    }

    [Fact]
    public void A_stage_has_all_its_lookups()
    {
        var plan = s_myanmar.Face.Layout.GetPlan(Script.Myanmar, TextDirection.LeftToRight, OpenTypeLanguage.Default, [], s_myanmar.Layout);
        Assert.Equal(1, plan.StageLookups(0, Tags.Make("rphf")).Length);
        Assert.Equal(2, plan.StageLookups(0, Tags.Make("ccmp")).Length);
        Assert.Equal(0, plan.StageLookups(0, Tags.Make("vatu")).Length);
        // GPOS has a single stage, which mark's lookups share with kern's, dist's and mkmk's.
        var positioning = plan.StageLookups(1, Tags.Make("mark")).ToArray();
        Assert.Equal(plan.Lookups[1], positioning);
        Assert.Contains(positioning, lookup => lookup.FeatureTag == Tags.Make("kern"));
    }

    [Fact]
    public void A_digest_of_a_range_has_the_same_glyphs_as_one_of_each_glyph_in_it()
    {
        var random = new Random(20261208);
        for (var n = 0; n < 2000; n++)
        {
            var first = random.Next(0, 65536);
            var last = first + (n % 4 == 0 ? random.Next(0, 70000) : random.Next(0, 600));
            var range = default(GlyphDigest);
            range.AddRange(first, last);
            var each = default(GlyphDigest);
            for (var g = first; g <= last; g++) each.Add(g);
            for (var g = 0; g < 1 << 17; g += 1 + (g & 7))
                Assert.Equal(each.MayHave(g), range.MayHave(g));
            Assert.True(range.MayIntersect(each));
        }
    }

    [Fact]
    public void An_empty_digest_has_nothing_and_a_full_one_everything()
    {
        var empty = default(GlyphDigest);
        var full = GlyphDigest.Full;
        for (var g = 0; g < 65536; g += 97)
        {
            Assert.False(empty.MayHave(g));
            Assert.True(full.MayHave(g));
        }
        Assert.False(empty.MayIntersect(full));
    }

    private static int[] Glyphs(Typeface typeface, string text) => [.. text.Select(c =>
    {
        Assert.True(typeface.Face.TryGetGlyph(c, out var glyph));
        return (int)glyph;
    })];

    private static Typeface Load(string name) => new(FontFile.Load(File.ReadAllBytes(TestFonts.Font(name))).Faces[0]);
}
