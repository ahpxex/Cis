using System.Globalization;
using Cis;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Package.Tests;

/// <summary>A tally to four: its count in words, a bar of how far along it is, and a button that counts until it is done.</summary>
public static class TallyApp
{
    public const int Goal = 4;

    public static Application Create() => new(() =>
        Window("Tally", size: new Size(300, 220), content: () =>
        {
            var count = new Signal<int>(0);
            StackPanel(spacing: 10, padding: 16, content: () =>
            {
                Label(() => string.Create(CultureInfo.InvariantCulture, $"{count.Value} of {Goal}"));
                ProgressBar(value: Bind(() => (double)count.Value / Goal), width: 200, accessibilityLabel: "Done");
                Button("Count", enabled: Bind(() => count.Value < Goal), onClick: () => count.Value++);
            });
        }));
}
