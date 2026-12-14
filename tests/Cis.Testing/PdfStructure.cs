using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Cis.Testing;

/// <summary>
/// A reader of the file structure PDF readers rely on, checking it as it goes: the header, the cross-reference table
/// (every object where it says), the trailer, each stream's length and compression, and that every reference names an
/// object that exists. It reads the PDFs <c>Cis.Pdf</c> writes, as they are written (objects in a table, not in
/// streams), and their pages' text (<see cref="PageTexts"/>), as a reader that copies it does.
/// </summary>
public sealed partial class PdfStructure
{
    private readonly byte[] _file;

    private PdfStructure(byte[] file) => _file = file;

    /// <summary>Each object's text, its stream data (decompressed) apart.</summary>
    public Dictionary<int, string> Objects { get; } = [];

    /// <summary>Each stream's data, decompressed.</summary>
    public Dictionary<int, byte[]> Streams { get; } = [];

    public string Trailer { get; private set; } = "";

    /// <summary>Reads <paramref name="pdf"/>; throws <see cref="InvalidDataException"/> at the first thing wrong.</summary>
    public static PdfStructure Read(byte[] pdf)
    {
        var structure = new PdfStructure(pdf);
        structure.Check();
        return structure;
    }

    /// <summary>The object a reference in <paramref name="key"/> of object <paramref name="obj"/> names.</summary>
    public int Ref(int obj, string key)
    {
        var match = Regex.Match(Objects[obj], "/" + Regex.Escape(key) + @" (\d+) 0 R");
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : throw new InvalidDataException($"Object {obj} has no reference /{key}.");
    }

    public int TrailerRef(string key) =>
        int.Parse(Regex.Match(Trailer, "/" + key + @" (\d+) 0 R").Groups[1].Value, CultureInfo.InvariantCulture);

    /// <summary>Objects whose dictionary has <paramref name="entry"/> (such as <c>/Type /Page</c>).</summary>
    public IEnumerable<int> With(string entry) => Objects.Where(o => o.Value.Contains(entry, StringComparison.Ordinal)).Select(o => o.Key).Order();

