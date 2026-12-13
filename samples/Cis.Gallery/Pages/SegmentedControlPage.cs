using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Segmented controls: a few choices side by side in a track, with words, icons, or icons only, and disabled.</summary>
public static class SegmentedControlPage
{
    private enum View
    {
        Grid,
        List,
        Columns,
    }

    private static readonly string[] s_ranges = ["Day", "Week", "Month", "Year"];
    private static readonly View[] s_views = [View.Grid, View.List, View.Columns];

    public static void Build() =>
        Page(GalleryPage.SegmentedControl, () =>
        {
            Example("Words", () =>
            {
                var range = new Signal<string>("Week");
                StackPanel(spacing: 10, content: () =>
                {
                    SegmentedControl(range, s_ranges, horizontalAlignment: Alignment.Start, accessibilityLabel: "Range");
                    Note(() => $"Showing a {range.Value.ToLowerInvariant()} at a time.");
                });
            });
            Example("Icons", () =>
            {
                var view = new Signal<View>(View.Grid);
                Variants(() =>
                {
                    Variant("Icons and words", () => SegmentedControl(view, s_views, itemIcon: IconOf, accessibilityLabel: "View as"));
                    // Each segment still has its words: they are its name, and its tool tip.
                    Variant("Icons only", () => SegmentedControl(view, s_views, itemIcon: IconOf, iconsOnly: true,
                        accessibilityLabel: "View as, icons only"));
                    Variant("Disabled", () => SegmentedControl(view, s_views, itemIcon: IconOf, iconsOnly: true, enabled: false,
                        accessibilityLabel: "View as, disabled"));
                });
            });
            Keyboard(
                ("Tab", "Moves to the control: it is one stop."),
                ("Arrow keys", "Choose the next or previous segment, stopping at the ends."),
                ("Home, End", "Choose the first or last segment."));
            ScreenReader("A segmented control reads as a radio group of its name, each segment a radio button named by its " +
                "words, chosen or not. The chosen one sits on a raised piece that slides to the next choice.");
        });

    private static VectorIcon IconOf(View view) => view switch
    {
        View.List => Icons.List,
        View.Columns => Icons.Columns,
        _ => Icons.Grid,
    };
}
