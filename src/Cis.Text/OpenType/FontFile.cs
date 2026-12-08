namespace Cis.Text;

/// <summary>
/// A font file: a single OpenType or TrueType font, or a collection (<c>.ttc</c>/<c>.otc</c>) of faces sharing tables.
/// </summary>
/// <remarks>The data is kept in memory (or mapped) and only read, so a file and its faces are safe to use from any thread.</remarks>
public sealed class FontFile
{
    private const uint CollectionTag = 0x74746366; // 'ttcf'

    /// <summary>The most faces a collection may declare: far beyond real collections, low enough to bound the work.</summary>
    private const uint MaxFaces = 4096;

    private FontFile(FontFace[] faces) => Faces = faces;

    public IReadOnlyList<FontFace> Faces { get; }

    /// <summary>Reads a font file, parsing every face.</summary>
    /// <exception cref="InvalidFontException">The data is not a font this library reads, or one of its faces is malformed.</exception>
    public static FontFile Load(ReadOnlyMemory<byte> data)
    {
        var file = new MemoryFontData(data);
        var offsets = FaceOffsets(file);
        var faces = new FontFace[offsets.Length];
        for (var i = 0; i < faces.Length; i++) faces[i] = FontFace.Parse(file, offsets[i], i);
        return new FontFile(faces);
    }

    /// <summary>Reads the font file at <paramref name="path"/>, parsing every face.</summary>
    /// <param name="mapped">Map the file instead of reading it: see <see cref="LoadFace(string, string, string?, bool)"/>.</param>
    /// <exception cref="InvalidFontException">The file is not a font this library reads, or one of its faces is malformed.</exception>
    public static FontFile Load(string path, bool mapped = false) => Load(Read(path, mapped));

    /// <summary>
    /// Reads the one face of a font file that <paramref name="postScriptName"/> names, as platforms list installed
    /// fonts, without parsing the file's other faces: in a collection, a malformed face does not keep the others from
    /// loading, and a large collection costs only the face that is used.
    /// </summary>
    /// <remarks>
    /// The face is, in order: the first whose PostScript name is <paramref name="postScriptName"/>; the first with a
    /// named instance of that PostScript name (whose axis values are in <see cref="FontFace.NamedInstances"/>); the
    /// file's only face; the first face of the family <paramref name="familyName"/>, by its typographic or legacy
    /// family name compared without case. The last two cover the names platforms make up for instances a font leaves
    /// unnamed.
    /// </remarks>
    /// <exception cref="InvalidFontException">No face matches, or the one that does is malformed.</exception>
    public static FontFace LoadFace(ReadOnlyMemory<byte> data, string postScriptName, string? familyName = null) =>
        LoadFace(new MemoryFontData(data), postScriptName, familyName);

    internal static FontFace LoadFace(FontData file, string postScriptName, string? familyName) =>
        LoadFace(file, FindFace(file, postScriptName, familyName));

    /// <summary>Parses the face at <paramref name="index"/> in the file, reading only its own tables.</summary>
    /// <exception cref="InvalidFontException">There is no such face, or it is malformed.</exception>
    internal static FontFace LoadFace(FontData file, int index)
    {
        var offsets = FaceOffsets(file);
        if ((uint)index >= (uint)offsets.Length) InvalidFontException.Throw($"The font has no face {index}.");
        return FontFace.Parse(file, offsets[index], index);
    }

