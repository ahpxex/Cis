using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Toggle buttons: buttons that stay pressed, alone and in a row of formatting buttons, and disabled.</summary>
public static class ToggleButtonPage
{
    public static void Build() =>
        Page(GalleryPage.ToggleButton, () =>
        {
            Example("Staying pressed", () =>
            {
                var bold = new Signal<bool>(true);
                var italic = new Signal<bool>(false);
                var underline = new Signal<bool>(false);
                StackPanel(spacing: 10, content: () =>
                {
                    Flex(wrap: true, spacing: 6, lineSpacing: 6, content: () =>
                    {
                        ToggleButton(bold, text: "Bold");
                        ToggleButton(italic, text: "Italic");
                        ToggleButton(underline, text: "Underline");
                    });
                    Note(() =>
                    {
                        var on = new List<string>(3);
                        if (bold.Value) on.Add("bold");
                        if (italic.Value) on.Add("italic");
                        if (underline.Value) on.Add("underlined");
                        return on.Count == 0 ? "Plain text." : $"Text set {string.Join(", ", on)}.";
                    });
                });
            });
            Example("States", () =>
                Variants(() =>
                {
                    Variant("Off", () => ToggleButton(false, text: "Mute"));
                    Variant("On", () => ToggleButton(true, text: "Mute"));
                    Variant("Disabled, on", () => ToggleButton(true, text: "Mute", enabled: false));
                    Variant("Only an icon", () => ToggleButton(false, accessibilityLabel: "Show the sidebar", toolTip: "Show the sidebar",
                        content: () => Icon(Icons.Sidebar)));
                }));
            Keyboard(("Tab", "Moves to the next button."), ("Space or Enter", "Presses it in, or lets it out."));
            ScreenReader("A toggle button reads as a toggle button, named by its words, its value whether it is pressed in; " +
                "VoiceOver's press toggles it. Pressed in, it is drawn held down and its words take the accent color.",
                windows: "A toggle button reads as a button, named by its words, on or off as it is pressed in or " +
                    "not; Narrator's primary action toggles it. Pressed in, it is drawn held down and its words " +
                    "take the accent color.",
                linux: "A toggle button reads as a toggle button, named by its words, pressed or not; its toggle action " +
                    "toggles it. Pressed in, it is drawn held down and its words take the accent color.");
        });
}
