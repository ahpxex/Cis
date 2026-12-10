using Cis.Text;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Text set by the framework: sizes and weights, scripts that run right to left, emoji, and wrapping.</summary>
public static class TextPage
{
    private const string Sample =
        "Cis lays out paragraphs itself: bidirectional text such as עברית and " +
        "العربية (١٢٣), 中文排版、" +
        "日本語の文章、한국어, emoji 😀👍🏽 " +
        "👩‍💻, and fallback from the system's cascade. Resize the window to see it break " +
        "into other lines.";

    public static void Build() =>
        Page("Text", "Labels in any script, shaped, laid out and drawn by Cis itself.", () =>
        {
            Section("Sizes and weights", () =>
                StackPanel(spacing: 8, content: () =>
                {
                    Label("Display text", fontSize: 28, fontWeight: 700);
                    Label("A heading", fontSize: 20, fontWeight: 650);
                    Label("Body text, in the theme's font and size.");
                    Label("Medium weight for emphasis", fontWeight: 550);
                    Caption(() => Label("Secondary text, in the theme's secondary color, for captions and hints.", fontSize: 12));
                }));
            Section("Every script", () => Label(Sample));
            Section("Wrapping", () =>
                StackPanel(spacing: 8, content: () =>
                {
                    Label("A label wraps at the width it is given, breaking lines where the text allows: between words, " +
                        "and between the characters of Chinese and Japanese.");
                    // Shown cut off by the card on purpose, so the layout audit is told it may run past its label.
                    Label("A label that doesn't wrap stays on one line, and the card cuts it off at its edge rather than breaking it.",
                        wrapping: TextWrapping.NoWrap, mayOverflow: true);
                    Label("Centered lines sit in the middle of the width.", textAlignment: TextAlignment.Center);
                }));
        });
}