    /// <summary>
    /// The index of the face <see cref="LoadFace(ReadOnlyMemory{byte}, string, string?)"/> loads for these names,
    /// found by reading only the faces' directories, names and instances, so that faces already loaded needn't be
    /// parsed again, and the tables of faces never loaded needn't be read.
    /// </summary>
    /// <exception cref="InvalidFontException">No face matches.</exception>
    internal static int FindFace(FontData file, string postScriptName, string? familyName)
    {
        ArgumentNullException.ThrowIfNull(postScriptName);
        var offsets = FaceOffsets(file);
        if (offsets.Length == 1) return 0;

        int? byName = null, byInstance = null, byFamily = null;
        Span<string?> names = new string?[3];
        for (var i = 0; i < offsets.Length && byName is null; i++)
        {
            try
            {
                var tables = FontFace.ReadTableDirectory(file, offsets[i]);
                var nameTable = new NameTable(Table(file, tables, "name"));
                nameTable.Get([NameTable.PostScriptName, NameTable.TypographicFamily, NameTable.Family], names);
                if (names[0] == postScriptName)
                {
                    byName = i;
                    continue;
                }
                if (byInstance is null && tables.ContainsKey(Tags.Make("fvar"))
                    && Array.Exists(VariationAxes.ReadInstances(Table(file, tables, "fvar"), nameTable), instance => instance.PostScriptName == postScriptName))
                {
                    byInstance = i;
                }
                if (byFamily is null && familyName is not null
                    && (string.Equals(names[1], familyName, StringComparison.OrdinalIgnoreCase) || string.Equals(names[2], familyName, StringComparison.OrdinalIgnoreCase)))
                {
                    byFamily = i;
                }
            }
            catch (InvalidFontException)
            {
                // A face whose directory or names cannot be read matches nothing; the others still can.
            }
        }
        // Parsed by the caller, so the chosen face's own errors are reported rather than taken for a mismatch.
        var index = byName ?? byInstance ?? byFamily;
        if (index is null) InvalidFontException.Throw($"The font has no face named {postScriptName}.");
        return index.Value;
    }

    /// <summary>A table of a face's directory read from the file, or empty bytes when the face has none.</summary>
    private static FontBytes Table(FontData file, Dictionary<uint, (long Start, long Length)> tables, string tag) =>
        tables.TryGetValue(Tags.Make(tag), out var range) ? file.Read(range.Start, range.Length) : default;

    /// <summary>
    /// Reads the face of the font file at <paramref name="path"/> that <paramref name="postScriptName"/> names. Unless
    /// mapped, only what finding and loading the face needs is read from the file: its tables, and the other faces'
    /// directories, names and instances.
    /// </summary>
    /// <inheritdoc cref="LoadFace(ReadOnlyMemory{byte}, string, string?)" path="/remarks"/>
    /// <param name="path">The font file.</param>
    /// <param name="postScriptName">The PostScript name of the face, or of a named instance of it.</param>
    /// <param name="familyName">The face's family, for faces the name does not find.</param>
    /// <param name="mapped">
    /// Map the file into memory instead of reading the face's tables: only the pages read get loaded, and the system
    /// can drop them under memory pressure. Only for files that cannot change or go away while the app runs, such as
    /// fonts on the read-only system volume: a mapped file truncated or unmounted under the process crashes it on the
    /// next read of a lost page. Read tables are copies, which the file can no longer affect.
    /// Mappings are kept for the life of the process and shared by every load of the same file.
    /// </param>
    /// <exception cref="InvalidFontException">No face matches, or the one that does is malformed.</exception>
    /// <exception cref="IOException">The file can't be read.</exception>
    public static FontFace LoadFace(string path, string postScriptName, string? familyName = null, bool mapped = false) =>
        LoadFace(Open(path, mapped), postScriptName, familyName);

    /// <summary>The file at <paramref name="path"/>, mapped, or to be read a range at a time.</summary>
    internal static FontData Open(string path, bool mapped)
    {
        ArgumentNullException.ThrowIfNull(path);
        return mapped ? new MemoryFontData(MappedFontData.Map(path)) : new FileFontData(path);
    }

    private static ReadOnlyMemory<byte> Read(string path, bool mapped)
    {
        ArgumentNullException.ThrowIfNull(path);
        return mapped ? MappedFontData.Map(path) : File.ReadAllBytes(path);
    }

    /// <summary>Where each face's table directory starts: the collection's face list, or the one face at 0.</summary>
    private static long[] FaceOffsets(FontData file)
    {
        if (file.Length < 12) InvalidFontException.Throw("The data is too short to be a font.");
        var header = file.Read(0, 12);
        if (header.U32(0) != CollectionTag) return [0];
        var count = header.U32(8);
        if (count == 0 || count > MaxFaces) InvalidFontException.Throw($"The collection declares {count} faces.");
        // Read after the header, not with it: a valid file's ranges never overlap, which FileFontData counts on.
        var list = file.Read(12, 4L * count);
        list.CheckArray(0, count, 4, "collection's face list");
        var offsets = new long[count];
        for (var i = 0; i < offsets.Length; i++) offsets[i] = list.U32(4L * i);
        return offsets;
    }
}
