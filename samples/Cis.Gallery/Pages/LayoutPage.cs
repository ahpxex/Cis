using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// The panels: grids with sized and shared columns, stacks, flexible rows that wrap and grow, boxes that layer their
/// children, and scroll views.
/// </summary>
public static class LayoutPage
{
    private static readonly Color s_blue = Color.FromRgb(59, 130, 246);
    private static readonly Color s_green = Color.FromRgb(34, 197, 94);
    private static readonly Color s_pink = Color.FromRgb(236, 72, 153);
    private static readonly Color s_orange = Color.FromRgb(249, 115, 22);
    private static readonly Color s_slate = Color.FromRgb(100, 116, 139);

    public static void Build() =>
        Page(GalleryPage.Layout, () =>
        {
            Example("Grid", () =>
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
            Example("Stack", () =>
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
            Example("Flex", () =>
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
            Example("Layers", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    Label("A box draws its children over one another, each placed by its own alignment:");
                    Box(width: 180, height: 76, horizontalAlignment: Alignment.Start, cornerRadius: 8,
                        background: Themed(t => t.Background), borderBrush: Themed(t => t.Border), borderWidth: 1, content: () =>
                    {
                        Swatch("Under", s_slate, horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start);
                        Swatch("Over", s_blue, horizontalAlignment: Alignment.End, verticalAlignment: Alignment.End);
                        Swatch("Center", s_orange, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center);
                    });
                }));
            Example("Scrolling", () =>
                StackPanel(spacing: 10, content: () =>
                {
                    Label("A scroll view shows part of what is taller than its room, and scrolls the rest into view:");
                    ScrollView(height: 120, content: () =>
                        StackPanel(spacing: 6, content: () =>
                        {
                            for (var i = 1; i <= 12; i++) Swatch($"Row {i} of 12", i % 2 == 0 ? s_blue : s_green);
                        }));
                }));
            Keyboard(("Tab", "Passes panels by: they hold controls, which take the keyboard. Tab to a control out of a scroll view's view scrolls it into view."));
            ScreenReader("Panels aren't read: what they hold is, in order. A scroll view reads as a scroll area, and its scroll " +
                "bars show as the system says (while scrolling, or always).");
        });
}
