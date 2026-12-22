using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Split views: two panes and the divider between them, across and down, nested, and keeping the second pane's size.</summary>
public static class SplitViewPage
{
    public static void Build() =>
        Page(GalleryPage.SplitView, () =>
        {
            Example("Across and down", () =>
            {
                var sidebar = new Signal<float>(160);
                StackPanel(spacing: 10, content: () =>
                {
                    // Each pane keeps a least size; the divider stops there.
                    SplitView(position: sidebar, minFirst: 120, minSecond: 140, height: 200, accessibilityLabel: "Sidebar and content",
                        background: Themed(t => t.Surface), borderBrush: Themed(t => t.Border), borderWidth: 1, cornerRadius: 8, clipToBounds: true,
                        first: () => Pane("Sidebar"),
                        second: () => SplitView(Orientation.Vertical, minFirst: 40, minSecond: 40, accessibilityLabel: "Content and details",
                            first: () => Pane("Content"),
                            second: () => Pane("Details")));
                    Note(() => $"The sidebar is {sidebar.Value:0} points wide.");
                });
            });
            Example("Keeping the second pane's size", () =>
                // The position is the second pane's length: resizing the window gives the room to the first.
                SplitView(position: 140, fixedPane: SplitPane.Second, minFirst: 100, minSecond: 100, minHeight: 120,
                    accessibilityLabel: "Editor and inspector",
                    background: Themed(t => t.Surface), borderBrush: Themed(t => t.Border), borderWidth: 1, cornerRadius: 8, clipToBounds: true,
                    first: () => Pane("Editor: takes what the window gains"),
                    second: () => Pane("Inspector: keeps its width")));
            Keyboard(
                ("Tab", "Moves to the divider."),
                ("Arrow keys", "Move the divider by ten points."),
                ("Home, End", "Move it as far as the panes let it go."));
            ScreenReader("The divider reads as a splitter of its name, its value the first pane's length (or the second's), " +
                "which VoiceOver's increment and decrement move. The pointer turns to the resizing arrows over it.",
                windows: "The divider reads as a thumb of its name, its value the first pane's length (or the " +
                    "second's), which the arrow keys move as it has the keyboard. The pointer turns to the " +
                    "resizing arrows over it.",
                linux: "The divider reads as a separator of its name, its value the first pane's length (or the second's), " +
                    "which its increment and decrement actions move, as the arrow keys do while it has the keyboard. The " +
                    "pointer turns to the resizing arrows over it.");
        });

    private static void Pane(string text) =>
        Box(content: () => Label(text, margin: 10, wrapping: TextWrapping.Wrap, horizontalAlignment: Alignment.Start,
            verticalAlignment: Alignment.Start));
}
