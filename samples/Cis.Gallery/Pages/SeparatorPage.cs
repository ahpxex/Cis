using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Separators: lines in the theme's border color between groups of things, across and down, and thicker.</summary>
public static class SeparatorPage
{
    public static void Build() =>
        Page(GalleryPage.Separator, () =>
        {
            Example("Across", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    Label("Account");
                    Separator();
                    Label("Privacy");
                    Separator(thickness: 2);
                    Label("Two points thick, for a stronger break.", style: LabelStyle.Secondary);
                }));
            Example("Down", () =>
                Flex(spacing: 12, alignItems: Alignment.Stretch, height: 32, content: () =>
                {
                    Button("Cut", style: ButtonStyle.Borderless);
                    Button("Copy", style: ButtonStyle.Borderless);
                    Separator(Orientation.Vertical);
                    Button("Bold", style: ButtonStyle.Borderless);
                    Button("Italic", style: ButtonStyle.Borderless);
                }));
            Keyboard(("Tab", "Passes separators by: they can't take the keyboard."));
            ScreenReader("A separator isn't read: it only shows where one group ends and the next begins. What it separates " +
                "should be told apart in words too (headings, group names), for those who don't see the line.");
        });
}
