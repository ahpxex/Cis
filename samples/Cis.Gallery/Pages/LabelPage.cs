using Cis.Text;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Labels: sizes and weights (growing with the user's text size), the secondary style, scripts that run right to left, emoji, wrapping and lines kept to a count.</summary>
public static class LabelPage
{
    private const string Sample =
        "Cis lays out paragraphs itself: bidirectional text such as עברית and " +
        "العربية (١٢٣), 中文排版、" +
        "日本語の文章、한국어, emoji 😀👍🏽 " +
        "👩‍💻, and fallback from the system's cascade. Resize the window to see it break " +
        "into other lines.";

    public static void Build() =>
        Page(GalleryPage.Label, () =>
        {
            Example("Sizes and weights", () =>
                StackPanel(spacing: 8, content: () =>
                {
                    Label("Display text", fontSize: 28, fontWeight: 700);
                    Label("A heading", fontSize: 20, fontWeight: 650);
                    Label("Body text, in the theme's font and size.");
                    Label("Medium weight for emphasis", fontWeight: 550);
                    Label("Secondary text, in the theme's secondary color, for captions and hints.", fontSize: 12, style: LabelStyle.Secondary);
                    Label("Disabled text is dimmed, as the controls' is.", enabled: false);
                    Note("Every size grows with the user's text size (Windows' Text size setting), small text more than large, " +
                        "and what holds the text makes room; scalesText: false keeps the sizes given, for text that is part of a drawing.");
                }));
            Example("Every script", () => Label(Sample));
            Example("Wrapping", () =>
                StackPanel(spacing: 8, content: () =>
                {
                    Label("A label wraps at the width it is given, breaking lines where the text allows: between words, " +
                        "and between the characters of Chinese and Japanese.");
                    // Shown cut off by the card on purpose, so the layout audit is told it may run past its label.
                    Label("A label that doesn't wrap stays on one line, and the card cuts it off at its edge rather than breaking it.",
                        wrapping: TextWrapping.NoWrap, mayOverflow: true);
                    Label("Centered lines sit in the middle of the width.", textAlignment: TextAlignment.Center);
                }));
            Example("Lines kept to a count", () =>
                StackPanel(spacing: 8, content: () =>
                {
                    Label("A label given at most two lines ends the second in an ellipsis when its text needs more, as a title " +
                        "in a grid of books does; the whole text is still its name for a screen reader.", maxLines: 2);
                    Note("Given a least count of lines (minLines:), a label keeps their room even with less text, so cards in a row line up.");
                }));
            Keyboard(("Tab", "Passes labels by: they can't take the keyboard."));
            ScreenReader("A label reads as static text, its words its name. A label with no text isn't read at all, so an empty " +
                "one doesn't leave a blank stop. Text cut short by an ellipsis is still read whole.");
        });
}
