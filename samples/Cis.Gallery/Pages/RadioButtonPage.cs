using Cis.Reactive;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Radio buttons: one of a set chosen, with the keyboard moving through it, and a disabled choice.</summary>
public static class RadioButtonPage
{
    private enum Delivery
    {
        Standard,
        Express,
        Pickup,
        Drone,
    }

    public static void Build() =>
        Page(GalleryPage.RadioButton, () =>
        {
            Example("One of a set", () =>
            {
                var delivery = new Signal<Delivery>(Delivery.Standard);
                StackPanel(spacing: 10, content: () =>
                {
                    RadioButton(delivery, Delivery.Standard, text: "Standard delivery");
                    RadioButton(delivery, Delivery.Express, text: "Express delivery");
                    RadioButton(delivery, Delivery.Pickup, text: "Pick up in store");
                    RadioButton(delivery, Delivery.Drone, text: "By drone (not in your area)", enabled: false);
                    Label(() => delivery.Value switch
                    {
                        Delivery.Express => "Arrives tomorrow.",
                        Delivery.Pickup => "Ready in two hours.",
                        _ => "Arrives in three to five days.",
                    });
                });
            });
            Keyboard(
                ("Tab", "Moves into the set, to its chosen button, and on out of it: the set is one stop."),
                ("Arrow keys", "Move to the next or previous button and choose it, skipping disabled ones."),
                ("Space", "Chooses the button with the keyboard."));
            ScreenReader("A radio button reads as a radio button, named by its words, and as chosen or not; VoiceOver's press " +
                "chooses it. The buttons bound to one value are a set: choosing one clears the others.",
                windows: "A radio button reads as a radio button, named by its words, selected or not; Narrator's " +
                    "primary action selects it. The buttons bound to one value are a set: choosing one clears the " +
                    "others.",
                linux: "A radio button reads as a radio button, named by its words, selected or not; its click action " +
                    "chooses it. The buttons bound to one value are a set: choosing one clears the others.");
        });
}
