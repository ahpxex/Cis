using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Key-value lists: facts in two columns, keys in the secondary color, values lined up, long values wrapping.</summary>
public static class KeyValueListPage
{
    public static void Build() =>
        Page(GalleryPage.KeyValueList, () =>
        {
            Example("Facts", () =>
                // The keys' column is as wide as the widest key, up to two fifths of the list: the values line up.
                KeyValueList(content: () =>
                {
                    KeyValue("Title", "The left hand of darkness");
                    KeyValue("Author", "Ursula K. Le Guin");
                    KeyValue("Published", "1969");
                    KeyValue("Language", "English");
                    KeyValue("Summary", "An envoy is sent to a world whose people are neither men nor women, and must win the trust of " +
                        "two nations wary of strangers: a long value wraps in its column.");
                }));
            Example("Spacing", () =>
                Card(padding: 12, content: () =>
                    KeyValueList(rowSpacing: 4, columnSpacing: 24, content: () =>
                    {
                        KeyValue("Size", "2.4 MB");
                        KeyValue("Kind", "PNG image");
                        KeyValue("Modified", "Yesterday");
                    })));
            Keyboard(("Tab", "Passes the list by: it can't take the keyboard."));
            ScreenReader("Each key is read, then its value, row by row.");
        });
}
