namespace Cis.Text;

/// <summary>
/// Where a face is: a font file, or font data in memory, and the PostScript name that picks the face (or a named
/// instance of it) there. Cheap to make: nothing is read until the face is first used.
/// </summary>
public sealed class FontLocation : IEquatable<FontLocation>
{
    /// <param name="path">The absolute path of the font file, which may be a collection.</param>
    /// <param name="postScriptName">The PostScript name of the face, or of a named instance of it.</param>
    /// <param name="familyName">
    /// The family the source groups the face under: finds the face when its name doesn't, and its family's other
    /// styles when it is a fallback.
    /// </param>
    /// <param name="canMap">
    /// Whether the file can't change or go away while the app runs (a font on the system's read-only volume), so that
    /// it can be memory-mapped rather than read: see <see cref="FontFile.LoadFace(string, string, string?, bool)"/>.
    /// </param>
    public FontLocation(string path, string postScriptName, string familyName = "", bool canMap = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(postScriptName);
        ArgumentNullException.ThrowIfNull(familyName);
        Path = path;
        PostScriptName = postScriptName;
        FamilyName = familyName;
        CanMap = canMap;
    }

    /// <param name="data">The font data, which must not change while the face is in use.</param>
    /// <param name="postScriptName">The PostScript name of the face, or of a named instance of it.</param>
    /// <param name="familyName">The family the source groups the face under.</param>
    public FontLocation(ReadOnlyMemory<byte> data, string postScriptName, string familyName = "")
    {
        ArgumentNullException.ThrowIfNull(postScriptName);
        ArgumentNullException.ThrowIfNull(familyName);
        Data = data;
        PostScriptName = postScriptName;
        FamilyName = familyName;
    }

    /// <summary>The font file, or null for data in memory.</summary>
    public string? Path { get; }

    /// <summary>The font data, for a location in memory.</summary>
    public ReadOnlyMemory<byte> Data { get; }

    public string PostScriptName { get; }

    public string FamilyName { get; }

    public bool CanMap { get; }

    /// <summary>Same file (or the same memory), names and mapping.</summary>
    public bool Equals(FontLocation? other) =>
        other is not null && (ReferenceEquals(this, other) ||
            (Path == other.Path && Data.Equals(other.Data) && PostScriptName == other.PostScriptName &&
             FamilyName == other.FamilyName && CanMap == other.CanMap));

    public override bool Equals(object? obj) => Equals(obj as FontLocation);

    public override int GetHashCode() => HashCode.Combine(Path, Data, PostScriptName, FamilyName, CanMap);

    public override string ToString() => $"{PostScriptName} ({Path ?? "memory"})";
}

/// <summary>
/// Where layout gets its fonts: the faces of a family, the default font, and the fonts to fall back on for characters
/// a font lacks. Apps get one over the system's installed fonts; tests and apps with their own fonts supply their own.
/// </summary>
/// <remarks>
/// Called when a family or a fallback list is first needed, and then remembered by the <see cref="FontLibrary"/>,
/// so a source needn't cache. Calls come from whichever thread lays text out.
/// </remarks>
public interface IFontSource
{
    /// <summary>
    /// The faces of the family named <paramref name="familyName"/> (compared without case), in any order, each once
    /// or once per named instance; empty when there is no such family.
    /// </summary>
    IReadOnlyList<FontLocation> GetFamily(string familyName);

    /// <summary>
    /// The names of the families the source has, by which <see cref="GetFamily"/> finds them, in any order: what a
    /// font picker lists. A system's lists every installed font, which may take a while.
    /// </summary>
    IReadOnlyList<string> GetFamilyNames();

    /// <summary>The face text uses when it names no family, or none it names exists; null when there is none.</summary>
    FontLocation? GetDefault();

    /// <summary>
    /// The faces to look in, in order, for characters <paramref name="font"/> lacks in text of
    /// <paramref name="language"/> (a BCP 47 tag; empty for none). Must not end with a last-resort font that claims
    /// every character, or text would never show a font's own missing-glyph mark.
    /// </summary>
    IReadOnlyList<FontLocation> GetFallback(FontLocation font, string language);
}
