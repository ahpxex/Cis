using Cis.Reactive;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Combo boxes: one of a list chosen from a menu, with a placeholder before a choice, marked invalid, and disabled.</summary>
public static class ComboBoxPage
{
    private static readonly string[] s_sizes = ["Small", "Medium", "Large", "Extra large"];
    private static readonly string[] s_roasts = ["Light", "Medium", "Dark", "Espresso"];
    private static readonly string[] s_blends = ["House blend"];
    private static readonly string[] s_countries = ["Canada", "France", "Japan", "Kenya"];

    public static void Build() =>
        Page(GalleryPage.ComboBox, () =>
        {
            Example("Choosing", () =>
            {
                var size = new Signal<string>("Medium");
                var roast = new Signal<string>("");
                StackPanel(spacing: 10, content: () =>
                {
                    Flex(wrap: true, spacing: 8, lineSpacing: 8, content: () =>
                    {
                        ComboBox(size, s_sizes, accessibilityLabel: "Cup size");
                        // Nothing chosen to begin with: the placeholder shows until a roast is.
                        ComboBox(roast, s_roasts, placeholder: "Choose a roast", accessibilityLabel: "Roast");
                    });
                    Label(() => roast.Value.Length == 0
                        ? "Open a list with a click, or with Space or the arrows once Tab gives it focus."
                        : $"A {size.Value.ToLowerInvariant()} cup of {roast.Value.ToLowerInvariant()} roast.");
                });
            });
            Example("States", () =>
            {
                var country = new Signal<string>("");
                Variants(() =>
                {
                    // Invalid until a country is chosen, as a form marks a field it can't send.
                    Variant("Invalid until chosen", () => ComboBox(country, s_countries, placeholder: "Country",
                        invalid: Bind(() => country.Value.Length == 0), accessibilityLabel: "Country"));
                    Variant("Disabled", () => ComboBox(new Signal<string>("House blend"), s_blends, enabled: false, accessibilityLabel: "Blend"));
                });
            });
            Keyboard(
                ("Space, Enter or arrows", "Open the list, with the choice made, or the first, highlighted."),
                ("Arrow keys, Home, End", "Move through the open list."),
                ("A letter", "Jumps to the next choice starting with it."),
                ("Enter", "Chooses and closes the list; the keyboard goes back to the box."),
                ("Escape", "Closes the list without choosing."));
            ScreenReader("A combo box reads as a pop-up button of its name, its value the choice made. Its open list reads as a " +
                "menu of menu items, the choice made ticked.");
        });
}
