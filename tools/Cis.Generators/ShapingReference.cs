using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Cis.Generators.OpenType;

namespace Cis.Generators;

/// <summary>A group of texts shaped alike, as hb-shape takes them.</summary>
internal sealed record ShapingCase
{
    /// <summary>The font: a file of the test fonts, or a full path.</summary>
    public required string Font { get; init; }

    public string Script { get; init; } = "Latn";

    public string Direction { get; init; } = "ltr";

    /// <summary>An OpenType language system tag, or null for none (hb-shape's dflt).</summary>
    public string? Language { get; init; }

    /// <summary>A BCP 47 language tag, given to hb-shape as it is; takes the place of <see cref="Language"/>.</summary>
    public string? Bcp47 { get; init; }

    /// <summary>hb-shape's feature string: tag, +tag, -tag, tag=value, tag[start:end], tag[start:end]=value.</summary>
    public string Features { get; init; } = "";

    /// <summary>The location in the design space, its axes in order of their tags.</summary>
    public IReadOnlyList<(string Axis, double Value)> Variations { get; init; } = [];

    /// <summary>The size in points (hb-shape's <c>--font-ptem</c>), or null (or zero) for none.</summary>
    public double? Ptem { get; init; }

    public bool Bot { get; init; }

    public bool Eot { get; init; }

    /// <summary>The text before and after each text, as context.</summary>
    public string Before { get; init; } = "";

    public string After { get; init; } = "";

    public IReadOnlyList<string> Texts { get; init; } = [];

    /// <summary>Tables removed from the font, here and in the test alike, or null.</summary>
    public IReadOnlyList<string>? Drop { get; init; }

    /// <summary>
    /// Tables and whether the group shapes differently without each: checked, so that a table HarfBuzz rejects or
    /// ignores can't pass for one it applies.
    /// </summary>
    public IReadOnlyList<(string Table, bool Changes)> Changes { get; init; } = [];
}

/// <summary>
/// Writes the shaping reference data Cis.Text's shaper is checked against (<c>tests/Cis.Text.Tests/Shaping/
/// shaping-reference.txt.gz</c>), using HarfBuzz's hb-shape of <see cref="Sources.HarfBuzzVersion"/> as the oracle;
/// takes the path of that hb-shape. With a JSON file of case groups (as <see cref="InhouseCases"/> writes them, or as
/// written by hand for the system's fonts, which can't be committed) and an output path, writes the data for those
/// instead; see ShapingReferenceTests.
/// </summary>
/// <remarks>
/// <para>
/// hb-shape runs with HarfBuzz's own OpenType font functions and shaper (<c>--font-funcs=ot --shapers=ot</c>), never
/// CoreText. It reports clusters as character (code point) indices; they, and feature ranges, are turned into the UTF-16
/// offsets Cis uses.
/// </para>
/// <para>Each case group is written as a header line:</para>
/// <code>
/// @ &lt;font&gt; script=&lt;ISO 15924&gt; direction=&lt;ltr|rtl&gt; language=&lt;OpenType tag, bcp47:&lt;BCP 47 tag&gt;, or -&gt; features=&lt;list or -&gt; \
///   variations=&lt;list or -&gt; bot=&lt;0|1&gt; eot=&lt;0|1&gt; before=&lt;escaped&gt; after=&lt;escaped&gt; [drop=&lt;tags&gt;] [ptem=&lt;size&gt;]
/// </code>
/// <para>
/// (before and after escape spaces as well), followed by one line per text: the text (UTF-16 code units outside
/// printable ASCII, and # and @, which start comment and header lines, escaped as \uXXXX; a backslash as \\; a text of
/// just -, which stands for an empty one, as -), a tab, and the glyphs as <c>gid,cluster,x_advance,x_offset,
/// y_offset,flags</c> separated by spaces. Features are <c>tag=value</c> or <c>tag=value@start:end</c> (UTF-16
/// offsets). <c>drop</c> lists tables removed from the font, here and in the test alike, to reach the fallbacks for fonts
/// without them (positioning marks and spaces without GPOS, glyph classes without GDEF). <c>ptem</c> is the size in
/// points the text is set at, which Apple's trak table depends on. The file is gzipped, and left alone when what it
/// holds is unchanged.
/// </para>
/// <para>
/// Before writing, it checks that each group with <see cref="ShapingCase.Changes"/> shapes differently without each
/// table it names exactly when it says the table changes the result.
/// </para>
/// </remarks>
internal static class ShapingReference
{
    public const string Output = "tests/Cis.Text.Tests/Shaping/shaping-reference.txt.gz";

    public const string Fonts = "tests/Cis.Testing/Fonts";

    private const string Options = "--font-funcs=ot --shapers=ot --no-glyph-names --show-flags --output-format=json";

