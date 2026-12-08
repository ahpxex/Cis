using Cis.Graphics;

namespace Cis.Platform;

/// <summary>
/// The fonts installed on the system, as the system lists them: where each face's data is and what the system calls
/// it. Only that comes from the platform; the text engine reads styles, metrics and glyphs from the files itself, so
/// a font looks and measures the same on every platform.
/// </summary>
/// <remarks>
/// Results are snapshots: fonts installed or removed later show up in the next call. Members may be called from any
/// thread. Listing every font reads the system's font registry (tens of milliseconds for hundreds of faces), so keep
/// these calls off the frame path.
/// </remarks>
public interface ISystemFonts
{
    /// <summary>Every installed face, including named instances of variable fonts.</summary>
    IReadOnlyList<SystemFont> GetFonts();

    /// <summary>
    /// The installed faces of the family named <paramref name="familyName"/>, compared without case; empty when the
    /// system has none. Where the system knows families by localized names too (macOS does, such as "苹方-简" for
    /// PingFang SC), those find the family as well; each face's <see cref="SystemFont.FamilyName"/> is still the
    /// family's own name.
    /// </summary>
    IReadOnlyList<SystemFont> GetFamily(string familyName);

    /// <summary>
    /// The face the system draws its own interface with, at its regular weight; null where the system names none.
    /// </summary>
    /// <remarks>
    /// Its <see cref="SystemFont.Variations"/> leave out the optical size axis (<c>opsz</c>): systems set it from the
    /// text size, so layout does the same for each size it draws.
    /// </remarks>
    SystemFont? GetInterfaceFont();

    /// <summary>
    /// The faces the system falls back on, in order of preference, for characters <paramref name="font"/> lacks in
    /// text of <paramref name="language"/> (a BCP 47 tag such as <c>zh-Hans</c>, which decides between fonts for
    /// unified Han characters; empty for none). On macOS, CoreText's default cascade for the face. Only faces with
    /// files are listed, and no last-resort font that claims every character; the list may be empty.
    /// </summary>
    /// <remarks>
    /// The faces are suited to <paramref name="font"/>'s style where the system has such variants (a light font falls
    /// back on light faces); layout still matches each fallback family's faces to the text's own style.
    /// </remarks>
    IReadOnlyList<SystemFont> GetFallbackFonts(SystemFont font, string language);
}

/// <summary>A face of an installed font: the file it is in, and the names that pick it out of that file.</summary>
/// <remarks>
/// The same face may be listed more than once, from different files (a system font and a downloaded copy of it).
/// </remarks>
public sealed class SystemFont
{
    /// <param name="path">The absolute path of the font file, which may be a collection of several faces.</param>
    /// <param name="postScriptName">
    /// The PostScript name of the face, or of the named instance of a variable font: picks the face in a collection.
    /// </param>
    /// <param name="familyName">The family name the system groups the face under.</param>
    /// <param name="variations">The instance's axis values, for a named instance of a variable font; empty otherwise.</param>
    /// <param name="isImmutable">Whether the file cannot change or go away while the app runs: see <see cref="IsImmutable"/>.</param>
    public SystemFont(string path, string postScriptName, string familyName, IReadOnlyList<FontVariation>? variations = null, bool isImmutable = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(postScriptName);
        ArgumentNullException.ThrowIfNull(familyName);
        Path = path;
        PostScriptName = postScriptName;
        FamilyName = familyName;
        Variations = variations is null ? [] : [.. variations];
        IsImmutable = isImmutable;
    }

    /// <summary>The absolute path of the font file, which may be a collection of several faces.</summary>
    public string Path { get; }

    /// <summary>The PostScript name of the face, or of the named instance of a variable font.</summary>
    public string PostScriptName { get; }

    /// <summary>The family name the system groups the face under.</summary>
    public string FamilyName { get; }

    /// <summary>The instance's axis values, for a named instance of a variable font; empty for its default instance and for static fonts.</summary>
    public IReadOnlyList<FontVariation> Variations { get; }

    /// <summary>
    /// Whether the file cannot change or go away while the app runs: it is on the system's own read-only volume (on
    /// macOS, the sealed system volume; not a read-only disk image or share, which can be ejected or change on the
    /// server), or the system protects it from being written (on macOS, fonts downloaded as system assets, which
    /// System Integrity Protection guards). Only such a file is safe to memory-map: a mapped file that shrinks or
    /// vanishes under the process faults on the next read of a lost page, which no exception handler can catch.
    /// </summary>
    public bool IsImmutable { get; }

    public override string ToString() => $"{PostScriptName} ({Path})";
}
