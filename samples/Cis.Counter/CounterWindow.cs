using System.Globalization;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Counter;

/// <summary>
/// The window: the count, buttons that take the step from it and add it, the step to choose, and a reset. The count
/// and the step are the component's own signals; each control reads what it shows from them, and nothing else changes
/// when they do.
/// </summary>
public static class CounterWindow
{
    private static readonly int[] s_steps = [1, 5, 10, 100];

    public static Window Create() =>
        Window("Counter", size: new Size(360, 300), content: () =>
        {
            var count = new Signal<int>(0);
            var step = new Signal<int>(1);
            StackPanel(spacing: 20, padding: 24, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center, content: () =>
            {
                // Read out as the number it shows.
                Label(() => count.Value.ToString("N0", CultureInfo.CurrentCulture), fontSize: 64, fontWeight: 600,
                    horizontalAlignment: Alignment.Center);
                Flex(spacing: 12, justify: FlexJustify.Center, content: () =>
                {
                    Button("−", width: 64, onClick: () => count.Value -= step.Value, accessibilityLabel: "Decrease");
                    Button("+", width: 64, style: ButtonStyle.Accent, onClick: () => count.Value += step.Value, accessibilityLabel: "Increase");
                });
                Flex(spacing: 8, alignItems: Alignment.Center, justify: FlexJustify.Center, content: () =>
                {
                    Label("Step", foreground: Themed(t => t.SecondaryForeground));
                    ComboBox(step, s_steps, itemText: n => n.ToString(CultureInfo.CurrentCulture), accessibilityLabel: "Step");
                    Button("Reset", enabled: Bind(() => count.Value != 0), onClick: () => count.Value = 0);
                });
            });
        });
}
