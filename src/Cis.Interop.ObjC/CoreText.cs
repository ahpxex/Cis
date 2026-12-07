using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>
/// Bindings to the font discovery part of CoreText: listing installed fonts and reading their descriptors. Glyphs,
/// shaping and layout never go through CoreText. These functions are thread-safe.
/// </summary>
internal static partial class CoreText
{
    /// <summary><c>kCTFontUIFontSystem</c>: the font of the system's interface.</summary>
    public const uint UIFontSystem = 2;

    [LibraryImport(Frameworks.CoreText)]
    public static partial nint CTFontCollectionCreateFromAvailableFonts(nint options);

    /// <summary>The collection's descriptors as a <c>CFArray</c>, or null when it has none.</summary>
    [LibraryImport(Frameworks.CoreText)]
    public static partial nint CTFontCollectionCreateMatchingFontDescriptors(nint collection);

    [LibraryImport(Frameworks.CoreText)]
    public static partial nint CTFontDescriptorCreateWithAttributes(nint attributes);

    /// <summary>The installed fonts matching every attribute in <paramref name="mandatoryAttributes"/>, as a <c>CFArray</c>, or null when none do.</summary>
    [LibraryImport(Frameworks.CoreText)]
    public static partial nint CTFontDescriptorCreateMatchingFontDescriptors(nint descriptor, nint mandatoryAttributes);

    [LibraryImport(Frameworks.CoreText)]
    public static partial nint CTFontDescriptorCopyAttribute(nint descriptor, nint attribute);

    [LibraryImport(Frameworks.CoreText)]
    public static partial nint CTFontCreateUIFontForLanguage(uint uiType, double size, nint language);

    [LibraryImport(Frameworks.CoreText)]
    public static partial nint CTFontCopyFontDescriptor(nint font);

    /// <summary>A font (owned by the caller) for a descriptor at a size in points; no matrix when <paramref name="matrix"/> is null.</summary>
    [LibraryImport(Frameworks.CoreText)]
    public static partial nint CTFontCreateWithFontDescriptor(nint descriptor, double size, nint matrix);

    /// <summary>
    /// The descriptors of every face (and named instance) in the font file at a <c>CFURL</c>, as a <c>CFArray</c>, or
    /// null when it holds none. Reads the file's names without installing or activating it.
    /// </summary>
    [LibraryImport(Frameworks.CoreText)]
    public static partial nint CTFontManagerCreateFontDescriptorsFromURL(nint fileUrl);

    /// <summary>
    /// The descriptors of the fonts the system falls back on for characters <paramref name="font"/> lacks, in order,
    /// for text in the languages of <paramref name="languages"/> (a <c>CFArray</c> of language tags), as a <c>CFArray</c>.
    /// </summary>
    [LibraryImport(Frameworks.CoreText)]
    public static partial nint CTFontCopyDefaultCascadeListForLanguages(nint font, nint languages);

    /// <summary><c>kCTFontURLAttribute</c>: the <c>CFURL</c> of the font file.</summary>
    public static nint UrlAttribute => Frameworks.ReadPointerConstant(Frameworks.CoreTextHandle, "kCTFontURLAttribute");

    /// <summary><c>kCTFontNameAttribute</c>: the PostScript name.</summary>
    public static nint NameAttribute => Frameworks.ReadPointerConstant(Frameworks.CoreTextHandle, "kCTFontNameAttribute");

    /// <summary><c>kCTFontFamilyNameAttribute</c>.</summary>
    public static nint FamilyNameAttribute => Frameworks.ReadPointerConstant(Frameworks.CoreTextHandle, "kCTFontFamilyNameAttribute");

    /// <summary><c>kCTFontVariationAttribute</c>: a dictionary from axis tags (as numbers) to user-space values.</summary>
    public static nint VariationAttribute => Frameworks.ReadPointerConstant(Frameworks.CoreTextHandle, "kCTFontVariationAttribute");
}
