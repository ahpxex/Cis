using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Cis.Pdf.Tests;

/// <summary>
/// A reader of the file structure PDF readers rely on, checking it as it goes: the header, the cross-reference table
/// (every object where it says), the trailer, each stream's length and compression, and that every reference names an
/// object that exists.
/// </summary>
internal sealed partial class PdfStructure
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
}
