using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;

namespace Cis.Text.Tests;

/// <summary>
/// The Unicode conformance test files (compressed next to this file with gzip, or Brotli for the large ones, under the
/// Unicode License v3 in UNICODE-LICENSE), of the same Unicode version as the character tables: each file's header
/// must name it.
/// </summary>
internal static class UnicodeTestData
{
    public static string Directory { get; } = System.IO.Path.GetDirectoryName(SourcePath())!;

    /// <summary>The data lines of a test file (comments and blank lines dropped), with their line numbers.</summary>
    public static IEnumerable<(int Number, string Line)> Lines(string name)
    {
        var path = System.IO.Path.Combine(Directory, name + ".txt");
        using var reader = new StreamReader(File.Exists(path + ".br")
            ? new BrotliStream(File.OpenRead(path + ".br"), CompressionMode.Decompress)
            : new GZipStream(File.OpenRead(path + ".gz"), CompressionMode.Decompress));
        var header = reader.ReadLine();
        if (header != $"# {name}-{CharacterData.UnicodeVersion}.txt")
            throw new InvalidOperationException($"{name} is \"{header}\", not for Unicode {CharacterData.UnicodeVersion}.");
        var number = 1;
        while (reader.ReadLine() is { } line)
        {
            number++;
            var data = line.Split('#')[0].Trim();
            if (data.Length > 0) yield return (number, data);
        }
    }

    /// <summary>
    /// Parses a break test line ("÷ 0020 × 0308 ÷"): the text, and the UTF-16 offsets of every boundary in it
    /// (including the end, never the start).
    /// </summary>
    public static (string Text, List<int> Boundaries) ParseBreaks(string line)
    {
        var text = new StringBuilder();
        var boundaries = new List<int>();
        foreach (var token in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token == "÷")
            {
                if (text.Length > 0) boundaries.Add(text.Length);
            }
            else if (token != "×")
            {
                text.Append(char.ConvertFromUtf32(int.Parse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
            }
        }
        return (text.ToString(), boundaries);
    }

    private static string SourcePath([CallerFilePath] string path = "") => path;
}
