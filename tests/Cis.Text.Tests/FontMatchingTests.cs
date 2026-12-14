using Cis.Graphics;

namespace Cis.Text.Tests;

/// <summary>
/// CSS's font matching over the match-*.ttf families (Cis.Generators synthetic-fonts): width, then style, then weight,
/// by the search orders of CSS Fonts 4 §5.2, and the axis values a variable face is then set to.
/// </summary>
public class FontMatchingTests
{
    // In this order: ties go to the first.
    private static readonly FontFace[] s_static =
    [
        .. new[]
        {
            "regular", "light", "bold", "black", "italic", "bold-italic", "condensed", "expanded", "medium-oblique",
            "light-oblique",
        }.Select(name => SyntheticTests.Load($"match-{name}.ttf")),
    ];

    private static readonly FontFace[] s_variable = [SyntheticTests.Load("match-variable.ttf"), SyntheticTests.Load("match-variable-italic.ttf")];

    private static string Match(FontDescription description, params string[] only)
    {
        var faces = only.Length == 0 ? s_static : [.. s_static.Where(f => only.Contains(f.PostScriptName["CisMatch-".Length..]))];
        return faces[FontMatcher.Match(faces, description).Index].PostScriptName["CisMatch-".Length..];
    }

    [Fact]
    public void The_faces_are_classed_as_their_files_say()
    {
        Assert.Equal(["Regular", "Light", "Bold", "Black", "Italic", "BoldItalic", "Condensed", "Expanded", "MediumOblique", "LightOblique"],
            s_static.Select(f => f.PostScriptName["CisMatch-".Length..]));
        Assert.Equal([400, 300, 700, 900, 400, 700, 400, 400, 500, 300], s_static.Select(f => f.Weight));
        Assert.Equal([5, 5, 5, 5, 5, 5, 3, 7, 5, 5], s_static.Select(f => f.Width));
        Assert.Equal(FontStyle.Oblique, s_static[^1].Style);
        Assert.Equal(-6f, s_static[^1].ItalicAngle);
        Assert.Equal(-12f, s_static[^2].ItalicAngle);
        Assert.Equal(FontStyle.Italic, s_static[4].Style);
    }

    [Theory]
    [InlineData(400, "Regular")]
    [InlineData(700, "Bold")]
    // Above 500, heavier first.
    [InlineData(600, "Bold")]
    [InlineData(950, "Black")]
    // From 400 to 500, up to 500 first, then lighter: not the closer 700 for 450... and not 500's oblique face.
    [InlineData(450, "Regular")]
    [InlineData(500, "Regular")]
    // Below 400, lighter first, then heavier.
    [InlineData(350, "Light")]
    [InlineData(250, "Light")]
    [InlineData(1, "Light")]
    public void Weight_is_searched_as_CSS_orders_it(float weight, string expected) =>
        Assert.Equal(expected, Match(new FontDescription(weight: weight)));

    [Theory]
    [InlineData(100, "Regular")]
    [InlineData(75, "Condensed")]
    // At or below 100%, narrower first, even past a closer wider face.
    [InlineData(80, "Condensed")]
    [InlineData(90, "Condensed")]
    [InlineData(60, "Condensed")]
    // Above 100%, wider first, then narrower.
    [InlineData(110, "Expanded")]
    [InlineData(130, "Expanded")]
    public void Width_is_searched_as_CSS_orders_it(float width, string expected) =>
        Assert.Equal(expected, Match(new FontDescription(width: width)));

    [Fact]
    public void Width_is_matched_before_style_and_style_before_weight()
    {
        // No condensed italic: width wins.
        Assert.Equal("Condensed", Match(new FontDescription(width: 75, style: FontStyle.Italic)));
        // No black italic: style wins, then the heaviest italic.
        Assert.Equal("BoldItalic", Match(new FontDescription(weight: 900, style: FontStyle.Italic)));
        Assert.Equal("Italic", Match(new FontDescription(weight: 300, style: FontStyle.Italic)));
    }

    [Theory]
    // Italic: italics, then obliques of 11 degrees or more, then slighter ones (not 0), then upright faces.
    [InlineData(FontStyle.Italic, null, "Italic", new string[0])]
    [InlineData(FontStyle.Italic, null, "MediumOblique", new[] { "Regular", "MediumOblique", "Bold" })]
    [InlineData(FontStyle.Italic, null, "Regular", new[] { "Regular", "Bold" })]
    // Oblique from 11 degrees: steeper first, then slighter (down to but not 0), then italics, then upright.
    [InlineData(FontStyle.Oblique, null, "MediumOblique", new string[0])]
    [InlineData(FontStyle.Oblique, 40f, "MediumOblique", new string[0])]
    [InlineData(FontStyle.Oblique, 14f, "Italic", new[] { "Regular", "Italic" })]
    // Below 11 degrees: slighter first (the 6 degrees of the light face, though 12 is as close), then steeper.
    [InlineData(FontStyle.Oblique, 9f, "LightOblique", new string[0])]
    [InlineData(FontStyle.Oblique, 5f, "LightOblique", new string[0])]
    [InlineData(FontStyle.Oblique, 5f, "MediumOblique", new[] { "Regular", "MediumOblique" })]
    // From 11 degrees, steeper first.
    [InlineData(FontStyle.Oblique, 11f, "MediumOblique", new string[0])]
    // A negative angle mirrors the search: upright (oblique 0) comes before any face leaning right.
    [InlineData(FontStyle.Oblique, -14f, "Regular", new string[0])]
    // Normal: upright and other obliques of 0 degrees or more, then italics.
    [InlineData(FontStyle.Normal, null, "Regular", new string[0])]
    [InlineData(FontStyle.Normal, null, "MediumOblique", new[] { "Italic", "MediumOblique" })]
    [InlineData(FontStyle.Normal, null, "Italic", new[] { "Italic", "BoldItalic" })]
    public void Style_is_searched_as_CSS_orders_it(FontStyle style, float? angle, string expected, string[] only) =>
        Assert.Equal(expected, Match(new FontDescription(style: style, obliqueAngle: angle), only));

