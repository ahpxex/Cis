using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>The panels: grids with sized and shared columns, stacks, and boxes that layer their children.</summary>
public static class LayoutPage
{
    private static readonly Color s_blue = Color.FromRgb(88, 101, 242);
    private static readonly Color s_green = Color.FromRgb(46, 160, 67);
    private static readonly Color s_pink = Color.FromRgb(235, 69, 158);
    private static readonly Color s_orange = Color.FromRgb(255, 140, 0);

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
        });
}
