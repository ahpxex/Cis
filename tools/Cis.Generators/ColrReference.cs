using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Cis.Generators.OpenType;

namespace Cis.Generators;

/// <summary>
/// Draws every color glyph of <c>tests/Cis.Text.Tests/Synthetic/colr.ttf</c> with Chrome, for ColorRenderTests to compare
/// against; takes Chrome's executable, or finds it in the usual macOS place.
/// </summary>
/// <remarks>
/// Chrome draws COLR glyphs with its own implementation (Skia), an independent reading of the format. It writes
/// <c>colr-chrome.png</c>, a grid of cells, and <c>colr-chrome.txt</c>, the glyph each cell holds. Each cell is
/// <see cref="Cell"/> pixels square, with the glyph's origin at (<see cref="OriginX"/>, <see cref="OriginY"/>) and an em of <see cref="Em"/>
/// pixels; colors are straight sRGB, drawn with a black foreground. Run it again after changing colr.ttf.
/// </remarks>
internal static partial class ColrReference
{
    private const string Font = "tests/Cis.Text.Tests/Synthetic/colr.ttf";
    private const string ReferenceDirectory = "tests/Cis.Text.Tests/Reference";
    private const string DefaultChrome = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
    private const int Cell = 200;
    private const int Em = 75;
    private const int Columns = 8;
    private const int OriginX = 40;
    private const int OriginY = 120;

    public static string Run(string[] args)
    {
        if (args.Length > 1) throw GeneratorException.Usage();
        var chrome = args.Length == 1 ? args[0] : DefaultChrome;
        if (!File.Exists(chrome)) throw new GeneratorException($"no Chrome at {chrome}");

        var file = File.ReadAllBytes(Sources.InRepository(Font));
        var font = Sfnt.Read(file);
        var names = font.GlyphNames();
        // A glyph mapped from several characters is drawn from the last of them.
        var characters = new Dictionary<int, int>();
        foreach (var (character, glyph) in font.BestCmapGlyphs()) characters[glyph] = character;
        var glyphs = ColorGlyphs(font.Table("COLR") ?? throw new GeneratorException($"{Font} has no COLR table"));
        var rows = (glyphs.Count + Columns - 1) / Columns;
        var codes = string.Join(", ", glyphs.Select(g => characters.TryGetValue(g, out var c) ? c : throw new GeneratorException($"{Font} maps no character to glyph {g}")));
        var page = $$"""
            <!doctype html><meta charset="utf-8">
            <style>@font-face { font-family: colr; src: url(data:font/ttf;base64,{{Convert.ToBase64String(file)}}); }</style>
            <body><pre id="out"></pre><script>
            (async () => {
              await document.fonts.load("{{Em}}px colr");
              const canvas = document.createElement("canvas");
              canvas.width = {{Columns * Cell}};
              canvas.height = {{rows * Cell}};
              const context = canvas.getContext("2d");
              context.font = "{{Em}}px colr";
              context.fillStyle = "black";
              const codes = [{{codes}}];
              codes.forEach((code, i) => context.fillText(String.fromCodePoint(code),
                (i % {{Columns}}) * {{Cell}} + {{OriginX}}, Math.floor(i / {{Columns}}) * {{Cell}} + {{OriginY}}));
              document.getElementById("out").textContent = canvas.toDataURL("image/png");
            })();
            </script>
            """;

        var work = System.IO.Directory.CreateTempSubdirectory("cis-colr-").FullName;
        string dom, version;
        try
        {
            var path = Path.Combine(work, "page.html");
            File.WriteAllText(path, page, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            dom = RunChrome(chrome, "--headless=new", "--disable-gpu", "--no-first-run", $"--user-data-dir={work}/profile",
                "--virtual-time-budget=10000", "--dump-dom", "file://" + path);
            version = RunChrome(chrome, "--version").Trim();
        }
        finally
        {
            System.IO.Directory.Delete(work, recursive: true);
        }
        var drawn = DrawnUrl().Match(dom);
        var url = drawn.Success ? WebUtility.HtmlDecode(drawn.Groups[1].Value) : "";
        const string Prefix = "data:image/png;base64,";
        if (!url.StartsWith(Prefix, StringComparison.Ordinal)) throw new GeneratorException("Chrome drew nothing: " + url[..Math.Min(url.Length, 200)]);
        File.WriteAllBytes(Sources.InRepository($"{ReferenceDirectory}/colr-chrome.png"), Convert.FromBase64String(url[Prefix.Length..]));
        var list = new StringBuilder();
        list.Append(CultureInfo.InvariantCulture, $"# Synthetic/colr.ttf drawn by {version}: cell {Cell}, origin {OriginX} {OriginY}, em {Em}\n");
        foreach (var glyph in glyphs) list.Append(CultureInfo.InvariantCulture, $"{glyph} {names[glyph]}\n");
        Sources.Write($"{ReferenceDirectory}/colr-chrome.txt", list.ToString());
        return $"{glyphs.Count} glyphs in {rows} rows";
    }

    /// <summary>The glyphs COLR gives colors, of version 1's base glyph list and version 0's records, in glyph order.</summary>
    private static List<int> ColorGlyphs(byte[] colr)
    {
        var glyphs = new SortedSet<int>();
        int version = BinaryPrimitives.ReadUInt16BigEndian(colr);
        int records = BinaryPrimitives.ReadUInt16BigEndian(colr.AsSpan(2));
        var recordsOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(colr.AsSpan(4));
        for (var i = 0; i < records; i++) glyphs.Add(BinaryPrimitives.ReadUInt16BigEndian(colr.AsSpan(recordsOffset + 6 * i)));
        if (version >= 1)
        {
            var list = (int)BinaryPrimitives.ReadUInt32BigEndian(colr.AsSpan(14));
            if (list != 0)
            {
                var count = (int)BinaryPrimitives.ReadUInt32BigEndian(colr.AsSpan(list));
                for (var i = 0; i < count; i++) glyphs.Add(BinaryPrimitives.ReadUInt16BigEndian(colr.AsSpan(list + 4 + 6 * i)));
            }
        }
        return [.. glyphs];
    }

    private static string RunChrome(string chrome, params string[] arguments)
    {
        var start = new ProcessStartInfo(chrome) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new GeneratorException($"{chrome} didn't start");
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new GeneratorException($"Chrome exited with {process.ExitCode}: {error.Result.Trim()}");
        return output;
    }

    [GeneratedRegex("<pre id=\"out\">(.*?)</pre>", RegexOptions.Singleline)]
    private static partial Regex DrawnUrl();
}
