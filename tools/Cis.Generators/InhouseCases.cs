using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Cis.Generators;

/// <summary>
/// Turns HarfBuzz's in-house shaping tests into case groups for make_shaping_reference.py's local mode. Takes an
/// unpacked HarfBuzz source of the version hb-shape is, an unpacked UCD.zip of the version Cis.Text's character data
/// is, and the JSON file to write:
/// <code>
/// dotnet run -c Release --project tools/Cis.Generators -- inhouse-cases /path/to/harfbuzz /path/to/ucd cases.json
/// python3 -I tests/Cis.Text.Tests/Shaping/make_shaping_reference.py cases.json inhouse.txt.gz
/// CIS_SHAPING_REFERENCE=$PWD/inhouse.txt.gz dotnet test tests/Cis.Text.Tests -- --filter-method '*local_fonts'
/// </code>
/// </summary>
/// <remarks>
/// The tests' fonts are HarfBuzz's to distribute, not ours, so the data is made and checked locally like the system's
/// fonts. The expected glyphs come from hb-shape run the way make_shaping_reference.py runs it, not from the tests' own
/// expectations: those name glyphs and leave out what the test doesn't check, while the reference has every glyph's id,
/// cluster, advance, offsets and unsafe-to-break flag.
/// <para>
/// Settings a test doesn't give are guessed as <c>hb_buffer_guess_segment_properties</c> does: the script of the first
/// character whose script isn't Common, Inherited or Unknown (the Script property, not Script_Extensions), and the
/// direction the script is written in horizontally (left to right where HarfBuzz has none). Tests whose options shape
/// with something Cis doesn't have (other shapers, cluster levels, synthetic bold and slant, faces of collections past
/// the first, vertical text, and the Zawgyi encoding, which HarfBuzz shapes as a script of its own, Qaag, that Cis's
/// scripts, taken from the text, never are) are left out, and so are texts hb-shape can't take from a text file (line
/// and paragraph separators), and tests of fonts without a table Cis requires (see <c>MissingTable</c>). Tests of
/// system fonts are left out, as run-tests.py skips them, when the font isn't installed or is another version than
/// the SHA-1 after the path's @ names (most of macos.tests is for fonts of older macOS releases). The summary says how
/// many were left out and why.
/// </para>
/// </remarks>
internal static class InhouseCases
{
    /// <summary>
    /// <c>hb_script_get_horizontal_direction</c> in hb-common.cc: the scripts written right to left. Old Hungarian, Old
    /// Italic, Runic and Tifinagh have no direction there, which <c>hb_buffer_guess_segment_properties</c> takes as left
    /// to right.
    /// </summary>
    private static readonly HashSet<string> s_rightToLeft =
    [
        "Arab", "Hebr", "Syrc", "Thaa", "Cprt", "Khar", "Phnx", "Nkoo", "Lydi", "Avst", "Armi", "Phli", "Prti", "Sarb",
        "Orkh", "Samr", "Mand", "Merc", "Mero", "Mani", "Mend", "Nbat", "Narb", "Palm", "Phlp", "Hatr", "Adlm", "Rohg",
        "Sogo", "Sogd", "Elym", "Chrs", "Yezi", "Ougr", "Gara", "Sidt",
    ];

    /// <summary>hb-shape's options that take a value, which may follow as the next word instead of after "=".</summary>
    private static readonly HashSet<string> s_withValue =
    [
        "--features", "--variations", "--font-ptem", "--direction", "--script", "--language", "--unicodes-before",
        "--unicodes-after", "--cluster-level", "--face-index", "--font-size", "--font-slant", "--font-bold", "--shaper",
        "--shapers", "--font-funcs", "--not-found-variation-selector-glyph",
    ];

    /// <summary>Options that only change what hb-shape prints, or that make_shaping_reference.py always sets.</summary>
    private static readonly HashSet<string> s_outputOnly =
    [
        "--font-funcs", "--no-glyph-names", "--no-positions", "--no-clusters", "--ned", "--show-flags", "--show-extents",
        "--unsafe-to-concat",
    ];

