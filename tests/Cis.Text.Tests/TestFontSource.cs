namespace Cis.Text.Tests;

/// <summary>A source of the fonts a test lists, which records what it is asked.</summary>
internal sealed class TestFontSource : IFontSource
{
    private readonly Dictionary<string, FontLocation[]> _families = new(StringComparer.OrdinalIgnoreCase);

    public FontLocation? Default { get; set; }

    public List<FontLocation> Fallback { get; } = [];

    public List<string> Calls { get; } = [];

    public void Add(string family, FontLocation[] faces) => _families[family] = faces;

    public IReadOnlyList<FontLocation> GetFamily(string familyName)
    {
        Record($"family {familyName}");
        return _families.TryGetValue(familyName, out var faces) ? faces : [];
    }

    public IReadOnlyList<string> GetFamilyNames()
    {
        Record("family names");
        return [.. _families.Keys];
    }

    public FontLocation? GetDefault()
    {
        Record("default");
        return Default;
    }

    public IReadOnlyList<FontLocation> GetFallback(FontLocation font, string language)
    {
        Record($"fallback {font.PostScriptName} {language}");
        return Fallback;
    }

    private void Record(string call)
    {
        lock (Calls) Calls.Add(call);
    }
}
