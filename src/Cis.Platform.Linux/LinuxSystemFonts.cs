using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The installed fonts as fontconfig lists them, the user's own included. Only what fontconfig says of each face is
/// read (its file's path, its PostScript and family names, which named instance it is); no font is opened through
/// fontconfig or FreeType, and of the file only a named instance's axis values (see <see cref="NamedInstances"/>).
/// </summary>
/// <remarks>
/// <para>
/// fontconfig is thread-safe, and nothing here is kept between calls, so every member works from any thread. Each
/// call reads the configuration as it is: when a font folder or configuration file changed since fontconfig loaded it
/// (a font installed or removed), it is loaded again first.
/// </para>
/// <para>
/// Only OpenType faces are listed (TrueType or CFF outlines, collections of them), the format the text engine reads:
/// fontconfig also lists Type 1 fonts, bitmap fonts (PCF, BDF) and web fonts, which it doesn't. Fallback and the
/// interface font come from the faces layout can draw: those with outlines, and those with color glyphs and none
/// (Noto Color Emoji as distributions install it, whose glyphs are only CBDT's PNG images), not those with only
/// monochrome or grayscale bitmaps (EBDT), which the text engine rejects. A variable font is
/// listed as its default instance and its named instances, as fontconfig lists them, not as the entry fontconfig adds
/// for its whole design space. A named instance whose font gives it no PostScript name has the one FreeType makes up
/// (<c>InterVariable_700wght</c>), which nothing in the file matches; as on Windows, that loses nothing (see
/// <see cref="SystemFont.PostScriptName"/>).
/// </para>
/// <para>
/// A face's <see cref="SystemFont.FamilyName"/> is the first of the family names fontconfig gives in English (the
/// typographic family, before the legacy one a style is split off in: "DejaVu Sans" for DejaVu Sans Light), else its
/// first. <see cref="GetFamily"/> finds a family by any of its names, in any language the font gives one in, compared
/// as fontconfig compares them, without case.
/// </para>
/// <para>
/// The interface font is the face fontconfig matches for <c>sans-serif</c> at the regular weight in the user's
/// language (as GTK and Qt get it unless the desktop names another; the desktop's own setting is read through its
/// settings portal, which comes with the system settings of roadmap 2.3). The fallback list is fontconfig's sort for
/// the font's family, style and the text's language, which puts first the fonts its configuration prefers for that
/// language (Noto Sans CJK SC before JP for Simplified Chinese), trimmed to the fonts that cover characters the ones
/// before them don't.
/// </para>
/// </remarks>
internal sealed unsafe class LinuxSystemFonts : ISystemFonts
{
    /// <summary>FreeType's names for the sfnt-based formats, the OpenType ones (<c>FC_FONTFORMAT</c>).</summary>
    private static readonly string[] s_openTypeFormats = ["TrueType", "CFF"];

    public IReadOnlyList<SystemFont> GetFonts()
    {
        using var configuration = Configuration.Current();
        return List(configuration.Handle, null);
    }

    public IReadOnlyList<SystemFont> GetFamily(string familyName)
    {
        ArgumentNullException.ThrowIfNull(familyName);
        if (familyName.Length == 0) return [];
        using var configuration = Configuration.Current();
        return List(configuration.Handle, familyName);
    }

    public SystemFont? GetInterfaceFont()
    {
        using var configuration = Configuration.Current();
        var pattern = Fontconfig.FcPatternCreate();
        try
        {
            AddString(pattern, Fontconfig.Family, "sans-serif");
            AddStyle(pattern, new Style(Fontconfig.WeightRegular, Fontconfig.SlantRoman, Fontconfig.WidthNormal));
            var font = Sort(configuration.Handle, pattern, trim: false, first: true) is [var first] ? first : null;
            if (font is null || !font.Variations.Any(v => v.Tag == "opsz")) return font;
            // The optical size is set from the text size, by layout, as for the interface font on other systems.
            return new SystemFont(font.Path, font.PostScriptName, font.FamilyName, [.. font.Variations.Where(v => v.Tag != "opsz")], font.IsImmutable);
        }
        finally
        {
            Fontconfig.FcPatternDestroy(pattern);
        }
    }

