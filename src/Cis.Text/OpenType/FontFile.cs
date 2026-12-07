namespace Cis.Text;

/// <summary>
/// A font file: a single OpenType or TrueType font, or a collection (<c>.ttc</c>/<c>.otc</c>) of faces sharing tables.
/// </summary>
/// <remarks>The data is kept in memory and only read, so a file and its faces are safe to use from any thread.</remarks>
public sealed class FontFile
{
    private const uint CollectionTag = 0x74746366; // 'ttcf'

    /// <summary>The most faces a collection may declare: far beyond real collections, low enough to bound the work.</summary>
    private const uint MaxFaces = 4096;

    private FontFile(FontFace[] faces) => Faces = faces;

    public IReadOnlyList<FontFace> Faces { get; }

    /// <summary>Reads a font file.</summary>
    /// <exception cref="InvalidFontException">The data is not a font this library reads.</exception>
    public static FontFile Load(ReadOnlyMemory<byte> data)
    {
        var bytes = new FontBytes(data);
        if (bytes.Length < 12) InvalidFontException.Throw("The data is too short to be a font.");
        if (bytes.U32(0) != CollectionTag) return new FontFile([FontFace.Parse(bytes, 0, 0)]);

        var count = bytes.U32(8);
        if (count == 0 || count > MaxFaces) InvalidFontException.Throw($"The collection declares {count} faces.");
        bytes.CheckArray(12, count, 4, "collection's face list");
        var faces = new FontFace[count];
        for (var i = 0; i < faces.Length; i++) faces[i] = FontFace.Parse(bytes, bytes.U32(12 + (4L * i)), i);
        return new FontFile(faces);
    }

    /// <summary>Reads the font file at <paramref name="path"/>.</summary>
    /// <exception cref="InvalidFontException">The file is not a font this library reads.</exception>
    public static FontFile Load(string path) => Load(File.ReadAllBytes(path));
}
