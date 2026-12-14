namespace Cis.Generators;

/// <summary>
/// Builds the shaping test fonts the shaping reference is written for, in <c>tests/Cis.Testing/Fonts</c>: fonts made
/// from nothing, and Noto subsets given lookups of their own (<see cref="SyntheticTestFonts"/>), whose lookups and
/// tables reach the shaper's steps that real fonts leave alone. Each is built as fontTools 4.63 first built it, so the
/// files come out unchanged; Cis.Generators.Tests checks they do.
/// </summary>
/// <remarks>
/// <code>dotnet run -c Release --project tools/Cis.Generators -- shaping-fonts</code>
/// Run it when a font's definition changes, then <c>shaping-reference</c> for the data shaped with them.
/// </remarks>
internal static class ShapingFonts
{
    public const string Directory = "tests/Cis.Testing/Fonts/";

    /// <summary>Every font, by file name, and how it is built.</summary>
    public static IEnumerable<(string Name, Func<byte[]> Build)> All() =>
    [
        .. AatTestFonts.Fonts(),
        (IndicTestFonts.New, () => IndicTestFonts.Build(old: false)),
        (IndicTestFonts.Old, () => IndicTestFonts.Build(old: true)),
        (UseTestFonts.Full, UseTestFonts.BuildFull),
        (UseTestFonts.Dev3, UseTestFonts.BuildDev3),
        (VariationTestFonts.Lookups, VariationTestFonts.Build),
        .. SyntheticTestFonts.Fonts(),
    ];

    public static string Run(string[] args)
    {
        if (args.Length != 0) throw GeneratorException.Usage();
        var written = 0;
        var fonts = 0;
        foreach (var (name, build) in All())
        {
            fonts++;
            if (Sources.WriteIfChanged(Sources.InRepository(Directory + name), build())) written++;
        }
        return $"{fonts} fonts, {written} changed";
    }
}
