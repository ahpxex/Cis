using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Progress bars: how far work has gone, read as the app writes it, and work of unknown length sweeping.</summary>
public static class ProgressBarPage
{
    /// <summary>The name of the bar that sweeps, which the tests find it by.</summary>
    public const string BusyName = "Work of unknown length";

    /// <param name="busy">Whether the second bar sweeps, for work of unknown length; the page's check box turns it on and off.</param>
    public static void Build(Signal<bool> busy) =>
        Page(GalleryPage.ProgressBar, () =>
        {
            Example("How far work has gone", () =>
            {
                var copied = new Signal<double>(0.35);
                StackPanel(spacing: 10, content: () =>
                {
                    // Read as the app writes it: files copied, not a percentage. As wide as there is room, up to its widest.
                    Flex(content: () => ProgressBar(copied, valueText: done => $"{done * 20:0} of 20 files", grow: 1, maxWidth: 320,
                        accessibilityLabel: "Copying files"));
                    Flex(wrap: true, spacing: 8, lineSpacing: 8, alignItems: Alignment.Center, content: () =>
                    {
                        Label(() => $"{copied.Value * 20:0} of 20 files copied");
                        Button("Copy another", enabled: Bind(() => copied.Value < 1), onClick: () => copied.Value = Math.Min(1, copied.Value + 0.05));
                        Button("Start over", onClick: () => copied.Value = 0);
                    });
                });
            });
            Example("Unknown length", () =>
                // Work of unknown length: the bar sweeps while the box is ticked, and shows nothing done when it isn't.
                Flex(wrap: true, spacing: 12, lineSpacing: 8, alignItems: Alignment.Center, content: () =>
                {
                    ProgressBar(indeterminate: busy, grow: 1, minWidth: 120, maxWidth: 240, accessibilityLabel: BusyName);
                    CheckBox(busy, text: "Working");
                }));
            Keyboard(("Tab", "Passes progress bars by: they can't take the keyboard."));
            ScreenReader("A progress bar reads as a progress indicator of its name, with its value and range; a bar of unknown " +
                "length reads as a busy indicator, with no value. The sweep runs only while the bar shows.");
        });
}
