using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Check boxes: a list ticked off, the round style, switches, and disabled ones.</summary>
public static class CheckBoxPage
{
    public static void Build() =>
        Page(GalleryPage.CheckBox, () =>
        {
            Example("Check boxes", () =>
            {
                var milk = new Signal<bool>(true);
                var eggs = new Signal<bool>(false);
                var bread = new Signal<bool>(false);
                StackPanel(spacing: 10, content: () =>
                {
                    CheckBox(milk, text: "Milk");
                    CheckBox(eggs, text: "Eggs");
                    CheckBox(bread, text: "Bread");
                    CheckBox(true, text: "Disabled, ticked", enabled: false);
                    Label(() =>
                    {
                        var ticked = (milk.Value ? 1 : 0) + (eggs.Value ? 1 : 0) + (bread.Value ? 1 : 0);
                        return ticked == 0 ? "Nothing on the list." : $"{ticked} of 3 on the list.";
                    });
                });
            });
            Example("Round", () =>
                // The round style: a reminder's circle, ticked off when done.
                StackPanel(spacing: 10, content: () =>
                {
                    CheckBox(true, text: "Book the flights", style: CheckBoxStyle.Round);
                    CheckBox(false, text: "Renew the passport", style: CheckBoxStyle.Round);
                }));
            Example("Switches", () =>
            {
                var wifi = new Signal<bool>(true);
                var bluetooth = new Signal<bool>(false);
                // As wide as the longest words: each switch stretches across the column, its words at the start and the
                // switch at the end, so the switches line up.
                StackPanel(spacing: 10, horizontalAlignment: Alignment.Start, content: () =>
                {
                    CheckBox(wifi, text: "Wi-Fi", style: CheckBoxStyle.Switch);
                    CheckBox(bluetooth, text: "Bluetooth", style: CheckBoxStyle.Switch);
                    CheckBox(true, text: "Location services", style: CheckBoxStyle.Switch, enabled: false);
                });
            });
            Keyboard(("Tab", "Moves to the next check box or switch."), ("Space or Enter", "Ticks or clears it; turns a switch on or off."));
            ScreenReader("A check box reads as a check box, named by its words, and as ticked or not; a switch reads as a switch, " +
                "on or off. VoiceOver's press changes either. A disabled one reads as dimmed.",
                windows: "A check box reads as a check box, named by its words, checked or not; a switch reads as " +
                    "a toggle switch, on or off. Narrator's primary action changes either. A disabled one reads as " +
                    "unavailable.",
                linux: "A check box reads as a check box, named by its words, checked or not; a switch reads as a toggle " +
                    "button, pressed or not. The toggle action changes either. A disabled one reads as grayed.");
        });
}