    /// <summary>Options that shape with something Cis doesn't have, or that make_shaping_reference.py can't pass on.</summary>
    private static readonly HashSet<string> s_unsupported =
    [
        "--cluster-level", "--face-index", "--font-slant", "--font-bold", "--font-size", "--remove-default-ignorables",
        "--not-found-variation-selector-glyph",
    ];

    /// <summary>The options a case takes over from a test, beside those that only change the output.</summary>
    private static readonly HashSet<string> s_known =
    [
        "--shaper", "--shapers", "--script", "--direction", "--language", "--features", "--variations", "--font-ptem",
        "--bot", "--eot", "--unicodes-before", "--unicodes-after",
    ];

    /// <summary>Characters hb-shape's --text-file takes as the end of a line.</summary>
    private static readonly HashSet<int> s_lineBreaks = [0x0A, 0x0B, 0x0C, 0x0D, 0x1C, 0x1D, 0x1E, 0x85, 0x2028, 0x2029];

    /// <summary>A group of texts shaped alike: what make_shaping_reference.py reads.</summary>
    private sealed record Case(string Font, string Script, string Direction, string? Language, string? Features,
        List<(string Axis, double Value)>? Variations, double? PointSize, bool Bot, bool Eot, string? Before, string? After)
    {
        public List<string> Texts { get; } = [];

        /// <summary>Everything but the texts, as one string: cases with the same key are one group.</summary>
        public string Key => string.Join("\u0001", Font, Script, Direction, Language, Features,
            Variations is null ? null : string.Join(",", Variations.OrderBy(v => v.Axis, StringComparer.Ordinal).Select(v => string.Create(CultureInfo.InvariantCulture, $"{v.Axis}={v.Value:R}"))),
            PointSize?.ToString("R", CultureInfo.InvariantCulture), Bot, Eot, Before, After);
    }

    public static string Run(string[] args)
    {
        if (args.Length != 3) throw GeneratorException.Usage();
        var (harfbuzz, ucd, output) = (args[0], args[1], args[2]);
        Sources.CheckHarfBuzz(Path.Combine(harfbuzz, "src"));
        var scriptOf = Scripts(ucd);
        var testsDirectory = Path.Combine(harfbuzz, "test", "shape", "data", "in-house", "tests");
        var groups = new Dictionary<string, Case>();
        var order = new List<Case>();
        var leftOut = new SortedDictionary<string, int>(StringComparer.Ordinal);
        void LeaveOut(string reason) => leftOut[reason] = leftOut.GetValueOrDefault(reason) + 1;

        foreach (var path in Directory.GetFiles(testsDirectory, "*.tests").Order(StringComparer.Ordinal))
        {
            foreach (var rawLine in File.ReadAllLines(path))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] is '#' or '@') continue;
                var parts = line.Split(';');
                var (font, missing) = FontOf(testsDirectory, parts[0]);
                if (font is null)
                {
                    LeaveOut(missing!);
                    continue;
                }
                if (MissingTable(font) is { } table)
                {
                    LeaveOut($"font without {table}, which Cis rejects");
                    continue;
                }
                var values = OptionsOf(parts[1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                var unsupported = values.FirstOrDefault(p => s_unsupported.Contains(p.Key) || (p.Key is "--shaper" or "--shapers" && p.Value != "ot")).Key;
                if (unsupported is not null)
                {
                    LeaveOut(unsupported);
                    continue;
                }
                if (parts[2].Length == 0)
                {
                    LeaveOut("no text");
                    continue;
                }
                var text = Unicodes(parts[2]);
                if (text.Any(s_lineBreaks.Contains))
                {
                    LeaveOut("line break in the text");
                    continue;
                }

                // hb_script_from_string reads the first four letters as an ISO 15924 code ("hebrew" is Hebr).
                string script;
                if (Value(values, "--script") is { Length: > 0 } given)
                {
                    script = char.ToUpperInvariant(given[0]) + given[1..Math.Min(4, given.Length)].ToLowerInvariant();
                }
                else
                {
                    script = text.Select(c => scriptOf.GetValueOrDefault(c, "Zzzz")).FirstOrDefault(s => s is not ("Zyyy" or "Zinh" or "Zzzz")) ?? "Zyyy";
                }
                if (script == "Qaag")
                {
                    LeaveOut("Zawgyi, not a Unicode script");
                    continue;
                }
                var direction = Value(values, "--direction") ?? (s_rightToLeft.Contains(script) ? "rtl" : "ltr");
                direction = direction.Length == 0 ? "" : char.ToLowerInvariant(direction[0]) switch { 'l' => "ltr", 'r' => "rtl", _ => "" };
                if (direction.Length == 0)
                {
                    LeaveOut("vertical text");
                    continue;
                }

                foreach (var (key, _) in values)
                {
                    if (!s_outputOnly.Contains(key) && !s_known.Contains(key)) throw new GeneratorException($"{Path.GetFileName(path)}: unknown option {key}");
                }
                var @case = new Case(font, script, direction, Value(values, "--language"), Value(values, "--features"),
                    Value(values, "--variations") is { } variations
                        ? [.. variations.Split(',').Select(p => p.Split('=')).Select(p => (p[0], double.Parse(p[1], CultureInfo.InvariantCulture)))]
                        : null,
                    Value(values, "--font-ptem") is { } ptem ? double.Parse(ptem, CultureInfo.InvariantCulture) : null,
                    values.Exists(p => p.Key == "--bot"), values.Exists(p => p.Key == "--eot"),
                    Value(values, "--unicodes-before") is { } before ? ToText(Unicodes(before)) : null,
                    Value(values, "--unicodes-after") is { } after ? ToText(Unicodes(after)) : null);
                if (!groups.TryGetValue(@case.Key, out var group))
                {
                    groups[@case.Key] = group = @case;
                    order.Add(group);
                }
                group.Texts.Add(ToText(text));
            }
        }

