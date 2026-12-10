using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// The panels: grids with sized and shared columns, stacks, flexible rows that wrap and grow, boxes that layer their
/// children, and split views whose divider the user drags.
/// </summary>
public static class LayoutPage
{
    private static readonly Color s_blue = Color.FromRgb(88, 101, 242);
    private static readonly Color s_green = Color.FromRgb(46, 160, 67);
    private static readonly Color s_pink = Color.FromRgb(235, 69, 158);
    private static readonly Color s_orange = Color.FromRgb(255, 140, 0);
    private static readonly Color s_pane = Color.FromRgba(128, 128, 128, 30);

    public static void Build() =>
        Page("Layout", "Panels that place their children: resize the window to see them share the room.", () =>
        {
            Section("Grid", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    Label("Columns that are sized to their content, or share what is left by weight:");
                    Grid(columns: [Auto, Fill(), Fill(2)], rows: [Auto, Auto], columnSpacing: 8, rowSpacing: 8, content: () =>
                    {
                        Swatch("Auto", s_blue);
                        Swatch("1 share", s_green, column: 1);
                        Swatch("2 shares", s_pink, column: 2);
                        Swatch("Spanning all three columns", s_orange, row: 1, columnSpan: 3);
                    });
                }));
            Section("Stack", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    Label("One after another, across or down:");
                    StackPanel(Orientation.Horizontal, spacing: 8, content: () =>
                    {
                        Swatch("One", s_blue);
                        Swatch("Two", s_green);
                        Swatch("Three", s_pink);
                    });
                }));
            Section("Flex", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    Label("A row that wraps when it is full, a child that grows into the room left, and a spacer that pushes what follows it to the end:");
                    Flex(wrap: true, spacing: 8, lineSpacing: 8, content: () =>
                    {
                        Swatch("Children", s_blue);
                        Swatch("go on to", s_green);
                        Swatch("the next line", s_pink);
                        Swatch("when this one is full", s_orange);
                    });
                    Flex(spacing: 8, content: () =>
                    {
                        Swatch("Grows", s_blue, grow: 1);
                        Swatch("Keeps its size", s_green);
                    });
                    Flex(spacing: 8, content: () =>
                    {
                        Swatch("Start", s_pink);
                        Spacer();
                        Swatch("End", s_orange);
                    });
                }));
            Section("Layers", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    Label("A box draws its children over one another, each placed by its own alignment:");
                    Box(width: 180, height: 76, horizontalAlignment: Alignment.Start, cornerRadius: 8,
                        background: Color.FromRgba(128, 128, 128, 40), content: () =>
                    {
                        Swatch("Under", Color.FromRgb(120, 130, 150), horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start);
                        Swatch("Over", Color.FromRgba(46, 104, 224, 220), horizontalAlignment: Alignment.End, verticalAlignment: Alignment.End);
                        Swatch("Center", s_orange, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center);
                    });
                }));
            Section("Split view", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    Label("Two panes and a divider between them: drag it, or Tab to it and move it with the arrow keys. Each pane keeps a least size.");
                    SplitView(position: 180, minFirst: 100, minSecond: 140, height: 150, accessibilityLabel: "Sidebar and content",
                        first: () => Pane("Sidebar"),
                        second: () => SplitView(Orientation.Vertical, minFirst: 40, minSecond: 40, accessibilityLabel: "Content and details",
                            first: () => Pane("Content"),
                            second: () => Pane("Details")));
                }));
        });

    private static void Pane(string name) =>
        Box(background: s_pane, content: () => Label(name, margin: 10, horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start));
}
