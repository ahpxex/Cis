using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>A list of ten thousand items that makes only the rows in view, and hands them other items as it scrolls.</summary>
public static class ListPage
{
    public const int ItemCount = 10_000;

    // Made once: scrolling hands rows other items, and their labels take these without allocating.
    private static readonly string[] s_titles = MakeItems(i => $"Item {i + 1:N0}");
    private static readonly string[] s_details = MakeItems(i => $"{(i * 7919) % 1000} units · row {i % 36 + 1} of a page");

    // The list gets the height left under the title: in unlimited height it would make every row, so this page
    // doesn't scroll as a whole as the others do.
    public static void Build() =>
        Grid(rows: [Auto, Fill()], rowSpacing: 16, margin: 24, content: () =>
        {
            PageTitle("Long list", $"{ItemCount:N0} items, of which only the rows in view exist.");
            Card(row: 1, padding: new Thickness(4, 8), content: () =>
                VirtualList(ItemCount, rowHeight: 40, template: Row, accessibilityLabel: $"{ItemCount:N0} items"));
        });

    /// <summary>A row of the list; rows are reused as it scrolls, so the item it shows is a signal.</summary>
    private static void Row(IReadOnlySignal<int> index) =>
        StackPanel(Orientation.Horizontal, spacing: 10, padding: new Thickness(12, 0),
            background: Bind(() => index.Value % 2 == 0 ? Colors.Transparent : Color.FromRgba(128, 128, 128, 26)),
            content: () =>
            {
                Box(width: 10, height: 10, cornerRadius: 5, verticalAlignment: Alignment.Center,
                    background: Bind(() => (index.Value % 3) switch
                    {
                        0 => Color.FromRgb(88, 101, 242),
                        1 => Color.FromRgb(46, 160, 67),
                        _ => Color.FromRgb(235, 69, 158),
                    }));
                Label(() => s_titles[index.Value], width: 96, verticalAlignment: Alignment.Center);
                Label(() => s_details[index.Value], fontSize: 12, wrapping: TextWrapping.NoWrap, verticalAlignment: Alignment.Center);
            });

    private static string[] MakeItems(Func<int, string> make)
    {
        var items = new string[ItemCount];
        for (var i = 0; i < items.Length; i++) items[i] = make(i);
        return items;
    }
}
