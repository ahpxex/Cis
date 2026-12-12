using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// Buttons, check boxes, radio buttons, combo boxes and switches: pressed with the pointer or the keyboard, and their
/// states.
/// </summary>
public static class ButtonsPage
{
    public static void Build() =>
        Page("Buttons", "Controls pressed with the pointer, or with Space and Enter once Tab gives them focus.", () =>
        {
            Section("Buttons", Buttons);
            Section("Check boxes", CheckBoxes);
            Section("Radio buttons", RadioButtons);
            Section("Combo boxes", ComboBoxes);
            Section("Switches", Switches);
        });

    private static readonly string[] s_sizes = ["Small", "Medium", "Large", "Extra large"];
    private static readonly string[] s_roasts = ["Light", "Medium", "Dark", "Espresso"];
    private static readonly string[] s_blends = ["House blend"];

    private enum Delivery
    {
        Standard,
        Express,
        Pickup,
    }

    private static void Buttons()
    {
        var clicks = new Signal<int>(0);
        StackPanel(spacing: 10, content: () =>
        {
            // On as many lines as the width needs.
            Flex(wrap: true, spacing: 8, lineSpacing: 8, content: () =>
            {
                Button("Click me", onClick: () => clicks.Value++);
                Button("Accent", style: ButtonStyle.Accent, onClick: () => clicks.Value += 10);
                Button("Disabled", enabled: false);
                Button("Reset", enabled: Bind(() => clicks.Value > 0), onClick: () => clicks.Value = 0);
            });
            Label(() => clicks.Value == 0 ? "Click a button, or Tab to one and press Space." : $"{clicks.Value} clicks");
        });
    }

    private static void CheckBoxes()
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
    }

    private static void RadioButtons()
    {
        var delivery = new Signal<Delivery>(Delivery.Standard);
        StackPanel(spacing: 10, content: () =>
        {
            RadioButton(delivery, Delivery.Standard, text: "Standard delivery");
            RadioButton(delivery, Delivery.Express, text: "Express delivery");
            RadioButton(delivery, Delivery.Pickup, text: "Pick up in store");
            Label(() => delivery.Value switch
            {
                Delivery.Express => "Arrives tomorrow.",
                Delivery.Pickup => "Ready in two hours.",
                _ => "Arrives in three to five days.",
            });
        });
    }

    private static void ComboBoxes()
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
                ComboBox(new Signal<string>("House blend"), s_blends, enabled: false, accessibilityLabel: "Blend");
            });
            Label(() => roast.Value.Length == 0
                ? "Open a list with a click, or with Space or the arrows once Tab gives it focus."
                : $"A {size.Value.ToLowerInvariant()} cup of {roast.Value.ToLowerInvariant()} roast.");
        });
    }

    private static void Switches()
    {
        var wifi = new Signal<bool>(true);
        var bluetooth = new Signal<bool>(false);
        // As wide as the longest words: each switch stretches across the column, its words at the start and the switch
        // at the end, so the switches line up.
        StackPanel(spacing: 10, horizontalAlignment: Alignment.Start, content: () =>
        {
            CheckBox(wifi, text: "Wi-Fi", style: CheckBoxStyle.Switch);
            CheckBox(bluetooth, text: "Bluetooth", style: CheckBoxStyle.Switch);
            CheckBox(true, text: "Location services", style: CheckBoxStyle.Switch, enabled: false);
        });
    }
}
