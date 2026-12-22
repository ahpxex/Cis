using System.Globalization;
using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Font pickers: a family from the installed fonts, a style it has, and a size, and the app's font panel.</summary>
public static class FontPickerPage
{
    // Families one of which most systems have, for the picker to start on.
    private static readonly string[] s_familiar = ["Helvetica Neue", "Segoe UI", "Noto Sans", "DejaVu Sans"];

    public static void Build() =>
        Page(GalleryPage.FontPicker, () =>
        {
            var window = UseWindow();
            var start = new FontChoice(Familiar(window), 400, false, 17);
            Example("Picking a font", () =>
            {
                var font = new Signal<FontChoice>(start);
                StackPanel(spacing: 10, content: () =>
                {
                    FontPicker(font, accessibilityLabel: "Heading font", maxWidth: 360, horizontalAlignment: Alignment.Start);
                    Note(() => Describe(font.Value));
                });
            });
            Example("In the font panel", () =>
            {
                var font = new Signal<FontChoice>(start with { Weight = 700 });
                StackPanel(spacing: 10, content: () =>
                {
                    Flex(spacing: 12, alignItems: Alignment.Center, content: () =>
                    {
                        Label(() => Describe(font.Value), maxLines: 1, shrink: 1);
                        Button("Show Fonts", onClick: () => window.Application?.ShowFontPanel(font));
                    });
                    Note("The app's one font panel, beside its windows: the system's on a Mac, and where the system has none " +
                        "(Windows, Linux) a font picker over the app's installed fonts in a window of the app's own.");
                });
            });
            Keyboard(
                ("Tab", "Moves through the parts: the search box, the families, the style, the size."),
                ("Typing", "In the search box, lists the families whose names have what is typed; Escape clears it."),
                ("Up, Down", "In the families, chooses the one above or below; in the size, a point more or less."),
                ("Space, Return, Down", "On the style, opens its menu of the weights and slants the family has."),
                ("Return", "In the size, takes the size typed."));
            ScreenReader("A font picker reads as a group of its name, its value the font in words (“Georgia Bold, 17 points”). " +
                "It holds a search field, a list of the families (only the rows in view are made), a pop-up button of the styles, " +
                "the size as a text field that VoiceOver's increment and decrement step, and the preview line as a group.",
                windows: "A font picker reads as a group of its name, its value the font in words (“Georgia Bold, 17 points”). " +
                    "It holds a search box, a list of the families (only the rows in view are made), a combo box of the styles, " +
                    "the size as an edit field that the arrow keys step, and the preview line as a group.",
                linux: "A font picker reads as a panel of its name, its value the font in words (“Georgia Bold, 17 points”). " +
                    "It holds a text entry for searching, a list of the families (only the rows in view are made), a combo box of " +
                    "the styles, the size as a spin button, and the preview line as a panel.");
        });

    /// <summary>A family the app has installed that most systems do, else none (the picker then chooses nothing).</summary>
    private static string Familiar(Window window)
    {
        if (window.Application is not { } app) return "";
        foreach (var family in s_familiar)
        {
            if (app.Fonts.GetFamily(family).Count > 0) return family;
        }
        return "";
    }

    private static string Describe(FontChoice font) => font.Family.Length == 0
        ? "No font chosen."
        : string.Create(CultureInfo.CurrentCulture, $"{font.Family}, weight {font.Weight}{(font.Italic ? ", italic" : "")}, {font.Size:0.#} points.");
}
