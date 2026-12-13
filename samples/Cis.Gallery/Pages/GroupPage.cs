using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Groups and form rows: a settings page's rows on a card under a heading, with a footnote, and a row that hides.</summary>
public static class GroupPage
{
    private static readonly string[] s_sizes = ["Small", "Medium", "Large"];

    public static void Build() =>
        Page(GalleryPage.Group, () =>
        {
            Example("Settings", () =>
            {
                var sync = new Signal<bool>(true);
                var size = new Signal<string>("Medium");
                var volume = new Signal<double>(60);
                // Rows on a card, a line between those showing; the heading names the group.
                Group(header: "Sync", footer: "Changes made on one device show on the others within a minute.", content: () =>
                {
                    FormRow("Sync this device", description: "Keeps notes and settings the same everywhere", content: () =>
                        CheckBox(sync, style: CheckBoxStyle.Switch, accessibilityLabel: "Sync this device"));
                    // Shown only while syncing: the lines between rows follow what shows.
                    FormRow("Sync over cellular", description: "May use your data allowance", visible: sync, content: () =>
                        CheckBox(false, style: CheckBoxStyle.Switch, accessibilityLabel: "Sync over cellular"));
                    FormRow("Text size", content: () => ComboBox(size, s_sizes, accessibilityLabel: "Text size"));
                    FormRow("Volume", content: () => Slider(volume, maximum: 100, width: 140, accessibilityLabel: "Volume"));
                });
            });
            Keyboard(("Tab", "Passes the group by, stopping at each row's control."));
            ScreenReader("A group with a heading reads as a group of that name, so its rows are heard as belonging to it; each " +
                "row's control is named by the row's title.");
        });
}
