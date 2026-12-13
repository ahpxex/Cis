using Cis.Graphics;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Cards: content on the theme's surface, side by side, with a shadow, and with padding and corners of its own.</summary>
public static class CardPage
{
    public static void Build() =>
        Page(GalleryPage.Card, () =>
        {
            Example("Side by side", () =>
                // Rows of cards whose height comes from their content: a title held to two lines, so the cards line up.
                Flex(wrap: true, spacing: 12, lineSpacing: 12, content: () =>
                {
                    foreach (var (title, by, minutes) in new[]
                    {
                        ("A short history of nearly everything", "Bill Bryson", 41),
                        ("Gödel, Escher, Bach", "Douglas Hofstadter", 63),
                        ("The design of everyday things", "Don Norman", 18),
                    })
                    {
                        Card(width: 180, content: () =>
                            StackPanel(spacing: 6, content: () =>
                            {
                                Label(title, fontWeight: 600, maxLines: 2, minLines: 2);
                                Label(by, style: LabelStyle.Secondary, maxLines: 1);
                                Badge($"{minutes} min left", style: BadgeStyle.Accent, horizontalAlignment: Alignment.Start);
                            }));
                    }
                }));
            Example("Its own look", () =>
                Variants(() =>
                {
                    Variant("The theme's", () => Card(width: 150, content: () => Label("Surface, border, corners")));
                    Variant("Raised, with a shadow", () => Card(width: 150, shadow: new BoxShadow(Color.FromRgba(0, 0, 0, 40), 0, 4, 14),
                        content: () => Label("A shadow outside it")));
                    Variant("Its own padding and corners", () => Card(width: 150, padding: 8, cornerRadius: 4,
                        content: () => Label("Tighter", wrapping: TextWrapping.Wrap)));
                }));
            Keyboard(("Tab", "Passes cards by: what they hold takes the keyboard."));
            ScreenReader("A card isn't read itself: what it holds is, in order. Give one that stands for a single thing (a " +
                "book) a name and the group role, and it reads as a group of that name.");
        });
}