    public static string Run(string[] args)
    {
        if (args.Length is not (1 or 3)) throw GeneratorException.Usage();
        var hbShape = new HbShape(args[0]);
        if (args.Length == 3)
        {
            var local = ReadCases(args[1]);
            return Write(hbShape, local, "/", Path.GetFullPath(args[2]));
        }
        var fonts = Sources.InRepository(Fonts);
        var cases = ShapingCases.All(font => Sfnt.Read(Path.Combine(fonts, font)).BestCmap());
        CheckTables(hbShape, cases, fonts);
        return Write(hbShape, cases, fonts, Sources.InRepository(Output));
    }

    /// <summary>Fails unless each group with changes shapes differently without each table it names exactly when it says so.</summary>
    private static void CheckTables(HbShape hbShape, List<ShapingCase> cases, string fonts)
    {
        var checks = cases.SelectMany(c => c.Changes.Select(change => (Case: c, change.Table, change.Changes))).ToArray();
        Parallel.ForEach(checks, check =>
        {
            var path = Path.Combine(fonts, check.Case.Font);
            var withTable = hbShape.Shape(check.Case, path, check.Case.Drop ?? []);
            var without = hbShape.Shape(check.Case, path, [.. check.Case.Drop ?? [], check.Table]);
            if (!withTable.SequenceEqual(without) != check.Changes)
            {
                throw new GeneratorException(
                    $"the {check.Table} table {(check.Changes ? "does nothing" : "changes the result")} in a group of {check.Case.Font}: {Header(check.Case, check.Case.Texts.Count > 0 ? check.Case.Texts[0] : "")}");
            }
        });
    }

    private static string Write(HbShape hbShape, List<ShapingCase> cases, string fonts, string output)
    {
        var shaped = new string[cases.Count][];
        Parallel.For(0, cases.Count, i => shaped[i] = hbShape.Shape(cases[i], Path.Combine(fonts, cases[i].Font), cases[i].Drop ?? []));
        var body = new StringBuilder();
        body.Append(CultureInfo.InvariantCulture, $"# Generated by Cis.Generators shaping-reference with {hbShape.Version}.\n");
        body.Append(CultureInfo.InvariantCulture, $"# hb-shape {Options}, per group.\n");
        for (var i = 0; i < cases.Count; i++)
        {
            // Features with ranges depend on the text (UTF-16 offsets), so each text gets its own header when they do.
            var ranged = cases[i].Features.Contains('[', StringComparison.Ordinal);
            string? last = null;
            for (var t = 0; t < cases[i].Texts.Count; t++)
            {
                var text = cases[i].Texts[t];
                var header = Header(cases[i], text);
                if (header != last || ranged)
                {
                    body.Append(header).Append('\n');
                    last = header;
                }
                body.Append(Escape(text)).Append('\t').Append(shaped[i][t]).Append('\n');
            }
        }
        var written = WriteGzip(output, body.ToString());
        return $"{(written ? "wrote" : "unchanged:")} {output} ({cases.Count} groups)";
    }

    /// <summary>Writes the text gzipped, unless the file already holds it; says whether it wrote.</summary>
    public static bool WriteGzip(string path, string text)
    {
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
        if (File.Exists(path))
        {
            using var existing = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
            using var content = new MemoryStream();
            existing.CopyTo(content);
            if (content.ToArray().AsSpan().SequenceEqual(bytes)) return false;
        }
        using (var file = File.Create(path))
        using (var gzip = new GZipStream(file, CompressionLevel.SmallestSize))
            gzip.Write(bytes);
        return true;
    }

    private static string Header(ShapingCase c, string text)
    {
        var language = c.Language ?? (c.Bcp47 is not null ? "bcp47:" + c.Bcp47 : "-");
        var variations = c.Variations.Count == 0 ? "-" : string.Join(",", c.Variations.Select(v => $"{v.Axis}={FormatG(v.Value)}"));
        var header = $"@ {c.Font} script={c.Script} direction={c.Direction} language={language} features={FeaturesFor(c.Features, text)} " +
            $"variations={variations} bot={(c.Bot ? 1 : 0)} eot={(c.Eot ? 1 : 0)} before={EscapeField(c.Before)} after={EscapeField(c.After)}";
        if (c.Drop is { Count: > 0 }) header += " drop=" + string.Join(",", c.Drop);
        if (c.Ptem is { } ptem && ptem != 0) header += " ptem=" + FormatG(ptem);
        return header;
    }

