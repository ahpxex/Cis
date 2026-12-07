namespace Cis.Graphics;

/// <summary>A value for one axis of a variable font, in user-space units (e.g. weight 100 to 900).</summary>
/// <param name="Tag">The four-character axis tag, such as <c>wght</c>, <c>wdth</c>, <c>opsz</c>.</param>
public readonly record struct FontVariation(string Tag, float Value);
