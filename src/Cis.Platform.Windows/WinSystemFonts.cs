namespace Cis.Platform.Windows;

/// <summary>The installed fonts, as DirectWrite's system font set lists them (roadmap 2.2's second step).</summary>
internal sealed class WinSystemFonts : ISystemFonts
{
    public IReadOnlyList<SystemFont> GetFonts() => [];

    public IReadOnlyList<SystemFont> GetFamily(string familyName) => [];

    public SystemFont? GetInterfaceFont() => null;

    public IReadOnlyList<SystemFont> GetFallbackFonts(SystemFont font, string language) => [];
}
