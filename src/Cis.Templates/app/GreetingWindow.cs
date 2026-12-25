using Cis;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace CisApp._1;

/// <summary>The first window: a greeting that follows the name typed. Controls are functions; what one shows follows the signals it reads.</summary>
public static class GreetingWindow
{
    public static Window Create() =>
        Window("CisApp.1", size: new Size(480, 320), content: () =>
        {
            var name = new Signal<string>("");
            StackPanel(spacing: 12, padding: 24, content: () =>
            {
                Label(() => name.Value.Length > 0 ? $"Hello, {name.Value}!" : "Hello!", fontSize: 28, fontWeight: 600);
                Label("What should we call you?", style: LabelStyle.Secondary);
                TextBox(name, placeholder: "Name", width: 240, autoFocus: true, horizontalAlignment: Alignment.Start, accessibilityLabel: "Name");
                Button("Clear", enabled: Bind(() => name.Value.Length > 0), onClick: () => name.Value = "", horizontalAlignment: Alignment.Start);
            });
        });
}
