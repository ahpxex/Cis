using Cis.Graphics;
using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// Shaping in a steady state doesn't allocate: once a shaper has shaped a text with a font (made its plan, read the
/// lookups it uses and grown its buffers), shaping it again allocates nothing, whichever tables the font shapes with.
/// </summary>
public class ShapingAllocationTests
{
    public static TheoryData<string, string, int, string> Runs { get; } = new()
    {
        { "NotoSans-Synthetic.ttf", "office ffi T́o ẠV", (int)Script.Latin, "" },
        { "NotoSans-VF-Subset.ttf", "office Wave AVATAR", (int)Script.Latin, "wght=700" },
        { "NotoSansArabic-Subset.ttf", "بِسْمِ اللَّهِ", (int)Script.Arabic, "" },
        { "NotoSansHebrew-Subset.ttf", "שָׁלוֹם", (int)Script.Hebrew, "" },
        { "NotoSansKR-Subset.ttf", "각 가", (int)Script.Hangul, "" },
        { "NotoSansThai-Subset.ttf", "\u0E19\u0E49\u0E33 \u0E1B\u0E31\u0E49\u0E33 \u0E2A\u0E27\u0E31\u0E2A\u0E14\u0E35", (int)Script.Thai, "" },
        { "NotoSansThai-Pua.ttf", "\u0E19\u0E49\u0E33 \u0E1B\u0E34\u0E49 \u0E0D\u0E38 \u0E01\u0E48", (int)Script.Thai, "" },
        { "NotoSansLao-Subset.ttf", "\u0E99\u0EC9\u0EB3 \u0E81\u0EB3", (int)Script.Lao, "" },
        { "NotoSansMyanmar-Subset.ttf", "\u1019\u103C\u1014\u103A\u1019\u102C \u1004\u103A\u1039\u1000\u103C\u1031 \u1031", (int)Script.Myanmar, "" },
        { "NotoSansMyanmar-Synthetic.ttf", "\u1001 \u1000\u1039\u1001\u103C\u1031", (int)Script.Myanmar, "" },
        { "NotoSansKhmer-Subset.ttf", "\u1797\u17B6\u179F\u17B6\u1781\u17D2\u1798\u17C2\u179A \u1784\u17D2\u1782\u17D2\u179A\u17BE \u17C1", (int)Script.Khmer, "" },
        { "NotoSansDevanagari-Subset.ttf", "\u0939\u093F\u0928\u094D\u0926\u0940 \u0930\u094D\u0915\u093F \u0915\u094D\u0937 \u093F", (int)Script.Devanagari, "" },
        { "NotoSansDevanagari-Old.ttf", "\u0924\u094D\u0930\u094D\u0915 \u091F\u094D\u0930\u094D \u0930\u094D\u0915\u093F", (int)Script.Devanagari, "" },
        { "NotoSansBengali-Subset.ttf", "\u09AC\u09BE\u0982\u09B2\u09BE \u09B0\u09CD\u09AF \u0995\u09CB \u0995\u09BF", (int)Script.Bengali, "" },
        { "NotoSansTelugu-Subset.ttf", "\u0C30\u0C4D\u200D\u0C15 \u0C15\u0C4D\u0C37 \u0C15\u0C48", (int)Script.Telugu, "" },
        { "NotoSansKannada-Old.ttf", "\u0CB0\u0CCD\u200D\u0C95 \u0C9A\u0CCD\u0C9A\u0CCD", (int)Script.Kannada, "" },
        { "NotoSansMalayalam-Subset.ttf", "\u0D2E\u0D32\u0D2F\u0D3E\u0D33\u0D02 \u0D4E\u0D15 \u0D15\u0D4D\u0D30\u0D46", (int)Script.Malayalam, "" },
        { "NotoSansCJKsc-Subset.otf", TestFonts.CjkSample, (int)Script.Han, "" },
        { "AatTest-Morx.ttf", "abcdefghijklmnopq xyz stu Wave", (int)Script.Latin, "" },
        { "AatTest-Mort.ttf", "abcdefghijklmnopq xyz stu Wave", (int)Script.Latin, "" },
        { "AatTest-Kerx.ttf", "AVA Tote áv LW", (int)Script.Latin, "" },
        { "AatTest-KernApple.ttf", "AVA VAV Tote To", (int)Script.Latin, "" },
        { "AatTest-Trak.ttf", "Wave áḅc", (int)Script.Latin, "" },
        { "VariationTest-Lookups.ttf", "abcdefghij", (int)Script.Latin, "TEST=0.3,DUMY=1" },
    };

    [Theory]
    [MemberData(nameof(Runs))]
    public void Shaping_again_allocates_nothing(string font, string text, int script, string variations)
    {
        var face = FontFile.Load(File.ReadAllBytes(TestFonts.Font(font))).Faces[0];
        FontVariation[] settings = variations.Length == 0
            ? []
            : [.. variations.Split(',').Select(v => v.Split('=')).Select(kv => new FontVariation(kv[0], float.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture)))];
        var typeface = new Typeface(face, settings);
        var direction = ScriptDirections.IsRightToLeft((Script)script) ? TextDirection.RightToLeft : TextDirection.LeftToRight;
        FeatureSetting[] features = [new(Tags.Make("liga"), 0, 0, 3), new(Tags.Make("kern"), 1)];
        var shaper = new TextShaper();

        void ShapeAll()
        {
            shaper.Shape(typeface, text, 0, text.Length, (Script)script, direction);
            shaper.Shape(typeface, text, 0, text.Length, (Script)script, direction, default, features, pointSize: 9f);
            shaper.Shape(typeface, text, 2, text.Length - 4, (Script)script, direction, default, [], beginningOfText: true, endOfText: true);
        }

        ShapeAll();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 5; i++) ShapeAll();
        }));
    }
}
