using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

/// <summary>
/// fontconfig (<c>libfontconfig.so.1</c>): the installed fonts as the system's font configuration lists, matches and
/// sorts them. Thread-safe since fontconfig 2.10.91: every function may be called from any thread, a configuration is
/// counted while it is in use, and the patterns and sets made here are the caller's to destroy.
/// </summary>
/// <remarks>
/// Strings are UTF-8 (<c>FcChar8</c>), <c>FcBool</c> is an <c>int</c>. An object (a pattern's property) is named by a
/// UTF-8 string ending in a zero byte: the names below are <c>u8</c> literals, which end in one beyond their span.
/// </remarks>
internal static unsafe partial class Fontconfig
{
    private const string Library = "libfontconfig.so.1";

    /// <summary><c>FcResultMatch</c>: the value was found.</summary>
    public const int ResultMatch = 0;

    /// <summary><c>FcMatchPattern</c>: substitute what a pattern asks for (<see cref="FcConfigSubstitute"/>).</summary>
    public const int MatchPattern = 0;

    /// <summary><c>FcSetSystem</c>: the configuration's own fonts (<see cref="FcConfigGetFonts"/>).</summary>
    public const int SetSystem = 0;

    /// <summary><c>FC_WEIGHT_REGULAR</c> on fontconfig's weight scale (0 thin to 215 extra black).</summary>
    public const int WeightRegular = 80;

    /// <summary><c>FC_SLANT_ROMAN</c>: upright.</summary>
    public const int SlantRoman = 0;

    /// <summary><c>FC_WIDTH_NORMAL</c>: the width in percent of normal.</summary>
    public const int WidthNormal = 100;

    /// <summary>The family names, in the languages <see cref="FamilyLanguage"/> gives (<c>FC_FAMILY</c>).</summary>
    public static ReadOnlySpan<byte> Family => "family"u8;

    /// <summary>The language of each of <see cref="Family"/>'s names, in the same order (<c>FC_FAMILYLANG</c>).</summary>
    public static ReadOnlySpan<byte> FamilyLanguage => "familylang"u8;

    /// <summary>The face's PostScript name, or a named instance's (<c>FC_POSTSCRIPT_NAME</c>).</summary>
    public static ReadOnlySpan<byte> PostScriptName => "postscriptname"u8;

    /// <summary>The font file's path (<c>FC_FILE</c>).</summary>
    public static ReadOnlySpan<byte> File => "file"u8;

    /// <summary>The face's index in the file, with a named instance's number (from 1) in the upper 16 bits (<c>FC_INDEX</c>).</summary>
    public static ReadOnlySpan<byte> Index => "index"u8;

    /// <summary>The format FreeType reads the file as: <c>TrueType</c>, <c>CFF</c>, <c>Type 1</c>, <c>PCF</c>… (<c>FC_FONTFORMAT</c>).</summary>
    public static ReadOnlySpan<byte> FontFormat => "fontformat"u8;

    /// <summary>Whether the pattern stands for a variable font's whole design space rather than one face of it (<c>FC_VARIABLE</c>).</summary>
    public static ReadOnlySpan<byte> Variable => "variable"u8;

    /// <summary>Whether the face has outlines, rather than only bitmaps (<c>FC_OUTLINE</c>).</summary>
    public static ReadOnlySpan<byte> Outline => "outline"u8;

    /// <summary>
    /// Whether the face has color glyphs, as FreeType tells (<c>FT_HAS_COLOR</c>: color bitmaps in CBDT or sbix, or
    /// COLR layers) (<c>FC_COLOR</c>, fontconfig 2.13.1 and later).
    /// </summary>
    public static ReadOnlySpan<byte> Color => "color"u8;

    /// <summary>The weight, on fontconfig's scale (<c>FC_WEIGHT</c>).</summary>
    public static ReadOnlySpan<byte> Weight => "weight"u8;

    /// <summary>The slant: roman, italic (100) or oblique (110) (<c>FC_SLANT</c>).</summary>
    public static ReadOnlySpan<byte> Slant => "slant"u8;

    /// <summary>The width in percent of normal (<c>FC_WIDTH</c>).</summary>
    public static ReadOnlySpan<byte> Width => "width"u8;

    /// <summary>The languages the text is in, which a match or sort prefers fonts for (<c>FC_LANG</c>).</summary>
    public static ReadOnlySpan<byte> Language => "lang"u8;

    /// <summary>fontconfig's version: major × 10000 + minor × 100 + revision.</summary>
    [LibraryImport(Library)]
    public static partial int FcGetVersion();

    /// <summary>
    /// The current configuration (the default one for null), loaded if it wasn't, counted until
    /// <see cref="FcConfigDestroy"/>; null if it can't be loaded.
    /// </summary>
    [LibraryImport(Library)]
    public static partial nint FcConfigReference(nint config);

    /// <summary>Lets go of a configuration counted by <see cref="FcConfigReference"/>.</summary>
    [LibraryImport(Library)]
    public static partial void FcConfigDestroy(nint config);

    /// <summary>Whether no configuration file or font folder of the configuration (the current one for null) changed since it was loaded.</summary>
    [LibraryImport(Library)]
    public static partial int FcConfigUptoDate(nint config);

    /// <summary>Loads the configuration and the fonts again and makes them current; false if that failed (the old stay).</summary>
    [LibraryImport(Library)]
    public static partial int FcInitReinitialize();

