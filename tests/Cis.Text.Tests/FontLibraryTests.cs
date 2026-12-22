using Cis.Testing;

namespace Cis.Text.Tests;

/// <summary>
/// The font library over a source of test fonts: the chain of faces for a description (its families, the default,
/// then the fallback list, each restyled by matching and each face once), which face of it a grapheme cluster is drawn
/// with, what is loaded when, and the typefaces kept for faces, axis values and optical sizes.
/// </summary>
public class FontLibraryTests
{
    private static readonly string[] s_matchFiles =
    [
        "regular", "light", "bold", "black", "italic", "bold-italic", "condensed", "expanded", "medium-oblique",
        "light-oblique",
    ];

    private static FontLocation Synthetic(string file, string family = "", string? postScriptName = null) =>
        At(System.IO.Path.Combine(SyntheticTests.Directory, file), family, postScriptName);

    private static FontLocation Test(string file, string family = "") => At(TestFonts.Font(file), family, null);

    private static FontLocation At(string path, string family, string? postScriptName) =>
        new(path, postScriptName ?? FontFile.Load(path).Faces[0].PostScriptName, family);

    private static FontLocation NotoSans => Test("NotoSans-Subset.ttf", "Noto Sans");

    private static FontLocation Arabic => Test("NotoSansArabic-Subset.ttf", "Noto Sans Arabic");

    private static FontLocation Cjk => Test("NotoSansCJKsc-Subset.otf", "Noto Sans CJK SC");

    private static FontLocation Emoji => Test("NotoColorEmoji-Subset.ttf", "Noto Color Emoji");

    private static FontLocation Symbols => Synthetic("symbols.ttf", "Cis Symbols");

    /// <summary>A source with "Cis Match", "Cis Match Variable" and Noto Sans, the last the default.</summary>
    private static TestFontSource Source(params FontLocation[] fallback)
    {
        var source = new TestFontSource { Default = NotoSans };
        source.Add("Cis Match", [.. s_matchFiles.Select(name => Synthetic($"match-{name}.ttf", "Cis Match"))]);
        source.Add("Cis Match Variable",
        [
            Synthetic("match-variable.ttf", "Cis Match Variable"),
            Synthetic("match-variable.ttf", "Cis Match Variable", "CisMatchVariable-Bold"),
            Synthetic("match-variable-italic.ttf", "Cis Match Variable"),
        ]);
        source.Add("Noto Sans", [NotoSans]);
        source.Fallback.AddRange(fallback);
        return source;
    }

    private static List<string> Faces(FontLibrary.FontChain chain)
    {
        var names = new List<string>();
        for (var i = 0; chain.TryGet(i, out var entry); i++) names.Add(entry.Face.PostScriptName);
        return names;
    }

    [Fact]
    public void A_chain_is_the_described_families_then_the_default_then_the_fallback_list_each_face_once()
    {
        var source = Source(Arabic, Cjk, Emoji, NotoSans);
        var library = new FontLibrary(source);
        var chain = library.GetChain(new FontDescription(["Missing", "Cis Match", "cis match", "Noto Sans"], weight: 700), "ar");
        Assert.Equal(["CisMatch-Bold", "NotoSans-Regular", "NotoSansArabic-Regular", "NotoSansCJKsc-Regular", "NotoColorEmoji"], Faces(chain));
        // The fallback list is the first face's, for the chain's language.
        Assert.Contains("fallback CisMatch-Bold ar", source.Calls);
        Assert.Single(source.Calls, call => call.StartsWith("fallback", StringComparison.Ordinal));
        // Without families, the default family comes first.
        Assert.Equal("NotoSans-Regular", Faces(library.GetChain(FontDescription.Default, ""))[0]);
    }

    [Fact]
    public void Fallback_fonts_are_restyled_to_the_description_through_their_family()
    {
        var library = new FontLibrary(Source(Synthetic("match-regular.ttf", "Cis Match"), Synthetic("match-light.ttf"), Synthetic("match-black.ttf", "No Such Family")));
        var chain = library.GetChain(new FontDescription(weight: 900, style: FontStyle.Italic), "");
        // Cis Match's face for black italic is its bold italic; a font with no family, or one the source can't list,
        // is taken as it is.
        Assert.Equal(["NotoSans-Regular", "CisMatch-BoldItalic", "CisMatch-Light", "CisMatch-Black"], Faces(chain));
    }