    /// <summary>A text, as the reference writes it: printable ASCII but # and @, everything else as \uXXXX.</summary>
    private static string Escape(string text)
    {
        // A lone "-" stands for an empty text or field.
        if (text == "-") return "\\u002D";
        var escaped = new StringBuilder();
        foreach (var unit in text)
        {
            if (unit == '\\') escaped.Append("\\\\");
            else if (unit is >= ' ' and < '\x7F' and not ('#' or '@')) escaped.Append(unit);
            else escaped.Append(CultureInfo.InvariantCulture, $"\\u{(int)unit:X4}");
        }
        return escaped.ToString();
    }

    /// <summary>Context text for a header field, which a space would end: escaped as text is, and spaces too; - when empty.</summary>
    private static string EscapeField(string text)
    {
        var escaped = Escape(text).Replace(" ", "\\u0020", StringComparison.Ordinal);
        return escaped.Length == 0 ? "-" : escaped;
    }

    /// <summary>The UTF-16 offset of each character (code point) index, and of the end.</summary>
    private static int[] Utf16Offsets(string text)
    {
        var offsets = new List<int> { 0 };
        for (var i = 0; i < text.Length; i += char.IsSurrogatePair(text, i) ? 2 : 1)
            offsets.Add(offsets[^1] + (char.IsSurrogatePair(text, i) ? 2 : 1));
        return [.. offsets];
    }

    /// <summary>The features of a group for one text: ranges in characters made ranges in UTF-16 offsets.</summary>
    private static string FeaturesFor(string spec, string text)
    {
        if (spec.Length == 0) return "-";
        var offsets = Utf16Offsets(text);
        var characters = offsets.Length - 1;
        var features = new List<string>();
        foreach (var (tag, value, start, end) in ParseFeatures(spec))
        {
            if (start == 0 && end is null)
            {
                features.Add($"{tag}={value}");
            }
            else
            {
                var low = offsets[Math.Min(start, characters)];
                var high = end is { } e ? offsets[Math.Min(e, characters)] : 0x7FFFFFFF;
                features.Add($"{tag}={value}@{low}:{high}");
            }
        }
        return string.Join(",", features);
    }

    /// <summary>hb-shape's feature strings: tag, +tag, -tag, tag=value, tag[start:end], tag[start:end]=value.</summary>
    private static List<(string Tag, int Value, int Start, int? End)> ParseFeatures(string spec)
    {
        var features = new List<(string, int, int, int?)>();
        foreach (var feature in spec.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var item = feature;
            var value = 1;
            if (item[0] == '-')
            {
                value = 0;
                item = item[1..];
            }
            else if (item[0] == '+')
            {
                item = item[1..];
            }
            var start = 0;
            int? end = null;
            var equals = item.IndexOf('=', StringComparison.Ordinal);
            if (equals >= 0)
            {
                value = Sources.Integer(item[(equals + 1)..]);
                item = item[..equals];
            }
            var bracket = item.IndexOf('[', StringComparison.Ordinal);
            if (bracket >= 0)
            {
                var bounds = item[(bracket + 1)..^1];
                item = item[..bracket];
                var colon = bounds.IndexOf(':', StringComparison.Ordinal);
                if (colon >= 0)
                {
                    start = colon == 0 ? 0 : Sources.Integer(bounds[..colon]);
                    end = colon == bounds.Length - 1 ? null : Sources.Integer(bounds[(colon + 1)..]);
                }
                else if (bounds.Length > 0)
                {
                    // tag[n] is the one character n.
                    start = Sources.Integer(bounds);
                    end = start + 1;
                }
            }
            features.Add((item, value, start, end));
        }
        return features;
    }

    /// <summary>A number as C's <c>%g</c> writes it (six significant digits, no trailing zeros), as the data always has.</summary>
    public static string FormatG(double value) =>
        value.ToString("G6", CultureInfo.InvariantCulture).Replace("E", "e", StringComparison.Ordinal);