        Write(output, order);
        var left = leftOut.Count == 0 ? "none" : string.Join(", ", leftOut.Select(p => $"{p.Value} ({p.Key})"));
        return $"{order.Count} groups, {order.Sum(c => c.Texts.Count)} texts; left out: {left}";
    }

    /// <summary>The four-letter code of each code point's Script property value, for those Scripts.txt lists.</summary>
    private static Dictionary<int, string> Scripts(string ucd)
    {
        var codes = new Dictionary<string, string>();
        foreach (var line in Sources.UcdLines(ucd, "PropertyValueAliases.txt"))
        {
            var parts = Sources.Fields(line.Split('#')[0]);
            if (parts[0] == "sc") codes[parts[2]] = parts[1];
        }
        var table = new Dictionary<int, string>();
        foreach (var line in Sources.UcdLines(ucd, "Scripts.txt"))
        {
            var text = Sources.WithoutComment(line);
            if (text.Length == 0) continue;
            var parts = Sources.Fields(text);
            var (first, last) = Sources.CodeRange(parts[0]);
            for (var c = first; c <= last; c++) table[c] = codes[parts[1]];
        }
        return table;
    }

    /// <summary>The options of a test in order, split on white space as HarfBuzz's run-tests.py splits them; a later value wins.</summary>
    private static List<KeyValuePair<string, string>> OptionsOf(string[] words)
    {
        var values = new List<KeyValuePair<string, string>>();
        for (var i = 0; i < words.Length; i++)
        {
            var equals = words[i].IndexOf('=', StringComparison.Ordinal);
            var key = equals < 0 ? words[i] : words[i][..equals];
            var value = equals < 0 ? "" : words[i][(equals + 1)..];
            if (equals < 0 && s_withValue.Contains(key))
            {
                if (++i == words.Length) throw new GeneratorException($"{key} without its value");
                value = words[i];
            }
            var at = values.FindIndex(p => p.Key == key);
            if (at < 0) values.Add(new(key, value));
            else values[at] = new(key, value);
        }
        return values;
    }

    private static string? Value(List<KeyValuePair<string, string>> values, string key)
    {
        var at = values.FindIndex(p => p.Key == key);
        return at < 0 ? null : values[at].Value;
    }

    /// <summary>
    /// The test's font file, or null with the reason it is left out. As in run-tests.py, an absolute path is a system
    /// font, which may name the SHA-1 of the version the test expects after an @.
    /// </summary>
    [SuppressMessage("Security", "CA5350", Justification = "The SHA-1 names a version of a font file, as HarfBuzz's tests name it; it secures nothing.")]
    private static (string? Path, string? Missing) FontOf(string testsDirectory, string font)
    {
        if (!font.StartsWith('/'))
        {
            var path = Path.GetFullPath(Path.Combine(testsDirectory, font));
            return File.Exists(path) ? (path, null) : (null, "font missing");
        }
        var at = font.IndexOf('@', StringComparison.Ordinal);
        var system = at < 0 ? font : font[..at];
        if (!File.Exists(system)) return (null, "system font missing");
        if (at >= 0 && Convert.ToHexStringLower(SHA1.HashData(File.ReadAllBytes(system))) != font[(at + 1)..])
            return (null, "other version of a system font");
        return (system, null);
    }

    /// <summary>The tables Cis.Text's <c>FontFace</c> requires of every face (loca too when the face has glyf).</summary>
    private static readonly string[] s_requiredTables = ["head", "maxp", "hhea", "hmtx", "cmap"];

    /// <summary>
    /// The first table the font's first face lacks of those Cis requires, which the OpenType specification requires
    /// too, or null. HarfBuzz shapes such a face anyway, making up what is missing (half an em for each advance without
    /// hmtx); Cis rejects it, so that every face it loads can also be measured and drawn.
    /// </summary>
    private static string? MissingTable(string path)
    {
        var data = File.ReadAllBytes(path);
        static uint U32(byte[] d, int at) => (uint)((d[at] << 24) | (d[at + 1] << 16) | (d[at + 2] << 8) | d[at + 3]);
        static int U16(byte[] d, int at) => (d[at] << 8) | d[at + 1];
        var offset = U32(data, 0) == 0x74746366 ? (int)U32(data, 12) : 0; // 'ttcf': the first face's directory
        var tags = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < U16(data, offset + 4); i++) tags.Add(Encoding.ASCII.GetString(data, offset + 12 + (16 * i), 4));
        return s_requiredTables.FirstOrDefault(t => !tags.Contains(t)) ?? (tags.Contains("glyf") && !tags.Contains("loca") ? "loca" : null);
    }

    /// <summary>The code points of a comma-separated list such as <c>U+0915,U+094D</c>.</summary>
    private static int[] Unicodes(string spec) =>
        [.. spec.Split(',').Select(u => u.Trim()).Select(u => Sources.Hex(u.StartsWith("U+", StringComparison.OrdinalIgnoreCase) ? u[2..] : u))];

    private static string ToText(int[] codePoints)
    {
        var text = new StringBuilder();
        foreach (var c in codePoints)
        {
            if (!Rune.IsValid(c)) throw new GeneratorException($"U+{c:X4} isn't a character a text file can hold");
            text.Append(new Rune(c).ToString());
        }
        return text.ToString();
    }

    private static void Write(string path, List<Case> cases)
    {
        using var stream = File.Create(path);
        using var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        json.WriteStartArray();
        foreach (var c in cases)
        {
            json.WriteStartObject();
            json.WriteString("font", c.Font);
            json.WriteString("script", c.Script);
            json.WriteString("direction", c.Direction);
            if (c.Language is not null) json.WriteString("bcp47", c.Language);
            if (c.Features is not null) json.WriteString("features", c.Features);
            if (c.Variations is not null)
            {
                json.WriteStartObject("variations");
                foreach (var (axis, value) in c.Variations) json.WriteNumber(axis, value);
                json.WriteEndObject();
            }
            if (c.PointSize is { } ptem) json.WriteNumber("ptem", ptem);
            if (c.Bot) json.WriteBoolean("bot", true);
            if (c.Eot) json.WriteBoolean("eot", true);
            if (c.Before is not null) json.WriteString("before", c.Before);
            if (c.After is not null) json.WriteString("after", c.After);
            json.WriteStartArray("texts");
            foreach (var text in c.Texts) json.WriteStringValue(text);
            json.WriteEndArray();
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }
}
