using Cis.Graphics;

namespace Cis.Text;

/// <summary>
/// What text asks of its font: the families to look in, in order of preference, and the style to choose within a
/// family, in CSS's terms (<c>font-family</c>, <c>font-weight</c>, <c>font-width</c>, <c>font-style</c>,
/// <c>font-optical-sizing</c> and <c>font-variation-settings</c>). Immutable; equal descriptions choose the same faces.
/// </summary>
public sealed class FontDescription : IEquatable<FontDescription>
{
    /// <summary>The angle CSS gives <c>oblique</c> without one.</summary>
    public const float DefaultObliqueAngle = 14f;

    private readonly string[] _families;
    private readonly FontVariation[] _variations;

    /// <param name="families">
    /// Family names, tried in order; when none of them is installed (or none is given), the font source's default.
    /// </param>
    /// <param name="weight">From 1 to 1000: 400 is regular, 700 bold.</param>
    /// <param name="width">A percentage of the normal width: 100 is normal, 75 condensed, 125 expanded.</param>
    /// <param name="style">Upright, italic, or oblique at <paramref name="obliqueAngle"/>.</param>
    /// <param name="obliqueAngle">
    /// For <see cref="FontStyle.Oblique"/>, the slant in degrees, clockwise (leaning right) when positive, from -90 to
    /// 90; <see cref="DefaultObliqueAngle"/> when not given.
    /// </param>
    /// <param name="opticalSizing">Whether a font's optical size axis (<c>opsz</c>) follows the size the text is set at.</param>
    /// <param name="variations">
    /// Axis values set directly, which take precedence over those matching sets (including <c>opsz</c>); for a tag given
    /// twice, the last wins.
    /// </param>
    public FontDescription(IReadOnlyList<string>? families = null, float weight = 400, float width = 100,
        FontStyle style = FontStyle.Normal, float? obliqueAngle = null, bool opticalSizing = true,
        IReadOnlyList<FontVariation>? variations = null)
    {
        if (!(weight is >= 1 and <= 1000)) throw new ArgumentOutOfRangeException(nameof(weight), weight, "A weight runs from 1 to 1000.");
        if (!(width > 0) || !float.IsFinite(width)) throw new ArgumentOutOfRangeException(nameof(width), width, "A width is a positive percentage.");
        if (style is < FontStyle.Normal or > FontStyle.Oblique) throw new ArgumentOutOfRangeException(nameof(style), style, null);
        var angle = obliqueAngle ?? DefaultObliqueAngle;
        if (!(angle is >= -90 and <= 90)) throw new ArgumentOutOfRangeException(nameof(obliqueAngle), angle, "An oblique angle runs from -90 to 90 degrees.");
        _families = families is null ? [] : [.. families];
        foreach (var family in _families) ArgumentException.ThrowIfNullOrWhiteSpace(family, nameof(families));
        _variations = variations is null ? [] : [.. variations];
        foreach (var variation in _variations)
        {
            if (variation.Tag is not { Length: 4 } || !float.IsFinite(variation.Value))
            {
                throw new ArgumentException($"{variation} isn't a four-character tag with a finite value.", nameof(variations));
            }
        }
        Weight = weight;
        Width = width;
        Style = style;
        ObliqueAngle = style == FontStyle.Oblique ? angle : DefaultObliqueAngle;
        OpticalSizing = opticalSizing;
    }

    /// <summary>The regular style of the font source's default family.</summary>
    public static FontDescription Default { get; } = new();

    public IReadOnlyList<string> Families => _families;

    public float Weight { get; }

    public float Width { get; }

    public FontStyle Style { get; }

    /// <summary>The slant asked for with <see cref="FontStyle.Oblique"/>, in degrees; <see cref="DefaultObliqueAngle"/> otherwise.</summary>
    public float ObliqueAngle { get; }

    public bool OpticalSizing { get; }

    public IReadOnlyList<FontVariation> Variations => _variations;

    public bool Equals(FontDescription? other) =>
        other is not null && (ReferenceEquals(this, other) ||
            (Weight == other.Weight && Width == other.Width && Style == other.Style && ObliqueAngle == other.ObliqueAngle &&
             OpticalSizing == other.OpticalSizing && _families.AsSpan().SequenceEqual(other._families) &&
             _variations.AsSpan().SequenceEqual(other._variations)));

    public override bool Equals(object? obj) => Equals(obj as FontDescription);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Weight);
        hash.Add(Width);
        hash.Add(Style);
        hash.Add(ObliqueAngle);
        hash.Add(OpticalSizing);
        foreach (var family in _families) hash.Add(family, StringComparer.Ordinal);
        foreach (var variation in _variations) hash.Add(variation);
        return hash.ToHashCode();
    }

    public override string ToString() =>
        $"{(_families.Length == 0 ? "(default)" : string.Join(", ", _families))} {Weight} {Width}% {(Style == FontStyle.Oblique ? $"oblique {ObliqueAngle}°" : Style.ToString())}";
}
