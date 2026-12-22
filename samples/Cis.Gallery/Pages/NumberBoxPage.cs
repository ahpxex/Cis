using System.Globalization;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Number boxes: whole numbers within limits, decimals in steps, an amount over a budget, read-only and disabled.</summary>
public static class NumberBoxPage
{
    public static void Build() =>
        Page(GalleryPage.NumberBox, () =>
        {
            Example("Within limits", () =>
            {
                var copies = new Signal<double>(2);
                StackPanel(spacing: 10, content: () =>
                {
                    Flex(wrap: true, spacing: 10, lineSpacing: 8, alignItems: Alignment.Center, content: () =>
                    {
                        Label("Copies");
                        NumberBox(copies, minimum: 1, maximum: 99, width: 110, accessibilityLabel: "Copies");
                    });
                    // Written in the invariant culture, so what the page says doesn't depend on the machine's region.
                    Note(() => $"Printing {copies.Value.ToString(CultureInfo.InvariantCulture)} of at most 99; type a number past it and it stays at 99.");
                });
            });
            Example("Decimals in steps", () =>
            {
                var price = new Signal<double>(4.5);
                var budget = 20.0;
                StackPanel(spacing: 10, content: () =>
                {
                    Flex(wrap: true, spacing: 10, lineSpacing: 8, alignItems: Alignment.Center, content: () =>
                    {
                        Label("Price");
                        // Steps of a quarter, two places; marked once it is over the budget.
                        NumberBox(price, minimum: 0, maximum: 1000, step: 0.25, decimals: 2, invalid: Bind(() => price.Value > budget),
                            width: 130, accessibilityLabel: "Price");
                    });
                    Note(() => price.Value > budget
                        ? $"Over the budget of {budget.ToString("0.00", CultureInfo.InvariantCulture)}: the box is marked in the error color."
                        : $"{price.Value.ToString("0.00", CultureInfo.InvariantCulture)}, within the budget of {budget.ToString("0.00", CultureInfo.InvariantCulture)}.");
                });
            });
            Example("States", () =>
                Variants(() =>
                {
                    Variant("Read-only", () => NumberBox(42, readOnly: true, width: 110, accessibilityLabel: "Read-only number"));
                    Variant("Disabled", () => NumberBox(7, enabled: false, width: 110, accessibilityLabel: "Disabled number"));
                }));
            Keyboard(
                ("Up, Down", "Step the value by one step, kept within the limits."),
                ("Page Up, Page Down", "Step it by ten steps."),
                ("Typing, then Enter or Tab", "Makes what was typed the value; text that isn't a number puts the value back."),
                ("Escape", "Puts back the value in place of what was typed; with nothing typed it goes on to what is around the box."),
                ("The step buttons", "Step it with the pointer; held down, they keep stepping."));
            ScreenReader("A number box reads as a text field of its name with the number as it shows it, written as the region " +
                "writes numbers; VoiceOver's increment and decrement step it.",
                windows: "A number box reads as an edit field of its name with the number as it shows it, written " +
                    "as the region writes numbers; tools that set a range value through UI Automation step it.",
                linux: "A number box reads as a text entry of its name with the number as it shows it, written as the region " +
                    "writes numbers; its increment and decrement actions step it.");
        });
}
