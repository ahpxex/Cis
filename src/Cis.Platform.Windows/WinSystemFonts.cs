using System.Globalization;
using Cis.Graphics;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

/// <summary>
/// The installed fonts as DirectWrite's system font set lists them, the user's own fonts included. Only what the set
/// says about each face is read (its file's path, its PostScript and family names, a named instance's axis values);
/// no font is opened through DirectWrite.
/// </summary>
/// <remarks>
/// <para>
/// DirectWrite's shared factory is free-threaded, so every member works from any thread, with no COM apartment. Faces
/// DirectWrite would simulate (bold or oblique made from another face) are left out, as are faces whose files are not
/// all on this machine (fonts Windows downloads on demand, until it has).
/// </para>
/// <para>
/// A face's <see cref="SystemFont.FamilyName"/> is its typographic family ("Segoe UI" for Segoe UI Semibold), which
/// groups every weight and width as CSS does; a font that names none gives the family DirectWrite groups it under by
/// weight, stretch and style. <see cref="GetFamily"/> finds a family by either name, or by the name GDI knows it by,
/// in any locale the font gives it in ("微软雅黑" finds Microsoft YaHei).
/// </para>
/// <para>
/// A named instance the font gives no PostScript name gets one DirectWrite makes up ("Bahnschrift-Bold-SemiCondensed"),
/// which nothing in the file matches. That loses nothing: a variable font is one face to layout, which sets its axes
/// from the style asked for, and the name only picks a face out of a collection, where the family still finds it.
/// </para>
/// </remarks>
internal sealed unsafe class WinSystemFonts : ISystemFonts
{
    /// <summary>The service account that owns the files Windows installs and services (NT SERVICE\TrustedInstaller).</summary>
    internal const string TrustedInstaller = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    private const int NormalWeight = 400;
    private const int NormalStretch = 5;
    private const int NormalStyle = 0;

    /// <summary>
    /// The families Windows itself ships for scripts the interface font lacks, in the order they are tried after the
    /// interface family and the Han families (whose order depends on the language). Families not installed are
    /// skipped; none claims every character.
    /// </summary>
    private static readonly string[] s_scriptFamilies =
    [
        "Segoe UI Emoji",
        "Segoe UI Symbol",
        "Segoe UI Historic",
        "Nirmala UI", // the scripts of India
        "Ebrima", // Ethiopic, N'Ko, Tifinagh, Vai, Osmanya and other African scripts
        "Gadugi", // Cherokee, Canadian Aboriginal syllabics
        "Leelawadee UI", // Thai, Lao, Buginese
        "Khmer UI",
        "Lao UI",
        "Myanmar Text",
        "Mongolian Baiti",
        "Microsoft Himalaya", // Tibetan
        "Javanese Text",
        "Sylfaen", // Armenian, Georgian
        "Microsoft New Tai Lue",
        "Microsoft Tai Le",
        "Microsoft Yi Baiti",
        "Microsoft PhagsPa",
        "Cambria Math",
        "SimSun-ExtB", // Han extension B and later planes
        "SimSun-ExtG",
    ];

    /// <summary>More axes than any font has (OpenType allows any number; a corrupt count is not trusted).</summary>
    private const int MaxAxes = 64;

    private static readonly Lazy<nint> s_factory = new(CreateFactory);

    /// <summary>The same factory at the level that reads a font's axes; 0 before Windows 10 1803.</summary>
    private static readonly Lazy<nint> s_factory6 = new(CreateFactory6);

    public IReadOnlyList<SystemFont> GetFonts()
    {
        var set = SystemFontSet();
        try
        {
            var faces = Describe(set);
            var fonts = new SystemFont[faces.Count];
            for (var i = 0; i < fonts.Length; i++) fonts[i] = faces[i].Font;
            return fonts;
        }
        finally
        {
            Com.Release(ref set);
        }
    }