    [Fact]
    public void The_default_font_is_restyled_through_its_family_where_the_source_lists_it()
    {
        var source = Source();
        source.Default = Synthetic("match-regular.ttf", "Cis Match");
        Assert.Equal("CisMatch-Bold", Faces(new FontLibrary(source).GetChain(new FontDescription(weight: 700), ""))[0]);
        // A family that doesn't hold the default face isn't its family.
        source.Default = Synthetic("match-light.ttf", "Noto Sans");
        Assert.Equal(["CisMatch-Light"], Faces(new FontLibrary(source).GetChain(new FontDescription(weight: 700), "")));
    }

    [Fact]
    public void A_face_is_one_face_through_every_location_that_names_it()
    {
        var source = Source(Synthetic("match-variable.ttf", "", "CisMatchVariable-Bold"));
        source.Add("Alias", [Synthetic("match-variable.ttf", "Alias", "CisMatchVariable-Bold")]);
        var chain = new FontLibrary(source).GetChain(new FontDescription(["Cis Match Variable", "Alias"]), "");
        Assert.Equal(["CisMatchVariable-Regular", "NotoSans-Regular"], Faces(chain));
    }

    [Fact]
    public void Fonts_are_loaded_only_when_text_needs_them()
    {
        var source = Source(Arabic, Cjk);
        var library = new FontLibrary(source);
        var chain = library.GetChain(new FontDescription(["Cis Match"]), "");
        Assert.Empty(source.Calls);
        Assert.Equal(0, chain.Find("A", -1));
        Assert.Equal(["family Cis Match"], source.Calls);
        // Arabic is in the first fallback font: the CJK font's family isn't listed (or its file read) yet.
        Assert.Equal(2, chain.Find("ب", 0));
        Assert.Equal(["family Cis Match", "default", "family Noto Sans", "fallback CisMatch-Regular ", "family Noto Sans Arabic"], source.Calls);
        Assert.Equal(3, chain.Find("汉", 2));
        Assert.Equal("family Noto Sans CJK SC", source.Calls[^1]);
        // Then everything is known.
        var calls = source.Calls.Count;
        Assert.Equal(0, chain.Find("\u05D0", 0));
        Assert.Equal(2, chain.Find("ب", 0));
        Assert.Equal(calls, source.Calls.Count);
        // Families are listed once for every chain that uses them.
        _ = library.GetChain(new FontDescription(["Cis Match"], weight: 700), "").Find("A", -1);
        Assert.Equal(calls, source.Calls.Count);
    }

    [Fact]
    public void Fonts_that_cannot_be_read_are_left_out()
    {
        var source = new TestFontSource { Default = new FontLocation("/nonexistent/font.ttf", "Missing") };
        source.Add("Broken",
        [
            new FontLocation("/nonexistent/font.ttf", "Missing", "Broken"),
            new FontLocation(new byte[100], "Garbage", "Broken"),
            Synthetic("collection.ttc", "Broken", "NoSuchFace"),
            Synthetic("match-bold.ttf", "Broken"),
        ]);
        var library = new FontLibrary(source);
        Assert.Equal(["CisMatch-Bold"], Faces(library.GetChain(new FontDescription(["Broken"]), "")));
        // With no font at all, there is no face to find.
        var chain = library.GetChain(FontDescription.Default, "");
        Assert.Empty(Faces(chain));
        Assert.Equal(-1, chain.Find("A", -1));
        Assert.Null(library.GetTypeface(FontDescription.Default, 12));
        Assert.Null(new FontLibrary(new TestFontSource()).GetTypeface(FontDescription.Default, 12));
    }