    /// <summary>The configuration's fonts of a set (<see cref="SetSystem"/>), owned by it; null when it has none.</summary>
    [LibraryImport(Library)]
    public static partial FcFontSet* FcConfigGetFonts(nint config, int set);

    [LibraryImport(Library)]
    public static partial nint FcPatternCreate();

    /// <summary>Counts another use of a pattern, which <see cref="FcPatternDestroy"/> lets go of.</summary>
    [LibraryImport(Library)]
    public static partial void FcPatternReference(nint pattern);

    [LibraryImport(Library)]
    public static partial void FcPatternDestroy(nint pattern);

    /// <summary>Adds a copy of the UTF-8 string <paramref name="value"/> to the object's values; false if out of memory.</summary>
    [LibraryImport(Library)]
    public static partial int FcPatternAddString(nint pattern, byte* name, byte* value);

    [LibraryImport(Library)]
    public static partial int FcPatternAddInteger(nint pattern, byte* name, int value);

    [LibraryImport(Library)]
    public static partial int FcPatternAddDouble(nint pattern, byte* name, double value);

    [LibraryImport(Library)]
    public static partial int FcPatternAddBool(nint pattern, byte* name, int value);

    /// <summary>The object's value at <paramref name="n"/>, a string the pattern owns; <see cref="ResultMatch"/> if there is one of this type.</summary>
    [LibraryImport(Library)]
    public static partial int FcPatternGetString(nint pattern, byte* name, int n, byte** value);

    /// <summary>The object's value at <paramref name="n"/> as an integer (a real number is truncated).</summary>
    [LibraryImport(Library)]
    public static partial int FcPatternGetInteger(nint pattern, byte* name, int n, int* value);

    /// <summary>The object's value at <paramref name="n"/> as a real number (an integer is converted).</summary>
    [LibraryImport(Library)]
    public static partial int FcPatternGetDouble(nint pattern, byte* name, int n, double* value);

    [LibraryImport(Library)]
    public static partial int FcPatternGetBool(nint pattern, byte* name, int n, int* value);

    [LibraryImport(Library)]
    public static partial nint FcObjectSetCreate();

    /// <summary>Adds an object's name to the set; false if out of memory.</summary>
    [LibraryImport(Library)]
    public static partial int FcObjectSetAdd(nint set, byte* name);

    [LibraryImport(Library)]
    public static partial void FcObjectSetDestroy(nint set);

    /// <summary>
    /// The fonts of the configuration (the current one for null) whose values include each of <paramref name="pattern"/>'s
    /// (names compared without case), each as a pattern of the objects in <paramref name="objects"/> only; the caller's.
    /// </summary>
    [LibraryImport(Library)]
    public static partial FcFontSet* FcFontList(nint config, nint pattern, nint objects);

    [LibraryImport(Library)]
    public static partial FcFontSet* FcFontSetCreate();

    /// <summary>Adds <paramref name="pattern"/> to the set, which takes it over (and destroys it with itself); false if out of memory.</summary>
    [LibraryImport(Library)]
    public static partial int FcFontSetAdd(FcFontSet* set, nint pattern);

    /// <summary>Destroys the set and the patterns it holds.</summary>
    [LibraryImport(Library)]
    public static partial void FcFontSetDestroy(FcFontSet* set);

    /// <summary>
    /// Adds to <paramref name="pattern"/> what the configuration's rules add to what a request asks for
    /// (<paramref name="kind"/> <see cref="MatchPattern"/>): the families an alias such as <c>sans-serif</c> stands for,
    /// the families preferred for its language; false if out of memory.
    /// </summary>
    [LibraryImport(Library)]
    public static partial int FcConfigSubstitute(nint config, nint pattern, int kind);

    /// <summary>Gives <paramref name="pattern"/> the defaults of what it doesn't ask for: regular weight, roman, normal width, the user's languages.</summary>
    [LibraryImport(Library)]
    public static partial void FcDefaultSubstitute(nint pattern);

    /// <summary>
    /// The fonts of <paramref name="sets"/>, best match for <paramref name="pattern"/> first; with
    /// <paramref name="trim"/>, only those that cover characters the ones before them don't. A set of the fonts'
    /// patterns, counted again (the caller's, the fonts still the sets'), or null.
    /// </summary>
    [LibraryImport(Library)]
    public static partial FcFontSet* FcFontSetSort(nint config, FcFontSet** sets, int count, nint pattern, int trim, nint* characters, int* result);

    /// <summary>
    /// A language as the configuration knows it: lower case, its region left out unless fontconfig has an orthography
    /// for the language there (<c>zh-tw</c> stays, <c>ko-kr</c> is <c>ko</c>); a string the caller frees with
    /// <see cref="FcStrFree"/>, or null (with a warning on standard error) for what isn't a language tag.
    /// </summary>
    [LibraryImport(Library)]
    public static partial byte* FcLangNormalize(byte* language);

    /// <summary>Frees a string fontconfig made for the caller.</summary>
    [LibraryImport(Library)]
    public static partial void FcStrFree(byte* text);

    /// <summary><c>FcFontSet</c>: patterns, one per font.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FcFontSet
    {
        public int Count;
        public int Capacity;
        public nint* Fonts;
    }
}
