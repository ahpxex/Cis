using System.Runtime.CompilerServices;

namespace Cis.Text.Tests;

/// <summary>
/// BCP 47 language tags to OpenType language systems, against what HarfBuzz's own tests expect and what HarfBuzz
/// gives for every subtag of its tables, its rules matched and just missed, and tags that probe how a tag is read
/// (<c>language-tags.txt</c>, by <c>Cis.Generators language-tag-reference</c>).
/// </summary>
public class LanguageTagTests
{
    public static TheoryData<string, int, string> Reference { get; } = Load();

    private static TheoryData<string, int, string> Load([CallerFilePath] string path = "")
    {
        var data = new TheoryData<string, int, string>();
        foreach (var line in File.ReadLines(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!, "language-tags.txt")))
        {
            if (line.StartsWith('#')) continue;
            var fields = line.Split('\t');
            data.Add(fields[0], int.Parse(fields[1], System.Globalization.CultureInfo.InvariantCulture), fields[2]);
        }
        return data;
    }

    private static uint Tag(string text) => Tags.Make(text.PadRight(4));

    [Theory]
    [MemberData(nameof(Reference))]
    public void Language_tags_give_the_systems_HarfBuzz_gives(string language, int asked, string expected)
    {
        Span<uint> tags = stackalloc uint[asked];
        var count = LanguageTags.FromBcp47(language, tags);
        if (asked == 1 && expected == "dflt")
        {
            // HarfBuzz's tests accept none, or dflt itself.
            Assert.True(count == 0 || tags[0] == ScriptTags.DefaultLanguage, $"{language}: {count} tags");
            return;
        }
        var want = expected == "-" ? [] : expected.Split(',').Select(t => t == "dflt" ? ScriptTags.DefaultLanguage : Tag(t)).ToArray();
        Assert.Equal(want, tags[..count].ToArray());
    }

    [Theory]
    // Canonicalized as HarfBuzz does: case, underscores, and anything else ending the tag.
    [InlineData("ZH_tw", "ZHT")]
    [InlineData("JA", "JAN")]
    [InlineData("en@x-hbotjan", "ENG")]
    [InlineData("", "")]
    [InlineData("@ja", "")]
    // Several systems in order, as many as fit.
    [InlineData("zh-Hant-MO", "ZHTM,ZHH")]
    [InlineData("acf", "FAN,CPP")]
    // A private-use tag for dflt, in any case, is dflt.
    [InlineData("x-hbotDFLT", "dflt")]
    // Long tags.
    [InlineData("sr-Latn-RS-x-0123456789012345678901234567890123456789012345678901234567890123456789", "SRB")]
    public void Language_tags_are_read_as_HarfBuzz_reads_them(string language, string expected)
    {
        var tags = OpenTypeLanguage.FromBcp47(language);
        Assert.Equal(expected.Length == 0 ? [] : expected.Split(',').Select(t => t == "dflt" ? ScriptTags.DefaultLanguage : Tag(t)).ToArray(),
            Enumerable.Range(0, tags.Count).Select(i => tags[i]).ToArray());
    }

    [Fact]
    public void Languages_compare_by_their_systems()
    {
        Assert.Equal(OpenTypeLanguage.FromBcp47("zh-TW"), OpenTypeLanguage.FromBcp47("zh-Hant"));
        Assert.Equal(OpenTypeLanguage.FromTag(Tag("ZHT")), OpenTypeLanguage.FromBcp47("zh-Hant"));
        Assert.NotEqual(OpenTypeLanguage.FromBcp47("zh-HK"), OpenTypeLanguage.FromBcp47("zh-Hant"));
        Assert.Equal(OpenTypeLanguage.Default, OpenTypeLanguage.FromTag(0));
        Assert.Equal(0, OpenTypeLanguage.FromBcp47("").Count);
        Assert.Equal("ZHTM,ZHH", OpenTypeLanguage.FromBcp47("zh-mo").ToString());
        Assert.Throws<ArgumentOutOfRangeException>(() => OpenTypeLanguage.FromBcp47("ja")[1]);
    }
}