    [Fact]
    public void Family_names_are_asked_of_the_source_once_sorted_and_a_family_gives_the_faces_that_load()
    {
        var source = Source();
        source.Add("broken", [new FontLocation("/nonexistent/font.ttf", "Missing", "broken")]);
        var library = new FontLibrary(source);
        Assert.Null(library.KnownFamilyNames);

        // In order ignoring case, the same whatever the culture.
        Assert.Equal(["broken", "Cis Match", "Cis Match Variable", "Noto Sans"], library.GetFamilyNames());
        Assert.Same(library.GetFamilyNames(), library.KnownFamilyNames);
        Assert.Single(source.Calls, "family names");

        // A family's faces, found without case, each once (the bold instance is the variable face the regular one is);
        // a family whose faces don't load, or that isn't there, has none.
        Assert.Equal(["CisMatchVariable-Regular", "CisMatchVariable-Italic"],
            library.GetFamily("cis match variable").Select(static face => face.PostScriptName));
        Assert.Empty(library.GetFamily("broken"));
        Assert.Empty(library.GetFamily("Nothing"));
    }

    [Theory]
    // Emoji by default: color first, though a plain face comes before it.
    [InlineData("Cis Symbols", "😀", 1)]
    [InlineData("Cis Symbols", "😀\uFE0F", 1)]
    [InlineData("Cis Symbols", "😀\uFE0E", 0)]
    // Text by default: the first face with it.
    [InlineData("Cis Symbols", "❤", 0)]
    [InlineData("Cis Symbols", "❤\uFE0F", 1)]
    [InlineData("Noto Color Emoji", "❤", 0)]
    [InlineData("Noto Color Emoji", "❤\uFE0E", 1)]
    [InlineData("Noto Color Emoji", "😀\uFE0E", 1)]
    // No face of the presentation asked for: any face with it.
    [InlineData("Noto Color Emoji", "☺\uFE0F", 1)]
    [InlineData("Cis Symbols", "👍🏽", 1)]
    public void Emoji_presentation_prefers_a_color_face_and_text_presentation_a_plain_one(string family, string cluster, int expected)
    {
        var source = Source(family == "Cis Symbols" ? Emoji : Symbols);
        source.Add("Cis Symbols", [Symbols]);
        source.Add("Noto Color Emoji", [Emoji]);
        var chain = new FontLibrary(source).GetChain(new FontDescription([family]), "");
        // 0 is the family's face, 1 the default (which has no emoji), 2 the fallback.
        Assert.Equal(expected == 0 ? 0 : 2, chain.Find(cluster, -1));
    }

    [Fact]
    public void Emoji_presentation_goes_to_a_color_face_though_its_first_character_is_plain_there()
    {
        // As a keycap's # is plain in an emoji font: A is plain in the COLR font, and a color face for A️ all the same.
        var source = Source(Synthetic("colr.ttf"));
        var chain = new FontLibrary(source).GetChain(new FontDescription(["Cis Match"]), "");
        Assert.Equal(2, chain.Find("A\uFE0F", -1));
        Assert.Equal(0, chain.Find("A\uFE0E", -1));
        Assert.Equal(0, chain.Find("A", -1));
        // Text presentation of a character the color face draws in color: the plain face after it.
        Assert.Equal(1, chain.Find("G\uFE0E", -1));
        Assert.Equal(2, chain.Find("G\uFE0F", -1));
    }

    [Theory]
    // Spaces, digits, punctuation and lone marks go to the first face where it has them, whatever the face before...
    [InlineData(" ", 1, 0)]
    [InlineData("1", 1, 0)]
    [InlineData(",", 2, 0)]
    [InlineData("\u0300", 3, 0)]
    // ...and otherwise stay in the face before them where it has them, as tatweel does in Arabic and Syriac text...
    [InlineData("\u0640", 4, 4)]
    [InlineData("\u0640", 1, 1)]
    [InlineData("\uFF0C", 2, 2)]
    // ...or go to the first face with them.
    [InlineData("\u0640", 0, 1)]
    [InlineData("\u0640", 2, 1)]
    [InlineData("\uFF0C", 1, 2)]
    [InlineData("\uFF0C", 9, 2)]
    [InlineData("\uFF0C", -1, 2)]
    // A cluster with nothing to draw (though its filler is Hangul) stays in the face before it.
    [InlineData("\u115F", 1, 1)]
    [InlineData("\u200B", 4, 4)]
    [InlineData("\u200B", -1, 0)]
    // Characters of a script go to the first face with them.
    [InlineData("A", 1, 0)]
    [InlineData("\u0628", 2, 1)]
    [InlineData("\u6C49", 0, 2)]
    // No face has it: the first, whose missing glyph shows.
    [InlineData("\u05D0", 1, 0)]
    public void Common_characters_go_to_the_first_face_with_them_or_stay_with_the_text_before_them(string cluster, int previous, int expected)
    {
        // Noto Sans, Arabic, CJK, another Noto Sans (the same characters in another file), and Syriac.
        var chain = new FontLibrary(Source(Arabic, Cjk, Test("NotoSans-Synthetic.ttf"), Test("NotoSansSyriac-Subset.ttf", "Noto Sans Syriac"))).GetChain(FontDescription.Default, "");
        Assert.Equal(expected, chain.Find(cluster, previous));
    }

