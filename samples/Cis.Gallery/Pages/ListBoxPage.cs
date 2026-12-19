using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>List boxes: one item chosen and opened, several chosen at once, and a disabled list.</summary>
public static class ListBoxPage
{
    private static readonly string[] s_cities =
    [
        "Amsterdam", "Berlin", "Cairo", "Dakar", "Edinburgh", "Florence", "Geneva", "Havana", "Istanbul", "Jakarta", "Kyoto",
        "Lima", "Montreal", "Nairobi", "Oslo", "Prague", "Quito", "Reykjavik", "Seoul", "Tbilisi",
    ];

    private static readonly string[] s_countries =
    [
        "Argentina", "Brazil", "Canada", "Denmark", "Egypt", "Finland", "Greece", "Hungary", "India", "Japan", "Kenya", "Laos",
        "Mexico", "Norway", "Oman", "Peru",
    ];

    public static void Build() =>
        Page(GalleryPage.ListBox, () =>
        {
            Example("One chosen", () =>
            {
                var cities = new ReactiveList<string>(s_cities);
                var chosen = new Signal<string>("Berlin");
                var opened = new Signal<string>("");
                StackPanel(spacing: 10, content: () =>
                {
                    Card(padding: 4, height: 200, maxWidth: 320, horizontalAlignment: Alignment.Start, content: () =>
                        ListBox(cities, Row, selected: chosen, onActivate: city => opened.Value = city, rowHeight: 30, accessibilityLabel: "Cities"));
                    Note(() => opened.Value.Length > 0 ? $"Opened {opened.Value}." : $"{chosen.Value} chosen: double-click it, or press Enter, to open it.");
                });
            });
            Example("Several chosen", () =>
            {
                var countries = new ReactiveList<string>(s_countries);
                var chosen = new ReactiveList<string>(["Brazil", "Canada"]);
                StackPanel(spacing: 10, content: () =>
                {
                    Card(padding: 4, height: 200, maxWidth: 320, horizontalAlignment: Alignment.Start, content: () =>
                        ListBox(countries, Row, selection: chosen, multiple: true, rowHeight: 30, accessibilityLabel: "Countries to visit"));
                    Flex(wrap: true, spacing: 10, lineSpacing: 8, alignItems: Alignment.Center, content: () =>
                    {
                        Label(() => chosen.Count == 0 ? "No country chosen." : chosen.Count == 1 ? "1 country chosen." : $"{chosen.Count} countries chosen.");
                        // Items go from the list and from what is chosen together: the selection follows the items.
                        Button("Remove the chosen", enabled: Bind(() => chosen.Count > 0), onClick: () =>
                        {
                            foreach (var country in chosen.Peek().ToList()) countries.Remove(country);
                        });
                        Button("Start over", onClick: () => countries.Reset(s_countries));
                    });
                });
            });
            Example("Disabled", () =>
                Card(padding: 4, height: 100, maxWidth: 320, horizontalAlignment: Alignment.Start, content: () =>
                    ListBox(new ReactiveList<string>(["Ankara", "Brasília", "Canberra"]), Row, selected: new Signal<string>("Brasília"), rowHeight: 30, enabled: false,
                        accessibilityLabel: "Disabled cities")));
            Keyboard(
                ("Up, Down, Home, End", "Choose another item; Page Up and Page Down move a page at a time."),
                ("Shift with a move", "Chooses the run of items from the one chosen first (several at once)."),
                (UsesCtrl() ? "Ctrl with a move, then Space" : "⌘ with a move, then Space", "Move without choosing, then add or remove the item (several at once)."),
                (UsesCtrl() ? "Ctrl+A" : "⌘A", "Chooses every item (several at once)."),
                ("Enter, or a double-click", "Opens the item."));
            ScreenReader("A list box reads as a list of its name with how many items it has; each row reads as a list item, " +
                "chosen ones as selected. Only the rows in view are made, as the long list's are.");
        });

    private static void Row(IReadOnlySignal<string> city) => Label(() => city.Value, margin: new Thickness(10, 0), verticalAlignment: Alignment.Center);
}
