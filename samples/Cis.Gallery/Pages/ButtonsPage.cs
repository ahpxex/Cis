using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Buttons and check boxes: pressed with the pointer or the keyboard, and their states.</summary>
public static class ButtonsPage
{
    public static void Build() =>
        Page("Buttons", "Controls pressed with the pointer, or with Space and Enter once Tab gives them focus.", () =>
        {
            Section("Buttons", Buttons);
            Section("Check boxes", CheckBoxes);
        });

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
}