    [Fact]
    public void A_base_and_a_mark_count_where_the_face_has_their_composition()
    {
        var source = Source(NotoSans);
        source.Add("Source Sans 3", [Test("SourceSans3-Subset.otf", "Source Sans 3")]);
        var chain = new FontLibrary(source).GetChain(new FontDescription(["Source Sans 3"]), "");
        Assert.True(chain.TryGet(0, out var sourceSans));
        Assert.False(sourceSans.Face.TryGetGlyph(0x301, out _));
        Assert.Equal(0, chain.Find("e\u0301", -1));
        Assert.Equal(0, chain.Find("e\u0302", -1));
        // q and U+0301 have no composition: the face with the mark.
        Assert.Equal(1, chain.Find("q\u0301", -1));
        // Default ignorables need no glyph.
        Assert.Equal(0, chain.Find("e\u200D", -1));
        Assert.Equal(0, chain.Find("e\u0301\u034F", -1));
    }

    [Fact]
    public void Typefaces_are_kept_per_face_axis_values_and_optical_size()
    {
        var source = Source();
        source.Add("Reordered", [Synthetic("match-variable-italic.ttf"), Synthetic("match-variable.ttf")]);
        var library = new FontLibrary(source);
        var variable = new FontDescription(["Cis Match Variable"]);
        var regular = library.GetTypeface(variable, 12)!;
        Assert.Same(regular, library.GetTypeface(variable, 12));
        Assert.Same(regular, library.GetTypeface(new FontDescription(["Cis Match Variable"]), 12));
        // Descriptions that set the same axes share typefaces, whatever their families.
        Assert.Same(regular, library.GetTypeface(new FontDescription(["Missing", "Cis Match Variable"]), 12));
        Assert.Same(regular, library.GetTypeface(new FontDescription(["Reordered"]), 12));
        Assert.Same(regular, library.GetTypeface(new FontDescription(["Cis Match Variable"], variations: []), 12));
        var set = library.GetTypeface(new FontDescription(["Cis Match Variable"], variations: [new("wght", 500)]), 12);
        Assert.NotSame(regular, set);
        Assert.Same(set, library.GetTypeface(new FontDescription(["Missing", "Cis Match Variable"], variations: [new("wght", 500)]), 12));
        Assert.NotSame(set, library.GetTypeface(new FontDescription(["Cis Match Variable"], variations: [new("wght", 500), new("wdth", 80)]), 12));
        // The file and its named instance are one face, parsed once.
        var bold = library.GetTypeface(new FontDescription(["Cis Match Variable"], weight: 650), 12)!;
        Assert.Same(regular.Face, bold.Face);
        // Axes in the face's order: wght 200–400–800, wdth 75–100–125, opsz 8–12–48, slnt -12–0.
        Assert.Equal([0.625f, 0, 0, 0], bold.Coordinates.ToArray());
        Assert.Equal([0, 0, 0.5f, 0], library.GetTypeface(variable, 30)!.Coordinates.ToArray());
        // Past the axis, sizes share the typeface at its end.
        Assert.Same(library.GetTypeface(variable, 50), library.GetTypeface(variable, 100));
        Assert.Same(regular, library.GetTypeface(variable, 0));
        var fixedSize = new FontDescription(["Cis Match Variable"], opticalSizing: false);
        Assert.Same(library.GetTypeface(fixedSize, 12), library.GetTypeface(fixedSize, 30));
        // A face with no optical size axis has one typeface for every size.
        var match = new FontDescription(["Cis Match"]);
        Assert.Same(library.GetTypeface(match, 12), library.GetTypeface(match, 30));
        Assert.False(library.GetTypeface(match, 30)!.IsVariationInstance);
        Assert.Equal("Italic", library.GetTypeface(new FontDescription(["Cis Match Variable"], style: FontStyle.Italic), 12)!.Face.SubfamilyName);
    }

