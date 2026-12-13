using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Progress rings: how far work has gone around a circle, at a few sizes, and a ring that turns for work of unknown length.</summary>
public static class ProgressRingPage
{
    /// <summary>The name of the ring that turns, which the tests and the walk find it by.</summary>
    public const string BusyName = "Syncing";

    public static void Build() =>
        Page(GalleryPage.ProgressRing, () =>
        {
            Example("How far work has gone", () =>
            {
                var uploaded = new Signal<double>(0.6);
                Flex(wrap: true, spacing: 12, lineSpacing: 8, alignItems: Alignment.Center, content: () =>
                {
                    // Read as the app writes it: a percentage here.
                    ProgressRing(uploaded, diameter: 32, valueText: done => $"{done * 100:0} percent", accessibilityLabel: "Uploading");
                    Label(() => $"{uploaded.Value * 100:0}% uploaded");
                    Button("Upload more", enabled: Bind(() => uploaded.Value < 1), onClick: () => uploaded.Value = Math.Min(1, uploaded.Value + 0.1));
                    Button("Start over", onClick: () => uploaded.Value = 0);
                });
            });
            Example("Sizes", () =>
                Variants(() =>
                {
                    Variant("16 points", () => ProgressRing(0.25, diameter: 16, accessibilityLabel: "Small ring"));
                    Variant("24 points", () => ProgressRing(0.5, diameter: 24, accessibilityLabel: "Middle ring"));
                    Variant("48 points", () => ProgressRing(0.75, diameter: 48, accessibilityLabel: "Large ring"));
                    Variant("Done", () => ProgressRing(1.0, diameter: 24, accessibilityLabel: "Finished ring"));
                }));
            Example("Unknown length", () =>
            {
                // It turns only while the box is ticked: a page that keeps drawing would keep the window busy.
                var syncing = new Signal<bool>(false);
                StackPanel(spacing: 10, content: () =>
                {
                    Flex(wrap: true, spacing: 12, lineSpacing: 8, alignItems: Alignment.Center, content: () =>
                    {
                        ProgressRing(indeterminate: syncing, diameter: 20, accessibilityLabel: BusyName);
                        CheckBox(syncing, text: "Syncing");
                    });
                    Note("Turning, an arc grows and shrinks as it goes around; it is drawn as an arc, so turning allocates nothing.");
                });
            });
            Keyboard(("Tab", "Passes progress rings by: they can't take the keyboard."));
            ScreenReader("A progress ring reads as a progress indicator of its name, with its value and range, as a progress bar " +
                "does; one of unknown length reads as a busy indicator. It turns only while it shows.");
        });
}
