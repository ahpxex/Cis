using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// The system's installed fonts as a source of fonts for text: its families, its interface font as the default, and
/// its fallback lists (on macOS, CoreText's cascade), each face located by its file and PostScript name.
/// </summary>
/// <remarks>
/// Files on the system's read-only volume are mapped rather than read (see <see cref="SystemFont.IsImmutable"/>). A
/// font the system didn't list, held in memory, falls back on what the interface font does.
/// </remarks>
public sealed class SystemFontSource : IFontSource
{
    private readonly ISystemFonts _fonts;

    public SystemFontSource(ISystemFonts fonts)
    {
        ArgumentNullException.ThrowIfNull(fonts);
        _fonts = fonts;
    }

    public IReadOnlyList<FontLocation> GetFamily(string familyName)
    {
        ArgumentNullException.ThrowIfNull(familyName);
        return Locations(_fonts.GetFamily(familyName));
    }

    /// <summary>The families of the installed faces, each once (compared without case), as the system names them.</summary>
    public IReadOnlyList<string> GetFamilyNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var families = new List<string>();
        foreach (var font in _fonts.GetFonts())
        {
            if (font.FamilyName.Length > 0 && names.Add(font.FamilyName)) families.Add(font.FamilyName);
        }
        return families;
    }

    public FontLocation? GetDefault() => _fonts.GetInterfaceFont() is { } font ? Location(font) : null;

    public IReadOnlyList<FontLocation> GetFallback(FontLocation font, string language)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(language);
        var system = font.Path is { } path
            ? new SystemFont(path, font.PostScriptName, font.FamilyName, isImmutable: font.CanMap)
            : _fonts.GetInterfaceFont();
        return system is null ? [] : Locations(_fonts.GetFallbackFonts(system, language));
    }

    private static FontLocation Location(SystemFont font) =>
        new(font.Path, font.PostScriptName, font.FamilyName, font.IsImmutable);

    private static FontLocation[] Locations(IReadOnlyList<SystemFont> fonts)
    {
        var locations = new FontLocation[fonts.Count];
        for (var i = 0; i < locations.Length; i++) locations[i] = Location(fonts[i]);
        return locations;
    }
}
