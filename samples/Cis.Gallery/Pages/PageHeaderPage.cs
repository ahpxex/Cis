using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Page headers: a page's bold title, what it is for under it, and the page's actions at its end.</summary>
public static class PageHeaderPage
{
    public static void Build() =>
        Page(GalleryPage.PageHeader, () =>
        {
            Example("Title and subtitle", () =>
                // Every page of this gallery starts with one.
                PageHeader("Photos", "2,481 photos and 37 videos"));
            Example("With actions", () =>
                // What the header holds goes at its end, after the title.
                PageHeader("Library", "12 books", content: () =>
                {
                    Button("Import");
                    Button("Add a book", style: ButtonStyle.Accent);
                }));
            Example("Title only", () => PageHeader("Downloads"));
            Keyboard(("Tab", "Passes the title by, stopping at the header's actions."));
            ScreenReader("The title and subtitle are read as text, then the actions.");
        });
}
