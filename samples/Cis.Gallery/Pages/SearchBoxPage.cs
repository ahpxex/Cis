using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Search boxes: finding as the user types, a search run with Enter, a larger box, and a disabled one.</summary>
public static class SearchBoxPage
{
    private static readonly string[] s_fruit =
    [
        "Apple", "Apricot", "Banana", "Blackberry", "Blueberry", "Cherry", "Fig", "Grape", "Lemon", "Lime", "Mango", "Melon",
        "Orange", "Peach", "Pear", "Plum", "Raspberry", "Strawberry",
    ];

    public static void Build() =>
        Page(GalleryPage.SearchBox, () =>
        {
            Example("Finding as you type", () =>
            {
                var query = new Signal<string>("");
                StackPanel(spacing: 10, content: () =>
                {
                    SearchBox(query, placeholder: "Find fruit", maxWidth: 320, horizontalAlignment: Alignment.Start, accessibilityLabel: "Find fruit");
                    Note(() =>
                    {
                        var found = s_fruit.Where(f => f.Contains(query.Value.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                        return found.Count == 0 ? $"No fruit has “{query.Value.Trim()}” in it." :
                            found.Count == s_fruit.Length ? $"All {found.Count}: {string.Join(", ", found)}." :
                            $"{found.Count} found: {string.Join(", ", found)}.";
                    });
                });
            });
            Example("Searching with Enter", () =>
            {
                var query = new Signal<string>("");
                var searched = new Signal<string>("");
                StackPanel(spacing: 10, content: () =>
                {
                    // A search that costs something (a server's) runs when the user asks, not at every key.
                    SearchBox(query, placeholder: "Search the library", maxWidth: 320, horizontalAlignment: Alignment.Start,
                        onSubmit: () => searched.Value = query.Peek().Trim(), accessibilityLabel: "Search the library");
                    Note(() => searched.Value.Length == 0 ? "Type, then press Enter to search." : $"Searched the library for “{searched.Value}”.");
                });
            });
            Example("Sizes and states", () =>
                Variants(() =>
                {
                    Variant("Larger, for a page of results", () => SearchBox("", placeholder: "Search", fontSize: 17, width: 240, accessibilityLabel: "Larger search"));
                    Variant("Disabled", () => SearchBox("", placeholder: "Search", width: 180, enabled: false, accessibilityLabel: "Disabled search"));
                }));
            Keyboard(
                ("Typing", "Finds as it goes; the clear button appears once there is text."),
                ("Enter", "Runs the search, for a search that waits to be asked."),
                ("Escape", "Clears the text; with none, it goes on to close what the box is in (a dialog, a pop-over)."),
                ("Tab", "Moves on past the clear button, which is for the pointer."));
            ScreenReader("A search box reads as a text field of its name, with “Search” or its placeholder as its hint; its " +
                "clear button reads as a button named Clear.");
        });
}
