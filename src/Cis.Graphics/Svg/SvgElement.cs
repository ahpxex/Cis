namespace Cis.Graphics.Svg;

/// <summary>An element of an SVG file as it was written: its name, attributes and children, before anything is made of them.</summary>
internal sealed class SvgElement(string name, SvgElement? parent)
{
    private readonly List<(string Name, string Value)> _attributes = [];

    /// <summary>The name without its prefix; empty for an element of another namespace, which draws nothing.</summary>
    public string Name { get; } = name;

    public SvgElement? Parent { get; } = parent;

    public List<SvgElement> Children { get; } = [];

    /// <summary>The attributes in the order they were written; one of another namespace isn't here, but for <c>href</c>.</summary>
    public IReadOnlyList<(string Name, string Value)> Attributes => _attributes;

    /// <summary>The text directly inside, for the elements that are read for it (a style sheet, the title); else empty.</summary>
    public string Text { get; set; } = "";

    /// <summary>The value of an attribute; null if it has none of the name.</summary>
    public string? this[string name]
    {
        get
        {
            foreach (var (attribute, value) in _attributes)
            {
                if (attribute == name) return value;
            }
            return null;
        }
    }

    public void Add(string name, string value) => _attributes.Add((name, value));
}
