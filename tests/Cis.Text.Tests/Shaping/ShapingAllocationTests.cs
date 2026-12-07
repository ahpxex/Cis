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
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 5; i++) ShapeAll();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