    [Fact]
    public void The_typefaces_kept_are_bounded_least_recently_used_first_out()
    {
        var library = new FontLibrary(Source(), typefaceCapacity: 2);
        var variable = new FontDescription(["Cis Match Variable"]);
        var ten = library.GetTypeface(variable, 10);
        var twenty = library.GetTypeface(variable, 20);
        Assert.Same(ten, library.GetTypeface(variable, 10));
        _ = library.GetTypeface(variable, 30);
        Assert.Same(ten, library.GetTypeface(variable, 10));
        Assert.NotSame(twenty, library.GetTypeface(variable, 20));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FontLibrary(new TestFontSource(), 0));
    }

    [Fact]
    public void Chains_are_kept_per_description_and_language()
    {
        var source = Source(Arabic);
        var library = new FontLibrary(source);
        var chain = library.GetChain(new FontDescription(["Cis Match"]), "ar");
        Assert.Same(chain, library.GetChain(new FontDescription(["Cis Match"]), "ar"));
        Assert.NotSame(chain, library.GetChain(new FontDescription(["Cis Match"]), "fa"));
        Assert.NotSame(chain, library.GetChain(new FontDescription(["Cis Match"], weight: 700), "ar"));
        _ = library.GetChain(new FontDescription(["Cis Match"]), "fa").Find("ب", -1);
        Assert.Contains("fallback CisMatch-Regular fa", source.Calls);
    }

    [Fact]
    public void The_chains_kept_are_bounded_least_recently_used_first_out()
    {
        var library = new FontLibrary(Source());
        var first = library.GetChain(new FontDescription(weight: 1), "");
        var second = library.GetChain(new FontDescription(weight: 2), "");
        for (var weight = 3; weight <= FontLibrary.ChainCapacity; weight++) _ = library.GetChain(new FontDescription(weight: weight), "");
        Assert.Same(first, library.GetChain(new FontDescription(weight: 1), ""));
        _ = library.GetChain(new FontDescription(weight: 999), "");
        Assert.Same(first, library.GetChain(new FontDescription(weight: 1), ""));
        Assert.NotSame(second, library.GetChain(new FontDescription(weight: 2), ""));
    }

    [Fact]
    public void Finding_faces_and_typefaces_again_allocates_nothing()
    {
        var library = new FontLibrary(Source(Arabic, Cjk, Emoji));
        var description = new FontDescription(["Cis Match Variable"], weight: 600);
        string[] clusters = ["A", " ", "ب", "汉", "😀", "❤\uFE0E", "e\u0301", "\u05D0"];
        void Run()
        {
            var chain = library.GetChain(description, "en");
            var previous = -1;
            foreach (var cluster in clusters)
            {
                previous = chain.Find(cluster, previous);
                Assert.True(chain.TryGet(previous, out var entry));
                _ = library.GetTypeface(entry, description, 14);
            }
        }
        Run();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Run));
    }

    [Fact]
    public void A_library_gives_the_same_faces_from_many_threads()
    {
        string[] clusters = ["A", "ب", "汉", "😀", " ", "1", "\u05D0"];
        FontDescription[] descriptions = [FontDescription.Default, new(["Cis Match"], weight: 700), new(["Cis Match Variable"], width: 80)];
        var expected = descriptions.Select(d => Answers(new FontLibrary(Source(Arabic, Cjk, Emoji)), d)).ToArray();
        for (var round = 0; round < 20; round++)
        {
            var library = new FontLibrary(Source(Arabic, Cjk, Emoji));
            var results = new string[8][];
            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 },
                i => results[i] = Answers(library, descriptions[i % descriptions.Length]));
            for (var i = 0; i < results.Length; i++) Assert.Equal(expected[i % descriptions.Length], results[i]);
        }

        string[] Answers(FontLibrary library, FontDescription description)
        {
            var chain = library.GetChain(description, "");
            return [.. clusters.Select(c => chain.TryGet(chain.Find(c, 0), out var e) ? $"{e.Face.PostScriptName} {library.GetTypeface(e, description, 20).Face == e.Face}" : "")];
        }
    }
}