    public IReadOnlyList<SystemFont> GetFamily(string familyName)
    {
        ArgumentNullException.ThrowIfNull(familyName);
        var faces = Family(familyName);
        var fonts = new SystemFont[faces.Count];
        for (var i = 0; i < fonts.Length; i++) fonts[i] = faces[i].Font;
        return fonts;
    }

    public SystemFont? GetInterfaceFont()
    {
        if (Closest(Family(InterfaceFamily()), NormalWeight, NormalStretch, NormalStyle) is not { } face) return null;
        var font = face.Font;
        if (!font.Variations.Any(v => v.Tag == "opsz")) return font;
        // The optical size is set from the text size, by layout, as for the interface font on other systems.
        var variations = font.Variations.Where(v => v.Tag != "opsz").ToArray();
        return new SystemFont(font.Path, font.PostScriptName, font.FamilyName, variations, font.IsImmutable);
    }

    public IReadOnlyList<SystemFont> GetFallbackFonts(SystemFont font, string language)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(language);
        var (weight, stretch, style) = StyleOf(font);
        var fallback = new List<SystemFont>();
        foreach (var family in FallbackFamilies(language))
        {
            if (string.Equals(family, font.FamilyName, StringComparison.OrdinalIgnoreCase)) continue;
            if (Closest(Family(family), weight, stretch, style) is not { } face) continue;
            if (face.Font.Path.Equals(font.Path, StringComparison.OrdinalIgnoreCase) && face.Font.PostScriptName == font.PostScriptName) continue;
            if (fallback.Exists(f => f.FamilyName.Equals(face.Font.FamilyName, StringComparison.OrdinalIgnoreCase))) continue;
            fallback.Add(face.Font);
        }
        return fallback;
    }

    /// <summary>
    /// The families to fall back on for text in <paramref name="language"/>, in order: the interface family, the Han
    /// families with the language's first (the user's interface language decides when the text names none), then the
    /// other scripts' families.
    /// </summary>
    internal static List<string> FallbackFamilies(string language)
    {
        var families = new List<string> { InterfaceFamily(), "Segoe UI" };
        families.AddRange(HanFamilies(language.Length > 0 ? language : CultureInfo.CurrentUICulture.Name));
        families.AddRange(s_scriptFamilies);
        return families;
    }

    /// <summary>
    /// The Han families, all of them, the one for <paramref name="language"/> first: unified Han characters are drawn
    /// differently in Simplified and Traditional Chinese, Japanese and Korean, so the language picks the font.
    /// </summary>
    internal static string[] HanFamilies(string language)
    {
        string[] simplified = ["Microsoft YaHei UI"], traditional = ["Microsoft JhengHei UI"], japanese = ["Yu Gothic UI", "Meiryo UI"], korean = ["Malgun Gothic"];
        var subtags = language.Split('-', '_');
        var primary = subtags[0];
        if (primary.Equals("ja", StringComparison.OrdinalIgnoreCase)) return [.. japanese, .. simplified, .. traditional, .. korean];
        if (primary.Equals("ko", StringComparison.OrdinalIgnoreCase)) return [.. korean, .. simplified, .. traditional, .. japanese];
        if (primary.Equals("zh", StringComparison.OrdinalIgnoreCase) && IsTraditional(subtags)) return [.. traditional, .. simplified, .. japanese, .. korean];
        return [.. simplified, .. traditional, .. japanese, .. korean];
    }

    /// <summary>Whether Chinese with these subtags is written in Traditional characters: the script says, or else the region.</summary>
    private static bool IsTraditional(string[] subtags)
    {
        foreach (var subtag in subtags.AsSpan(1))
        {
            if (subtag.Equals("Hant", StringComparison.OrdinalIgnoreCase)) return true;
            if (subtag.Equals("Hans", StringComparison.OrdinalIgnoreCase)) return false;
        }
        foreach (var subtag in subtags.AsSpan(1))
        {
            if (subtag.ToUpperInvariant() is "TW" or "HK" or "MO") return true;
        }
        return false;
    }

    /// <summary>The family of the font Windows writes message boxes in, its interface font ("Segoe UI").</summary>
    private static string InterfaceFamily()
    {
        var metrics = new User32.NONCLIENTMETRICSW { cbSize = (uint)sizeof(User32.NONCLIENTMETRICSW) };
        if (User32.SystemParametersInfoW(User32.SPI_GETNONCLIENTMETRICS, metrics.cbSize, &metrics, 0) == 0) return "Segoe UI";
        var name = new string(metrics.lfMessageFont.lfFaceName);
        return name.Length > 0 ? name : "Segoe UI";
    }

    /// <summary>
    /// The faces of the family named <paramref name="familyName"/> by its typographic, weight-stretch-style or GDI
    /// name in any locale, each once.
    /// </summary>
    private static List<Face> Family(string familyName)
    {
        var faces = new List<Face>();
        if (familyName.Length == 0) return faces;
        var set = SystemFontSet();
        try
        {
            fixed (char* name = familyName, anyLocale = "")
            {
                foreach (var property in (ReadOnlySpan<int>)[DWrite.PropertyTypographicFamilyName, DWrite.PropertyWeightStretchStyleFamilyName, DWrite.PropertyWin32FamilyName])
                {
                    // Properties of different kinds in one filter must all match, so each kind is a filter of its own.
                    var filter = new DWriteFontProperty { PropertyId = property, Value = name, LocaleName = anyLocale };
                    IDWriteFontSet* matching = null;
                    try
                    {
                        Com.ThrowIfFailed(set->GetMatchingFonts(&filter, 1, &matching), "IDWriteFontSet::GetMatchingFonts");
                        foreach (var face in Describe(matching))
                        {
                            if (!faces.Exists(f => f.IsSameFace(face))) faces.Add(face);
                        }
                    }
                    finally
                    {
                        Com.Release(ref matching);
                    }
                }
            }
        }
        finally
        {
            Com.Release(ref set);
        }
        return faces;
    }

    /// <summary>The weight, stretch and style of an installed face, by its PostScript name and file; normal for one the system doesn't list.</summary>
    private static (int Weight, int Stretch, int Style) StyleOf(SystemFont font)
    {
        var set = SystemFontSet();
        IDWriteFontSet* matching = null;
        try
        {
            fixed (char* name = font.PostScriptName, anyLocale = "")
            {
                var filter = new DWriteFontProperty { PropertyId = DWrite.PropertyPostScriptName, Value = name, LocaleName = anyLocale };
                Com.ThrowIfFailed(set->GetMatchingFonts(&filter, 1, &matching), "IDWriteFontSet::GetMatchingFonts");
            }
            foreach (var face in Describe(matching))
            {
                if (face.Font.Path.Equals(font.Path, StringComparison.OrdinalIgnoreCase)) return (face.Weight, face.Stretch, face.Style);
            }
            return (NormalWeight, NormalStretch, NormalStyle);
        }
        finally
        {
            Com.Release(ref matching);
            Com.Release(ref set);
        }
    }

    /// <summary>
    /// The face of <paramref name="faces"/> nearest the style: the same slant first (italic and oblique stand in for
    /// each other), then the nearest width, then the nearest weight (the lighter of two as near for normal weights or
    /// lighter, the heavier for bold ones, as CSS prefers); null when there are none.
    /// </summary>
    internal static Face? Closest(IReadOnlyList<Face> faces, int weight, int stretch, int style)
    {
        Face? best = null;
        (int, int, int, int) bestScore = default;
        foreach (var face in faces)
        {
            var slant = face.Style == style ? 0 : face.Style != NormalStyle && style != NormalStyle ? 1 : 2;
            var lighter = face.Weight < weight;
            var side = weight <= 500 ? (lighter ? 0 : 1) : (lighter ? 1 : 0);
            var score = (slant, Math.Abs(face.Stretch - stretch), Math.Abs(face.Weight - weight), side);
            if (best is null || score.CompareTo(bestScore) < 0) (best, bestScore) = (face, score);
        }
        return best;
    }

    /// <summary>Describes each face of <paramref name="set"/> that has a file on this machine.</summary>
    private static List<Face> Describe(IDWriteFontSet* set)
    {
        var count = set->GetFontCount();
        var faces = new List<Face>((int)count);
        var files = new Files();
        for (var i = 0u; i < count; i++)
        {
            if (Describe(set, i, files) is { } face) faces.Add(face);
        }
        return faces;
    }

    private static Face? Describe(IDWriteFontSet* set, uint index, Files files)
    {
        IDWriteFontFaceReference* reference = null;
        IDWriteFontFile* file = null;
        try
        {
            if (set->GetFontFaceReference(index, &reference) < 0) return null;
            if (reference->GetSimulations() != 0 || reference->GetLocality() != DWrite.LocalityLocal) return null;
            if (reference->GetFontFile(&file) < 0 || FilePath(file) is not { } path) return null;
            var postScriptName = Property(set, index, DWrite.PropertyPostScriptName);
            if (string.IsNullOrEmpty(postScriptName)) return null;
            var family = Property(set, index, DWrite.PropertyTypographicFamilyName) is { Length: > 0 } typographic
                ? typographic
                : Property(set, index, DWrite.PropertyWeightStretchStyleFamilyName) ?? "";
            var faceIndex = reference->GetFontFaceIndex();
            var variations = Variations(reference, files.Axes(path, faceIndex, file));
            var font = new SystemFont(path, postScriptName, family, variations, files.IsImmutable(path));
            return new Face(font, Number(set, index, DWrite.PropertyWeight, NormalWeight), Number(set, index, DWrite.PropertyStretch, NormalStretch),
                Number(set, index, DWrite.PropertyStyle, NormalStyle));
        }
        finally
        {
            Com.Release(ref file);
            Com.Release(ref reference);
        }
    }

    /// <summary>The path of a font file on disk; null for fonts in memory or from other loaders.</summary>
    private static string? FilePath(IDWriteFontFile* file)
    {
        IUnknown* loader = null;
        IDWriteLocalFontFileLoader* local = null;
        try
        {
            void* key;
            uint keySize;
            if (file->GetReferenceKey(&key, &keySize) < 0 || file->GetLoader(&loader) < 0) return null;
            var iid = IDWriteLocalFontFileLoader.Iid;
            if (loader->QueryInterface(&iid, (void**)&local) < 0) return null;
            uint length;
            if (local->GetFilePathLengthFromKey(key, keySize, &length) < 0 || length == 0) return null;
            var buffer = new char[length + 1];
            fixed (char* chars = buffer)
            {
                if (local->GetFilePathFromKey(key, keySize, chars, length + 1) < 0) return null;
            }
            var path = new string(buffer, 0, (int)length);
            return System.IO.Path.IsPathFullyQualified(path) ? path : null;
        }
        finally
        {
            Com.Release(ref local);
            Com.Release(ref loader);
        }
    }

    /// <summary>
    /// A named instance's values on the axes its font varies by, sorted by tag; empty for a face that doesn't vary,
    /// for the instance at every axis's default, and on a Windows too old to say.
    /// </summary>
    /// <remarks>
    /// DirectWrite gives every face values on the axes it models every font with (weight, width, slant, italic), the
    /// static ones too, so only the axes the face's own file varies by are kept.
    /// </remarks>
    private static FontVariation[] Variations(IDWriteFontFaceReference* reference, DWriteFontAxisValue[] defaults)
    {
        if (defaults.Length == 0) return [];
        IDWriteFontFaceReference1* instance = null;
        try
        {
            var iid = IDWriteFontFaceReference1.Iid;
            if (((IUnknown*)reference)->QueryInterface(&iid, (void**)&instance) < 0) return [];
            var count = instance->GetFontAxisValueCount();
            if (count == 0 || count > MaxAxes) return [];
            var values = stackalloc DWriteFontAxisValue[(int)count];
            if (instance->GetFontAxisValues(values, count) < 0) return [];
            var variations = new List<FontVariation>();
            var atDefaults = true;
            for (var i = 0; i < count; i++)
            {
                var axis = Array.FindIndex(defaults, d => d.Tag == values[i].Tag);
                if (axis < 0) continue;
                variations.Add(new FontVariation(TagName(values[i].Tag), values[i].Value));
                atDefaults &= values[i].Value == defaults[axis].Value;
            }
            if (atDefaults) return [];
            variations.Sort((a, b) => string.CompareOrdinal(a.Tag, b.Tag));
            return [.. variations];
        }
        finally
        {
            Com.Release(ref instance);
        }
    }

    /// <summary>
    /// The axes the face at <paramref name="faceIndex"/> of <paramref name="file"/> varies by, with their defaults:
    /// none for a static face, or where Windows is too old to say.
    /// </summary>
    private static DWriteFontAxisValue[] VariableAxes(IDWriteFontFile* file, uint faceIndex)
    {
        if (s_factory6.Value == 0) return [];
        IDWriteFontResource* resource = null;
        try
        {
            if (((IDWriteFactory6*)s_factory6.Value)->CreateFontResource(file, faceIndex, &resource) < 0) return [];
            var count = resource->GetFontAxisCount();
            if (count == 0 || count > MaxAxes) return [];
            var defaults = stackalloc DWriteFontAxisValue[(int)count];
            if (resource->GetDefaultFontAxisValues(defaults, count) < 0) return [];
            var variable = new List<DWriteFontAxisValue>();
            for (var i = 0u; i < count; i++)
            {
                if ((resource->GetFontAxisAttributes(i) & DWrite.AxisAttributeVariable) != 0) variable.Add(defaults[i]);
            }
            return [.. variable];
        }
        finally
        {
            Com.Release(ref resource);
        }
    }

    /// <summary>The tag DirectWrite packs with its first letter in the low byte, written out.</summary>
    internal static string TagName(uint tag) =>
        string.Create(4, tag, static (span, t) =>
        {
            for (var i = 0; i < 4; i++) span[i] = (char)((t >> (8 * i)) & 0xFF);
        });

    /// <summary>A property of a face in English where the font gives it in English, else in the first locale it does; null when it has none.</summary>
    private static string? Property(IDWriteFontSet* set, uint index, int propertyId)
    {
        IDWriteLocalizedStrings* strings = null;
        try
        {
            int exists;
            if (set->GetPropertyValues(index, propertyId, &exists, &strings) < 0 || exists == 0 || strings is null || strings->GetCount() == 0) return null;
            uint which = 0;
            int found;
            fixed (char* english = "en-us")
            {
                if (strings->FindLocaleName(english, &which, &found) < 0 || found == 0) which = 0;
            }
            uint length;
            if (strings->GetStringLength(which, &length) < 0) return null;
            var buffer = new char[length + 1];
            fixed (char* chars = buffer)
            {
                if (strings->GetString(which, chars, length + 1) < 0) return null;
            }
            return new string(buffer, 0, (int)length);
        }
        finally
        {
            Com.Release(ref strings);
        }
    }

    private static int Number(IDWriteFontSet* set, uint index, int propertyId, int fallback) =>
        int.TryParse(Property(set, index, propertyId), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    /// <summary>
    /// Whether the file at <paramref name="path"/> cannot change or go away while the app runs (see
    /// <see cref="SystemFont.IsImmutable"/>): it is in the system's fonts folder and owned by TrustedInstaller.
    /// </summary>
    /// <remarks>
    /// Only Windows' own servicing writes such files, and it replaces a file in use rather than writing into it. Fonts
    /// an administrator installs for everyone are in the same folder but owned by the administrators, who could write
    /// them in place; the user's own fonts are in their profile. Those are read a table at a time instead.
    /// </remarks>
    internal static bool IsImmutable(string path)
    {
        var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (fonts.Length == 0) return false;
        string full;
        try
        {
            full = System.IO.Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
        return full.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(fonts) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && Owner(full) == TrustedInstaller;
    }

    /// <summary>The SID of the owner of the file at <paramref name="path"/>, written out; null if it can't be read.</summary>
    internal static string? Owner(string path)
    {
        void* owner = null, descriptor = null;
        uint error;
        fixed (char* name = path)
        {
            error = Advapi32.GetNamedSecurityInfoW(name, Advapi32.SE_FILE_OBJECT, Advapi32.OWNER_SECURITY_INFORMATION, &owner, null, null, null, &descriptor);
        }
        if (error != 0) return null;
        try
        {
            char* text = null;
            if (owner is null || Advapi32.ConvertSidToStringSidW(owner, &text) == 0) return null;
            try
            {
                return new string(text);
            }
            finally
            {
                _ = Kernel32.LocalFree(text);
            }
        }
        finally
        {
            _ = Kernel32.LocalFree(descriptor);
        }
    }

    /// <summary>The installed fonts as they are now, as a font set the caller owns.</summary>
    private static IDWriteFontSet* SystemFontSet()
    {
        IDWriteFontSet* set = null;
        Com.ThrowIfFailed(((IDWriteFactory3*)s_factory.Value)->GetSystemFontSet(&set), "IDWriteFactory3::GetSystemFontSet");
        return set;
    }

    /// <summary>The shared factory, held for the life of the process as every DirectWrite user in it shares it.</summary>
    private static nint CreateFactory()
    {
        var iid = IDWriteFactory3.Iid;
        void* factory = null;
        Com.ThrowIfFailed(DWrite.DWriteCreateFactory(DWrite.FactoryTypeShared, &iid, &factory), "DWriteCreateFactory");
        return (nint)factory;
    }

    /// <summary>The factory at <see cref="IDWriteFactory6"/>, held for the process like the factory; 0 where Windows hasn't it.</summary>
    private static nint CreateFactory6()
    {
        var iid = IDWriteFactory6.Iid;
        void* factory = null;
        return ((IUnknown*)s_factory.Value)->QueryInterface(&iid, &factory) < 0 ? 0 : (nint)factory;
    }

    /// <summary>What one listing has learned about each file, as a file holds many faces: who owns it, and what each face varies by.</summary>
    private sealed class Files
    {
        private readonly Dictionary<string, bool> _immutable = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string Path, uint Face), DWriteFontAxisValue[]> _axes = new(new PathAndFaceComparer());

        public bool IsImmutable(string path)
        {
            if (!_immutable.TryGetValue(path, out var immutable)) _immutable[path] = immutable = WinSystemFonts.IsImmutable(path);
            return immutable;
        }

        public DWriteFontAxisValue[] Axes(string path, uint face, IDWriteFontFile* file)
        {
            if (!_axes.TryGetValue((path, face), out var axes)) _axes[(path, face)] = axes = VariableAxes(file, face);
            return axes;
        }

        private sealed class PathAndFaceComparer : IEqualityComparer<(string Path, uint Face)>
        {
            public bool Equals((string Path, uint Face) x, (string Path, uint Face) y) =>
                x.Face == y.Face && string.Equals(x.Path, y.Path, StringComparison.OrdinalIgnoreCase);

            public int GetHashCode((string Path, uint Face) key) => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(key.Path), key.Face);
        }
    }

    /// <summary>An installed face and the style DirectWrite gives it.</summary>
    internal sealed record Face(SystemFont Font, int Weight, int Stretch, int Style)
    {
        /// <summary>Whether this is <paramref name="other"/>'s face: the same file and PostScript name.</summary>
        public bool IsSameFace(Face other) =>
            Font.PostScriptName == other.Font.PostScriptName && Font.Path.Equals(other.Font.Path, StringComparison.OrdinalIgnoreCase);
    }
}