    /// <summary>The page objects, in the document's order (the page tree's kids, which <c>Cis.Pdf</c> keeps flat).</summary>
    public IReadOnlyList<int> Pages()
    {
        var pages = Ref(TrailerRef("Root"), "Pages");
        var kids = KidsPattern().Match(Objects[pages]);
        if (!kids.Success) throw new InvalidDataException("The page tree has no kids.");
        return [.. ReferencePattern().Matches(kids.Groups[1].Value).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))];
    }

    /// <summary>
    /// The text of each page, in content order: what each glyph shown reads as through its font's ToUnicode map, in the
    /// pages' content and the forms they draw, a line for each piece of text shown (<c>BT</c> to <c>ET</c>).
    /// </summary>
    public IReadOnlyList<string> PageTexts()
    {
        var texts = new List<string>();
        foreach (var page in Pages())
        {
            var text = new StringBuilder();
            ReadText(Ref(page, "Contents"), Ref(page, "Resources"), text, depth: 0);
            texts.Add(text.ToString().TrimEnd('\n'));
        }
        return texts;
    }

    /// <summary>Reads the text content stream <paramref name="stream"/> shows into <paramref name="text"/>.</summary>
    private void ReadText(int stream, int resources, StringBuilder text, int depth)
    {
        if (depth > 16) throw new InvalidDataException("Forms draw forms more than 16 deep.");
        var content = Encoding.Latin1.GetString(Streams[stream]);
        (Dictionary<string, string> Map, int Bytes)? font = null;
        string? lastName = null;
        foreach (Match token in ContentTokenPattern().Matches(content))
        {
            var value = token.Value;
            if (value[0] == '/')
            {
                lastName = value[1..];
                continue;
            }
            if (value == "Tf" && lastName is not null)
            {
                font = ToUnicode(Named(resources, "Font", lastName));
            }
            else if (value == "ET")
            {
                text.Append('\n');
            }
            else if (value == "Do" && lastName is not null)
            {
                var form = Named(resources, "XObject", lastName);
                if (Objects[form].Contains("/Subtype /Form", StringComparison.Ordinal)) ReadText(form, Ref(form, "Resources"), text, depth + 1);
            }
            else if (value[0] == '<' && font is { } shown)
            {
                var hex = value[1..^1];
                var width = shown.Bytes * 2;
                for (var i = 0; i + width <= hex.Length; i += width)
                {
                    if (shown.Map.TryGetValue(hex.Substring(i, width), out var mapped)) text.Append(mapped);
                }
            }
            if (value[0] != '/' && value != "Tf" && value != "Do" && !char.IsAsciiDigit(value[0]) && value[0] is not ('-' or '.')) lastName = null;
        }
    }

    /// <summary>The object named <paramref name="name"/> in the <paramref name="category"/> of resources <paramref name="resources"/>.</summary>
    private int Named(int resources, string category, string name)
    {
        var dictionary = Regex.Match(Objects[resources], "/" + category + @" <<(.*?)>>", RegexOptions.Singleline);
        var entry = Regex.Match(dictionary.Groups[1].Value, "/" + Regex.Escape(name) + @" (\d+) 0 R");
        return entry.Success ? int.Parse(entry.Groups[1].Value, CultureInfo.InvariantCulture) : throw new InvalidDataException($"The resources have no {category} /{name}.");
    }

    /// <summary>A font's ToUnicode map: each code, in hexadecimal, and its text; and how many bytes a code takes.</summary>
    private (Dictionary<string, string> Map, int Bytes) ToUnicode(int font)
    {
        var cmap = Encoding.Latin1.GetString(Streams[Ref(font, "ToUnicode")]);
        var space = CodeSpacePattern().Match(cmap);
        if (!space.Success) throw new InvalidDataException($"Font {font}'s ToUnicode map has no code space.");
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match entry in BfCharPattern().Matches(string.Concat(BfCharSectionPattern().Matches(cmap).Select(m => m.Groups[1].Value))))
        {
            var units = entry.Groups[2].Value;
            var chars = new char[units.Length / 4];
            for (var i = 0; i < chars.Length; i++) chars[i] = (char)int.Parse(units.AsSpan(i * 4, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            map[entry.Groups[1].Value] = new string(chars);
        }
        return (map, space.Groups[1].Value.Length / 2);
    }

    private void Check()
    {
        var text = Encoding.Latin1.GetString(_file);
        if (!text.StartsWith("%PDF-1.7\n", StringComparison.Ordinal)) throw new InvalidDataException("No PDF 1.7 header.");
        // A comment of bytes above 127 right after, so transfers treat the file as binary.
        if (_file[9] != '%' || _file[10] < 128 || _file[11] < 128 || _file[12] < 128 || _file[13] < 128) throw new InvalidDataException("No binary comment.");
        if (!text.EndsWith("%%EOF\n", StringComparison.Ordinal)) throw new InvalidDataException("No %%EOF at the end.");
        var startxref = text.LastIndexOf("startxref\n", StringComparison.Ordinal);
        var xref = int.Parse(text[(startxref + 10)..text.IndexOf('\n', startxref + 10)], CultureInfo.InvariantCulture);
        if (!text.AsSpan(xref).StartsWith("xref\n0 ")) throw new InvalidDataException($"startxref {xref} isn't at the cross-reference table.");
        var header = text.IndexOf('\n', xref + 5);
        var count = int.Parse(text[(xref + 7)..header], CultureInfo.InvariantCulture);
        var entries = header + 1;
        if (text.Substring(entries, 20) != "0000000000 65535 f\r\n") throw new InvalidDataException("Entry 0 isn't the head of the free list.");
        var offsets = new int[count];
        for (var i = 1; i < count; i++)
        {
            var entry = text.Substring(entries + (20 * i), 20);
            if (!EntryPattern().IsMatch(entry)) throw new InvalidDataException($"Entry {i} is malformed: '{entry}'.");
            offsets[i] = int.Parse(entry[..10], CultureInfo.InvariantCulture);
            var label = $"{i} 0 obj\n";
            if (!text.AsSpan(offsets[i]).StartsWith(label)) throw new InvalidDataException($"Object {i} isn't at offset {offsets[i]}.");
        }
        var trailerStart = entries + (20 * count);
        if (!text.AsSpan(trailerStart).StartsWith("trailer\n")) throw new InvalidDataException("No trailer after the table.");
        Trailer = text[trailerStart..startxref];
        if (!Trailer.Contains($"/Size {count} ", StringComparison.Ordinal)) throw new InvalidDataException($"The trailer's /Size isn't {count}.");
        if (!IdPattern().IsMatch(Trailer)) throw new InvalidDataException("The trailer has no file identifier.");

        for (var i = 1; i < count; i++)
        {
            var start = offsets[i] + $"{i} 0 obj\n".Length;
            var end = text.IndexOf("endobj\n", start, StringComparison.Ordinal);
            var body = text[start..end];
            var stream = body.IndexOf(">>\nstream\n", StringComparison.Ordinal);
            if (stream >= 0)
            {
                var dictionary = body[..(stream + 2)];
                var length = int.Parse(LengthPattern().Match(dictionary).Groups[1].Value, CultureInfo.InvariantCulture);
                var dataStart = start + stream + ">>\nstream\n".Length;
                if (!text.AsSpan(dataStart + length).StartsWith("\nendstream\nendobj\n")) throw new InvalidDataException($"Object {i}'s /Length {length} doesn't end at endstream.");
                var data = _file.AsSpan(dataStart, length).ToArray();
                if (dictionary.Contains("/Filter /FlateDecode", StringComparison.Ordinal))
                {
                    using var inflated = new MemoryStream();
                    using (var zlib = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress)) zlib.CopyTo(inflated);
                    data = inflated.ToArray();
                }
                Streams[i] = data;
                body = dictionary;
            }
            Objects[i] = body;
            foreach (Match reference in ReferencePattern().Matches(body))
            {
                var target = int.Parse(reference.Groups[1].Value, CultureInfo.InvariantCulture);
                if (target < 1 || target >= count) throw new InvalidDataException($"Object {i} refers to object {target}, which doesn't exist.");
            }
        }
    }

    [GeneratedRegex(@"^\d{10} 00000 n\r\n$")]
    private static partial Regex EntryPattern();

    [GeneratedRegex(@"/ID \[<[0-9A-F]{32}> <[0-9A-F]{32}>\]")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"/Length (\d+)")]
    private static partial Regex LengthPattern();

    [GeneratedRegex(@"(\d+) 0 R\b")]
    private static partial Regex ReferencePattern();

    [GeneratedRegex(@"/Kids \[([^\]]*)\]")]
    private static partial Regex KidsPattern();

    // A content stream's names, hexadecimal strings, numbers and operators; brackets and the rest between them skipped.
    [GeneratedRegex(@"/[^\s/\[\]<>()]+|<[0-9A-Fa-f\s]*>|[-+.\d]+|[A-Za-z'""*]+")]
    private static partial Regex ContentTokenPattern();

    [GeneratedRegex(@"begincodespacerange\s*<([0-9A-Fa-f]+)>")]
    private static partial Regex CodeSpacePattern();

    [GeneratedRegex(@"beginbfchar(.*?)endbfchar", RegexOptions.Singleline)]
    private static partial Regex BfCharSectionPattern();

    [GeneratedRegex(@"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>")]
    private static partial Regex BfCharPattern();
}
