using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Cis.Generators;

/// <summary>A generator stopped: its input isn't what it expects, or it was run wrong.</summary>
internal sealed class GeneratorException(string message, bool isUsage = false) : Exception(message)
{
    public bool IsUsage { get; } = isUsage;

    public static GeneratorException Usage() => new("wrong arguments", isUsage: true);
}

/// <summary>Reading the sources the generators take, and writing what they make.</summary>
internal static partial class Sources
{
    public const string UcdVersion = "18.0.0";

    public const string HarfBuzzVersion = "14.6.0";

    /// <summary>The repository: the directory above the tool's output that has the solution.</summary>
    public static string Repository { get; } = FindRepository();

    /// <summary>A path under the repository, given with forward slashes.</summary>
    public static string InRepository(string path) => Path.Combine(Repository, path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Checks that <paramref name="src"/> is the src directory of HarfBuzz <see cref="HarfBuzzVersion"/>.</summary>
    public static void CheckHarfBuzz(string src)
    {
        var path = Path.Combine(src, "hb-version.h");
        if (!File.Exists(path)) throw new GeneratorException($"{src} isn't HarfBuzz's src directory");
        var version = VersionString().Match(File.ReadAllText(path));
        if (!version.Success || version.Groups[1].Value != HarfBuzzVersion)
            throw new GeneratorException($"HarfBuzz {(version.Success ? version.Groups[1].Value : "of no version")}, not {HarfBuzzVersion}");
    }

    /// <summary>The text of a file of HarfBuzz's src directory.</summary>
    public static string HarfBuzzFile(string src, string name) => File.ReadAllText(Path.Combine(src, name));

    /// <summary>The lines of a UCD file.</summary>
    public static string[] UcdLines(string ucd, string name)
    {
        var path = Path.Combine(ucd, name.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path)) throw new GeneratorException($"{ucd} has no {name}");
        return File.ReadAllLines(path);
    }

    /// <summary>Checks that the first line of a UCD file names <see cref="UcdVersion"/>, as the UCD's files do.</summary>
    public static void CheckUcdHeader(string name, string header)
    {
        if (!header.Contains(UcdVersion, StringComparison.Ordinal))
            throw new GeneratorException($"{name} is not of Unicode {UcdVersion}: {header}");
    }

    /// <summary>Writes a generated file: UTF-8 without a byte order mark, with LF line ends.</summary>
    public static void Write(string path, string text)
    {
        if (text.Contains('\r', StringComparison.Ordinal)) throw new GeneratorException("generated text with a carriage return");
        File.WriteAllText(InRepository(path), text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>
    /// Writes test data that tools outside the repository make, unless the file already holds it, so data made again
    /// by the same tools leaves the file alone; says whether it wrote.
    /// </summary>
    public static bool WriteIfChanged(string path, ReadOnlySpan<byte> bytes)
    {
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return false;
        File.WriteAllBytes(path, bytes);
        return true;
    }

    /// <summary>
    /// Writes the bytes gzipped, unless the file already holds them gzipped (by any compressor: only what it
    /// decompresses to counts); says whether it wrote.
    /// </summary>
    public static bool WriteGzip(string path, ReadOnlySpan<byte> bytes)
    {
        if (File.Exists(path))
        {
            using var existing = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
            using var content = new MemoryStream();
            existing.CopyTo(content);
            if (content.GetBuffer().AsSpan(0, (int)content.Length).SequenceEqual(bytes)) return false;
        }
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        gzip.Write(bytes);
        return true;
    }

    /// <summary>A code point or a range of them, as the UCD writes them: <c>0041</c> or <c>0041..005A</c>.</summary>
    public static (int First, int Last) CodeRange(string text)
    {
        text = text.Trim();
        var dots = text.IndexOf("..", StringComparison.Ordinal);
        return dots < 0 ? (Hex(text), Hex(text)) : (Hex(text[..dots]), Hex(text[(dots + 2)..]));
    }

    public static int Hex(string text) => Convert.ToInt32(text.Trim(), 16);

    /// <summary>A decimal number, written without regard to the culture.</summary>
    public static int Integer(string text) => int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

    /// <summary>A line of a UCD data file without its comment and surrounding space; empty for none.</summary>
    public static string WithoutComment(string line)
    {
        var hash = line.IndexOf('#', StringComparison.Ordinal);
        return (hash < 0 ? line : line[..hash]).Trim();
    }

    /// <summary>The fields of a line separated by semicolons, each trimmed.</summary>
    public static string[] Fields(string line) => [.. line.Split(';').Select(f => f.Trim())];

    /// <summary>
    /// Values written out in rows: <paramref name="perRow"/> to a line, indented by eight spaces, each followed by a
    /// comma.
    /// </summary>
    public static string Rows<T>(IReadOnlyList<T> values, int perRow, Func<T, string> format)
    {
        var lines = new List<string>();
        for (var i = 0; i < values.Count; i += perRow)
            lines.Add("        " + string.Join(", ", values.Skip(i).Take(perRow).Select(format)) + ",");
        return string.Join("\n", lines);
    }

    private static string FindRepository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Cis.slnx"))) return directory.FullName;
        }
        throw new GeneratorException("the tool isn't in the Cis repository");
    }

    [GeneratedRegex("#define HB_VERSION_STRING \"([^\"]+)\"")]
    private static partial Regex VersionString();
}