    public IReadOnlyList<SystemFont> GetFallbackFonts(SystemFont font, string language)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(language);
        using var configuration = Configuration.Current();
        var pattern = Fontconfig.FcPatternCreate();
        try
        {
            if (font.FamilyName.Length > 0) AddString(pattern, Fontconfig.Family, font.FamilyName);
            AddStyle(pattern, StyleOf(configuration.Handle, font));
            if (FontconfigLanguage(language) is { } tag) AddString(pattern, Fontconfig.Language, tag);
            var fallback = new List<SystemFont>();
            foreach (var face in Sort(configuration.Handle, pattern, trim: true, first: false))
            {
                if (face.FamilyName.Equals(font.FamilyName, StringComparison.OrdinalIgnoreCase)) continue;
                if (face.Path == font.Path && face.PostScriptName == font.PostScriptName) continue;
                if (fallback.Exists(f => f.FamilyName.Equals(face.FamilyName, StringComparison.OrdinalIgnoreCase))) continue;
                fallback.Add(face);
            }
            return fallback;
        }
        finally
        {
            Fontconfig.FcPatternDestroy(pattern);
        }
    }

    /// <summary>
    /// <paramref name="language"/>, a BCP 47 tag, as the configuration knows languages (<see cref="LanguageTag"/>, then
    /// with the region left out where fontconfig has no orthography for the language there: <c>ko-kr</c> is <c>ko</c>);
    /// null for none or for what isn't a language tag, which leaves the user's languages to decide.
    /// </summary>
    private static string? FontconfigLanguage(string language)
    {
        if (LanguageTag(language) is not { } tag) return null;
        byte* normal;
        fixed (byte* bytes = FontFileRules.Terminated(tag)) normal = Fontconfig.FcLangNormalize(bytes);
        if (normal is null) return tag;
        try
        {
            return Marshal.PtrToStringUTF8((nint)normal);
        }
        finally
        {
            Fontconfig.FcStrFree(normal);
        }
    }

    /// <summary>
    /// <paramref name="language"/>, a BCP 47 tag, as fontconfig writes languages: lower case, language and region
    /// (<c>zh-tw</c>, <c>ja-jp</c>), with Chinese's script written as the region fontconfig knows its characters by
    /// (Traditional as Taiwan's, unless the tag names Hong Kong or Macau; Simplified as mainland China's, unless it names
    /// Singapore; mainland China's when it names neither), and other languages' scripts and variants left out, as
    /// fontconfig tells a language's fonts by language and region; null when its language isn't two or three letters.
    /// </summary>
    internal static string? LanguageTag(string language)
    {
        var subtags = language.Replace('_', '-').ToLowerInvariant().Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (subtags.Length == 0 || subtags[0].Length is < 2 or > 3 || !subtags[0].All(char.IsAsciiLetterLower)) return null;
        var primary = subtags[0];
        string? script = null, region = null;
        foreach (var subtag in subtags.AsSpan(1))
        {
            if (region is not null) break;
            if (subtag.Length == 4 && script is null && subtag.All(char.IsAsciiLetterLower)) script = subtag;
            else if ((subtag.Length == 2 && subtag.All(char.IsAsciiLetterLower)) || (subtag.Length == 3 && subtag.All(char.IsAsciiDigit))) region = subtag;
            else break;
        }
        if (primary == "zh")
        {
            region = script switch
            {
                "hant" => region is "hk" or "mo" ? region : "tw",
                "hans" => region is "sg" ? region : "cn",
                _ => region is "cn" or "sg" or "tw" or "hk" or "mo" ? region : "cn",
            };
        }
        return region is null ? primary : $"{primary}-{region}";
    }

    /// <summary>The installed OpenType faces, all of them or those of the family named <paramref name="familyName"/>.</summary>
    private static List<SystemFont> List(nint configuration, string? familyName)
    {
        var fonts = new List<SystemFont>();
        var pattern = Fontconfig.FcPatternCreate();
        var objects = Fontconfig.FcObjectSetCreate();
        Fontconfig.FcFontSet* set = null;
        try
        {
            if (familyName is not null) AddString(pattern, Fontconfig.Family, familyName);
            AddObject(objects, Fontconfig.Family);
            AddObject(objects, Fontconfig.FamilyLanguage);
            AddObject(objects, Fontconfig.PostScriptName);
            AddObject(objects, Fontconfig.File);
            AddObject(objects, Fontconfig.Index);
            AddObject(objects, Fontconfig.FontFormat);
            AddObject(objects, Fontconfig.Variable);
            set = Fontconfig.FcFontList(configuration, pattern, objects);
            if (set is null) return fonts;
            var files = new Files();
            for (var i = 0; i < set->Count; i++)
            {
                if (Describe(set->Fonts[i], files) is { } font) fonts.Add(font);
            }
            return fonts;
        }
        finally
        {
            if (set is not null) Fontconfig.FcFontSetDestroy(set);
            Fontconfig.FcObjectSetDestroy(objects);
            Fontconfig.FcPatternDestroy(pattern);
        }
    }

    /// <summary>
    /// The faces of the configuration fontconfig sorts best for <paramref name="pattern"/> (with what the configuration
    /// and the defaults add to it), each described; only the first with <paramref name="first"/>. Of the faces layout
    /// can draw (OpenType faces with outlines or color glyphs), so that trimming (<paramref name="trim"/>) leaves out no face behind one
    /// layout couldn't use.
    /// </summary>
    private static List<SystemFont> Sort(nint configuration, nint pattern, bool trim, bool first)
    {
        var faces = new List<SystemFont>();
        if (Fontconfig.FcConfigSubstitute(configuration, pattern, Fontconfig.MatchPattern) == 0) return faces;
        Fontconfig.FcDefaultSubstitute(pattern);
        var files = new Files();
        var drawable = Drawable(configuration, files);
        Fontconfig.FcFontSet* sorted = null;
        try
        {
            int result;
            sorted = Fontconfig.FcFontSetSort(configuration, &drawable, 1, pattern, trim ? 1 : 0, null, &result);
            if (sorted is null) return faces;
            for (var i = 0; i < sorted->Count; i++)
            {
                if (Describe(sorted->Fonts[i], files) is not { } font) continue;
                faces.Add(font);
                if (first) break;
            }
            return faces;
        }
        finally
        {
            if (sorted is not null) Fontconfig.FcFontSetDestroy(sorted);
            Fontconfig.FcFontSetDestroy(drawable);
        }
    }

    /// <summary>
    /// The configuration's faces layout can draw from: OpenType faces with outlines or with color glyphs (a face whose
    /// glyphs are only color bitmaps, as Noto Color Emoji's CBDT ones), not those with only other bitmaps, nor the
    /// entries for a variable font's whole design space; a set of the configuration's patterns, counted again, the caller's to destroy.
    /// </summary>
    private static Fontconfig.FcFontSet* Drawable(nint configuration, Files files)
    {
        var drawable = Fontconfig.FcFontSetCreate();
        if (drawable is null) throw OutOfMemory("make a font set");
        var system = Fontconfig.FcConfigGetFonts(configuration, Fontconfig.SetSystem);
        if (system is null) return drawable;
        for (var i = 0; i < system->Count; i++)
        {
            var font = system->Fonts[i];
            if (!(Bool(font, Fontconfig.Outline) || Bool(font, Fontconfig.Color)) || Bool(font, Fontconfig.Variable) || !IsOpenTypeFormat(font) || GetString(font, Fontconfig.File) is not { } path || !files.IsOpenType(path)) continue;
            Fontconfig.FcPatternReference(font);
            if (Fontconfig.FcFontSetAdd(drawable, font) == 0)
            {
                Fontconfig.FcPatternDestroy(font);
                Fontconfig.FcFontSetDestroy(drawable);
                throw OutOfMemory("add to a font set");
            }
        }
        return drawable;
    }

    /// <summary>A face fontconfig lists, or null when it isn't one of an OpenType file listed here (see the remarks).</summary>
    private static SystemFont? Describe(nint pattern, Files files)
    {
        if (Bool(pattern, Fontconfig.Variable) || !IsOpenTypeFormat(pattern)) return null;
        if (GetString(pattern, Fontconfig.File) is not { } path || !System.IO.Path.IsPathFullyQualified(path) || !files.IsOpenType(path)) return null;
        if (GetString(pattern, Fontconfig.PostScriptName) is not { Length: > 0 } postScriptName) return null;
        int index;
        if (Fontconfig.FcPatternGetInteger(pattern, Name(Fontconfig.Index), 0, &index) != Fontconfig.ResultMatch) index = 0;
        var variations = files.Instance(path, index & 0xFFFF, (int)((uint)index >> 16));
        return new SystemFont(path, postScriptName, FamilyName(pattern), variations, files.IsImmutable(path));
    }

    /// <summary>The first family name in English, else the first; empty when the face has none.</summary>
    private static string FamilyName(nint pattern)
    {
        string? first = null;
        for (var n = 0; GetString(pattern, Fontconfig.Family, n) is { } family; n++)
        {
            first ??= family;
            if (GetString(pattern, Fontconfig.FamilyLanguage, n) is { } language && (language == "en" || language.StartsWith("en-", StringComparison.Ordinal))) return family;
        }
        return first ?? "";
    }

    /// <summary>
    /// The style of an installed face, by its file and PostScript name; regular, roman and normal width for one the
    /// configuration doesn't have (a font an app gave by its path).
    /// </summary>
    private static Style StyleOf(nint configuration, SystemFont font)
    {
        var system = Fontconfig.FcConfigGetFonts(configuration, Fontconfig.SetSystem);
        for (var i = 0; system is not null && i < system->Count; i++)
        {
            var pattern = system->Fonts[i];
            if (GetString(pattern, Fontconfig.PostScriptName) != font.PostScriptName || GetString(pattern, Fontconfig.File) != font.Path) continue;
            double weight;
            int slant, width;
            return new Style(
                Fontconfig.FcPatternGetDouble(pattern, Name(Fontconfig.Weight), 0, &weight) == Fontconfig.ResultMatch ? weight : Fontconfig.WeightRegular,
                Fontconfig.FcPatternGetInteger(pattern, Name(Fontconfig.Slant), 0, &slant) == Fontconfig.ResultMatch ? slant : Fontconfig.SlantRoman,
                Fontconfig.FcPatternGetInteger(pattern, Name(Fontconfig.Width), 0, &width) == Fontconfig.ResultMatch ? width : Fontconfig.WidthNormal);
        }
        return new Style(Fontconfig.WeightRegular, Fontconfig.SlantRoman, Fontconfig.WidthNormal);
    }

    private static void AddObject(nint objects, ReadOnlySpan<byte> name)
    {
        if (Fontconfig.FcObjectSetAdd(objects, Name(name)) == 0) throw OutOfMemory("add to an object set");
    }

    private static void AddStyle(nint pattern, Style style)
    {
        if (Fontconfig.FcPatternAddDouble(pattern, Name(Fontconfig.Weight), style.Weight) == 0
            || Fontconfig.FcPatternAddInteger(pattern, Name(Fontconfig.Slant), style.Slant) == 0
            || Fontconfig.FcPatternAddInteger(pattern, Name(Fontconfig.Width), style.Width) == 0)
        {
            throw OutOfMemory("add to a pattern");
        }
    }

    private static void AddString(nint pattern, ReadOnlySpan<byte> name, string value)
    {
        int added;
        fixed (byte* bytes = FontFileRules.Terminated(value)) added = Fontconfig.FcPatternAddString(pattern, Name(name), bytes);
        if (added == 0) throw OutOfMemory("add to a pattern");
    }

    /// <summary>What fontconfig says when it runs out of memory: that it couldn't do <paramref name="what"/>.</summary>
    private static InvalidOperationException OutOfMemory(string what) => new($"fontconfig couldn't {what}: out of memory.");

    private static bool IsOpenTypeFormat(nint pattern) => GetString(pattern, Fontconfig.FontFormat) is { } format && Array.IndexOf(s_openTypeFormats, format) >= 0;

    /// <summary>The object's string value at <paramref name="n"/>, copied; null when it has none.</summary>
    private static string? GetString(nint pattern, ReadOnlySpan<byte> name, int n = 0)
    {
        byte* value;
        return Fontconfig.FcPatternGetString(pattern, Name(name), n, &value) == Fontconfig.ResultMatch && value is not null ? Marshal.PtrToStringUTF8((nint)value) : null;
    }

    /// <summary>The object's first value as a boolean; false when it has none.</summary>
    private static bool Bool(nint pattern, ReadOnlySpan<byte> name)
    {
        int value;
        return Fontconfig.FcPatternGetBool(pattern, Name(name), 0, &value) == Fontconfig.ResultMatch && value != 0;
    }

    /// <summary>
    /// An object's name as fontconfig takes it: the <c>u8</c> literal's bytes, which a zero byte follows in memory, so
    /// the pointer stays valid without pinning (the literal's data is in the assembly's image).
    /// </summary>
    private static byte* Name(ReadOnlySpan<byte> name) => (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(name));

    /// <summary>A face's style on fontconfig's scales.</summary>
    private readonly record struct Style(double Weight, int Slant, int Width);

    /// <summary>What one call has learned about each file, as a file holds many faces.</summary>
    private sealed class Files
    {
        private readonly Dictionary<string, bool> _immutable = new(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> _openType = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Path, int Face, int Instance), FontVariation[]> _instances = new();

        public bool IsImmutable(string path)
        {
            if (!_immutable.TryGetValue(path, out var immutable)) _immutable[path] = immutable = FontFileRules.IsImmutable(path);
            return immutable;
        }

        public bool IsOpenType(string path)
        {
            if (!_openType.TryGetValue(path, out var openType)) _openType[path] = openType = FontFileRules.IsOpenType(path);
            return openType;
        }

        public FontVariation[] Instance(string path, int face, int instance)
        {
            if (instance == 0) return [];
            if (!_instances.TryGetValue((path, face, instance), out var values)) _instances[(path, face, instance)] = values = NamedInstances.Read(path, face, instance);
            return values;
        }
    }

    /// <summary>fontconfig's current configuration, brought up to date and counted while in use.</summary>
    private readonly struct Configuration : IDisposable
    {
        private Configuration(nint handle) => Handle = handle;

        public nint Handle { get; }

        /// <summary>
        /// The current configuration, loaded again first if a font folder or configuration file changed since it was
        /// loaded; throws if fontconfig can't load one.
        /// </summary>
        public static Configuration Current()
        {
            var config = Fontconfig.FcConfigReference(0);
            if (config != 0 && Fontconfig.FcConfigUptoDate(config) == 0)
            {
                Fontconfig.FcConfigDestroy(config);
                // If loading fails the old configuration stays current, which is taken.
                _ = Fontconfig.FcInitReinitialize();
                config = Fontconfig.FcConfigReference(0);
            }
            return config != 0 ? new Configuration(config) : throw new InvalidOperationException("fontconfig couldn't load its configuration.");
        }

        public void Dispose()
        {
            if (Handle != 0) Fontconfig.FcConfigDestroy(Handle);
        }
    }
}
