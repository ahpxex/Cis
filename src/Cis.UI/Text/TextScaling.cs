namespace Cis.UI;

/// <summary>
/// How text is set larger for the user's text size (<see cref="Window.TextScale"/>): the size a font size shows at.
/// Labels and text boxes apply it to their size themselves (<see cref="Element.ScaleFontSize"/>); what an app sets
/// otherwise (a <c>FlowSettings.Size</c> for a document it lays out) applies it with <see cref="Window.ScaleFontSize"/>.
/// </summary>
/// <remarks>
/// <para>
/// Smaller text grows more than larger text, as WinUI scales it, so that the user's larger text makes body text and
/// captions readable without blowing headings up out of their places: a size <c>s</c> grows by
/// <c>max(18 − e·ln s, 0)·(f − 1)</c> at a text scale <c>f</c> (WinUI's <c>TextFormatting::GetScaledFontSize</c>, with
/// <c>s</c> taken as at least 1 there). At 1.5, the default 13-point text shows at about 18.5 points and a 20-point
/// title at about 24.9; text of about 750 points or more doesn't grow. Windows, whose Text size setting it is,
/// follows the same rule in its own apps, so Cis's text grows as theirs does.
/// </para>
/// <para>
/// A scale below 1 (a system that lets the user ask for smaller text than standard) sets every size smaller in
/// proportion: the rule above is made for growing, and shrinking by it would take small text below what it is worth
/// showing. At exactly 1 every size is its own, so text shows as it did before the setting existed.
/// </para>
/// </remarks>
public static class TextScaling
{
    /// <summary>
    /// The size text of <paramref name="fontSize"/> logical units shows at when the user asks for text
    /// <paramref name="textScale"/> times its standard size.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A font size or a text scale not positive and finite.</exception>
    public static float Apply(float fontSize, float textScale)
    {
        if (!(fontSize > 0 && float.IsFinite(fontSize))) throw new ArgumentOutOfRangeException(nameof(fontSize), fontSize, "A font size is positive and finite.");
        if (!(textScale > 0 && float.IsFinite(textScale))) throw new ArgumentOutOfRangeException(nameof(textScale), textScale, "A text scale is positive and finite.");
        if (textScale == 1) return fontSize;
        if (textScale < 1) return fontSize * textScale;
        return fontSize + (MathF.Max(18 - (MathF.E * MathF.Log(MathF.Max(fontSize, 1))), 0) * (textScale - 1));
    }
}
