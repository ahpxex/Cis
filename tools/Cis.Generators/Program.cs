using System.Globalization;

namespace Cis.Generators;

/// <summary>
/// Generates the tables the libraries compile in (the <c>*.g.cs</c> files) from the data they derive from: the Unicode
/// Character Database and HarfBuzz's sources, of the versions each generator names, and the control functions of
/// Cis.UI from the list of them in <see cref="MarkupFunctions"/>. The output is checked in, so
/// building needs none of that data; a generator runs again only when its source moves to a new version. Each one
/// checks the version of what it reads and stops at anything it doesn't expect, rather than writing a table that
/// may be wrong.
/// </summary>
/// <remarks>
/// Run from anywhere in the repository (the output goes to its fixed place in it):
/// <code>dotnet run -c Release --project tools/Cis.Generators -- &lt;generator&gt; &lt;arguments&gt;</code>
/// HarfBuzz's sources are its release tarball, unpacked (<c>&lt;harfbuzz&gt;</c>), or the <c>src</c> directory in it; the UCD is
/// UCD.zip, unpacked. Some commands make test data rather than tables: <c>language-tag-reference</c> asks the HarfBuzz
/// library, <c>shaping-reference</c> asks hb-shape, <c>inhouse-cases</c> prepares HarfBuzz's in-house tests for it,
/// <c>shaping-fonts</c> builds the test fonts the shaping reference is written for, <c>colr-reference</c> has Chrome
/// draw the color glyphs of the synthetic COLR font, and <c>jpeg-suite</c> has libjpeg-turbo encode and decode the JPEG
/// decoder's test images. <c>walk-book</c> writes the book the books app's walk script reads, <c>app-icons</c> draws
/// the samples' app icons, <c>sample-animation</c> the animated picture the gallery plays, and <c>sample-video</c> has
/// AVFoundation encode its clip (on macOS only).
/// </remarks>
internal static class Program
{
    private static readonly Generator[] s_generators =
    [
        new("character-data", "<ucd>", CharacterData.Run),
        new("arabic-tables", "<ucd>", ArabicTables.Run),
        new("indic-tables", "<harfbuzz/src> <ucd> [<harfbuzz dump>]", IndicTables.Run),
        new("use-tables", "<harfbuzz/src> <ucd> [<harfbuzz dump>]", UseTables.Run),
        new("syllable-machines", "<harfbuzz/src>", SyllableMachines.Run),
        new("vowel-constraints", "<harfbuzz/src> <ucd>", VowelConstraints.Run),
        new("language-tags", "<harfbuzz/src>", LanguageTags.Run),
        new("aat-feature-mappings", "<harfbuzz/src>", AatFeatureMappings.Run),
        new("cmap-tables", "<harfbuzz/src>", CmapTables.Run),
        new("language-tag-reference", "<harfbuzz>", LanguageTagReference.Run),
        new("inhouse-cases", "<harfbuzz> <ucd> <cases.json>", InhouseCases.Run),
        new("colr-reference", "[<chrome>]", ColrReference.Run),
        new("shaping-fonts", "", ShapingFonts.Run),
        new("synthetic-fonts", "", SyntheticFonts.Run),
        new("shaping-reference", "<hb-shape> [<cases.json> <output.txt.gz>]", ShapingReference.Run),
        new("jpeg-suite", "[<cjpeg> <djpeg>]", JpegSuite.Run),
        new("markup-functions", "", MarkupFunctions.Run),
        new("wayland-protocols", "", WaylandProtocols.Run),
        new("xhtml-entities", "<directory of xhtml-lat1.ent, xhtml-symbol.ent, xhtml-special.ent>", XhtmlEntities.Run),
        new("hyphenation-patterns", "<directory of hyph-en-us.tex>", HyphenationPatterns.Run),
        new("walk-book", "", WalkBook.Run),
        new("app-icons", "", AppIcons.Run),
        new("sample-video", "", SampleVideo.Run),
        new("sample-animation", "", SampleAnimation.Run),
    ];

    public static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var generator = args.Length > 0 ? Array.Find(s_generators, g => g.Name == args[0]) : null;
        if (generator is null)
        {
            Console.Error.WriteLine("usage: dotnet run -c Release --project tools/Cis.Generators -- <generator> <arguments>");
            Console.Error.WriteLine();
            foreach (var g in s_generators) Console.Error.WriteLine($"  {g.Name} {g.Arguments}");
            return 2;
        }
        try
        {
            Console.WriteLine(generator.Run(args[1..]));
            return 0;
        }
        catch (GeneratorException e)
        {
            Console.Error.WriteLine($"{generator.Name}: {e.Message}");
            if (e.IsUsage) Console.Error.WriteLine($"usage: {generator.Name} {generator.Arguments}");
            return 1;
        }
    }

    /// <summary>A generator: its command name, the arguments it takes, and what runs it (returning a summary).</summary>
    private sealed record Generator(string Name, string Arguments, Func<string[], string> Run);
}