    /// <summary>Case groups from a JSON file: a list of objects with the fields of <see cref="ShapingCase"/>, in lower case.</summary>
    private static List<ShapingCase> ReadCases(string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllBytes(path));
        var cases = new List<ShapingCase>();
        foreach (var item in json.RootElement.EnumerateArray())
        {
            string? Text(string name) => item.TryGetProperty(name, out var p) ? p.GetString() : null;
            bool Flag(string name) => item.TryGetProperty(name, out var p) && p.GetBoolean();
            cases.Add(new()
            {
                Font = Text("font") ?? throw new GeneratorException($"{path}: a group without a font"),
                Script = Text("script") ?? "Latn",
                Direction = Text("direction") ?? "ltr",
                Language = Text("language") is { Length: > 0 } language ? language : null,
                Bcp47 = Text("bcp47") is { Length: > 0 } bcp47 ? bcp47 : null,
                Features = Text("features") ?? "",
                Variations = item.TryGetProperty("variations", out var variations)
                    ? [.. variations.EnumerateObject().Select(v => (v.Name, v.Value.GetDouble())).OrderBy(v => v.Name, StringComparer.Ordinal)]
                    : [],
                Ptem = item.TryGetProperty("ptem", out var ptem) && ptem.ValueKind == JsonValueKind.Number ? ptem.GetDouble() : null,
                Bot = Flag("bot"),
                Eot = Flag("eot"),
                Before = Text("before") ?? "",
                After = Text("after") ?? "",
                Drop = item.TryGetProperty("drop", out var drop) ? [.. drop.EnumerateArray().Select(d => d.GetString()!)] : null,
                Texts = [.. item.GetProperty("texts").EnumerateArray().Select(t => t.GetString()!)],
            });
        }
        return cases;
    }

    /// <summary>hb-shape of <see cref="Sources.HarfBuzzVersion"/>, which shapes a group a text to a line.</summary>
    private sealed class HbShape
    {
        private readonly string _path;

        public HbShape(string path)
        {
            _path = path;
            Version = RunProcess(["--version"]).Split('\n')[0].Trim();
            if (Version != $"hb-shape (HarfBuzz) {Sources.HarfBuzzVersion}")
                throw new GeneratorException($"{path} is {Version}, not HarfBuzz {Sources.HarfBuzzVersion}, which Cis.Text's shaper is ported from");
        }

        /// <summary>The first line of <c>hb-shape --version</c>.</summary>
        public string Version { get; }

        /// <summary>The glyphs of each text of the group, as the reference writes them, shaped with the tables of <paramref name="drop"/> removed.</summary>
        public string[] Shape(ShapingCase c, string fontPath, IReadOnlyList<string> drop)
        {
            var texts = Path.GetTempFileName();
            var stripped = drop.Count > 0 ? Path.GetTempFileName() : null;
            try
            {
                File.WriteAllText(texts, string.Join("\n", c.Texts) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                if (stripped is not null) File.WriteAllBytes(stripped, Sfnt.WithoutTables(File.ReadAllBytes(fontPath), drop));
                var arguments = new List<string>(Options.Split(' '))
                {
                    "--script=" + c.Script,
                    "--direction=" + c.Direction,
                    "--language=" + (c.Bcp47 ?? "x-hbot" + (c.Language ?? "dflt").PadRight(4)),
                };
                if (c.Features.Length > 0) arguments.Add("--features=" + c.Features);
                if (c.Variations.Count > 0) arguments.Add("--variations=" + string.Join(",", c.Variations.Select(v => $"{v.Axis}={FormatG(v.Value)}")));
                if (c.Ptem is { } ptem && ptem != 0) arguments.Add("--font-ptem=" + FormatG(ptem));
                if (c.Bot) arguments.Add("--bot");
                if (c.Eot) arguments.Add("--eot");
                if (c.Before.Length > 0) arguments.Add("--text-before=" + c.Before);
                if (c.After.Length > 0) arguments.Add("--text-after=" + c.After);
                arguments.Add("--text-file=" + texts);
                arguments.Add(stripped ?? fontPath);
                var output = RunProcess(arguments).Split('\n');
                // hb-shape shapes a file line by line; an empty line comes out as [].
                var lines = output.Length > 0 && output[^1].Length == 0 ? output[..^1] : output;
                if (lines.Length != c.Texts.Count)
                    throw new GeneratorException($"hb-shape returned {lines.Length} lines for {c.Texts.Count} texts: {string.Join(" ", arguments)}");
                var glyphs = new string[lines.Length];
                for (var i = 0; i < lines.Length; i++) glyphs[i] = Glyphs(c.Texts[i], lines[i]);
                return glyphs;
            }
            finally
            {
                File.Delete(texts);
                if (stripped is not null) File.Delete(stripped);
            }
        }

        private static string Glyphs(string text, string line)
        {
            if (line.Trim().Length == 0) return "";
            var offsets = Utf16Offsets(text);
            using var json = JsonDocument.Parse(line);
            return string.Join(" ", json.RootElement.EnumerateArray().Select(g =>
                $"{g.GetProperty("g").GetInt32()},{offsets[g.GetProperty("cl").GetInt32()]},{g.GetProperty("ax").GetInt32()}," +
                $"{g.GetProperty("dx").GetInt32()},{g.GetProperty("dy").GetInt32()},{(g.TryGetProperty("fl", out var fl) ? fl.GetInt32() : 0)}"));
        }

        private string RunProcess(IEnumerable<string> arguments)
        {
            var start = new ProcessStartInfo(_path) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8 };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new GeneratorException($"{_path} didn't start");
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new GeneratorException($"{_path} exited with {process.ExitCode}: {error.Result.Trim()}");
            return output;
        }
    }
}