    private static Dictionary<string, float> Variable(FontDescription description, float size, out string face)
    {
        var match = FontMatcher.Match(s_variable, description);
        face = s_variable[match.Index].SubfamilyName;
        return FontMatcher.Variations(s_variable[match.Index], match, description, size).ToDictionary(v => v.Tag, v => v.Value);
    }

    [Fact]
    public void A_variable_face_is_set_to_the_values_matching_chose_within_its_axes()
    {
        Assert.Equal(new Dictionary<string, float> { ["wght"] = 400, ["wdth"] = 100, ["opsz"] = 12, ["slnt"] = 0 },
            Variable(FontDescription.Default, 12, out var face));
        Assert.Equal("Regular", face);
        Assert.Equal(650, Variable(new FontDescription(weight: 650), 12, out _)["wght"]);
        // Past the axis: the nearest value it reaches, found by the weight search.
        Assert.Equal(800, Variable(new FontDescription(weight: 900), 12, out _)["wght"]);
        Assert.Equal(200, Variable(new FontDescription(weight: 100), 12, out _)["wght"]);
        Assert.Equal(80, Variable(new FontDescription(width: 80), 12, out _)["wdth"]);
        Assert.Equal(75, Variable(new FontDescription(width: 60), 12, out _)["wdth"]);
        Assert.Equal(125, Variable(new FontDescription(width: 300), 12, out _)["wdth"]);
    }

    [Fact]
    public void Slant_and_italics_come_from_the_slnt_axis_and_the_italic_face()
    {
        // slnt counts counter-clockwise: a clockwise oblique of 10 degrees is slnt -10.
        Assert.Equal(-10, Variable(new FontDescription(style: FontStyle.Oblique, obliqueAngle: 10), 12, out var face)["slnt"]);
        Assert.Equal("Regular", face);
        Assert.Equal(-12, Variable(new FontDescription(style: FontStyle.Oblique), 12, out _)["slnt"]);
        var italic = Variable(new FontDescription(weight: 300, style: FontStyle.Italic), 12, out face);
        Assert.Equal("Italic", face);
        Assert.Equal(new Dictionary<string, float> { ["wght"] = 300 }, italic);
    }

    [Theory]
    [InlineData(12, 12)]
    [InlineData(30, 30)]
    [InlineData(100, 48)]
    [InlineData(4, 8)]
    [InlineData(0, 12)]
    [InlineData(float.NaN, 12)]
    public void Optical_size_follows_the_text_size_within_the_axis(float size, float opsz) =>
        Assert.Equal(opsz, Variable(FontDescription.Default, size, out _)["opsz"]);

    [Fact]
    public void Optical_sizing_can_be_turned_off_and_axes_set_directly()
    {
        Assert.Equal(12, Variable(new FontDescription(opticalSizing: false), 30, out _)["opsz"]);
        var set = Variable(new FontDescription(weight: 700, variations: [new FontVariation("opsz", 20), new FontVariation("wght", 333), new FontVariation("wght", 345)]), 30, out _);
        Assert.Equal(20, set["opsz"]);
        Assert.Equal(345, set["wght"]);
        Assert.Equal(-12, Variable(new FontDescription(variations: [new FontVariation("slnt", -40)]), 30, out _)["slnt"]);
    }

    [Fact]
    public void Descriptions_with_the_same_values_are_equal()
    {
        var a = new FontDescription(["Cis Match", "Other"], 700, 90, FontStyle.Oblique, 9, false, [new FontVariation("wght", 1)]);
        var b = new FontDescription(["Cis Match", "Other"], 700, 90, FontStyle.Oblique, 9, false, [new FontVariation("wght", 1)]);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, new FontDescription(["Cis Match"], 700, 90, FontStyle.Oblique, 9, false, [new FontVariation("wght", 1)]));
        // The angle counts only for oblique.
        Assert.Equal(new FontDescription(obliqueAngle: 3), FontDescription.Default);
        Assert.Throws<ArgumentOutOfRangeException>(() => new FontDescription(weight: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FontDescription(width: float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FontDescription(style: FontStyle.Oblique, obliqueAngle: 91));
        Assert.Throws<ArgumentException>(() => new FontDescription([" "]));
    }
}
