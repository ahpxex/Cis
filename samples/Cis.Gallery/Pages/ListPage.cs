using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>A list of ten thousand items that makes only the rows in view, and hands them other items as it scrolls.</summary>
public static class ListPage
{
    public const int ItemCount = 10_000;

    /// <summary>The least width of a row: its dot, title and the start of its details; in a narrower window the list scrolls across.</summary>
    private const float RowMinWidth = 220;

    // Made once: scrolling hands rows other items, and their labels take these without allocating.
    private static readonly string[] s_titles = MakeItems(i => $"Item {i + 1:N0}");
    private static readonly string[] s_details = MakeItems(i => $"{(i * 7919) % 1000} units · row {i % 36 + 1} of a page");

    // The list gets the height left under the title: in unlimited height it would make every row, so this page
    // doesn't scroll as a whole as the others do.
    public static void Build() =>
        Page(GalleryPage.List, () =>
        {
            Example("Rows made as they come into view", () =>
                VirtualList(ItemCount, rowHeight: 40, height: 440, template: Row, minRowWidth: RowMinWidth, accessibilityLabel: $"{ItemCount:N0} items"));
            Keyboard(("Tab", "Passes a virtual list by: it scrolls with the wheel, the trackpad and its scroll bar, and the controls in its rows take the keyboard. A list to choose from is a list box."));
            ScreenReader("A virtual list reads as a list of its name with the number of items it has, all of them, though only the rows " +
                "in view exist; each row reads as a list item. A row that comes back into view showing another item is a new item to VoiceOver.",
                windows: "A virtual list reads as a list of its name with the number of items it has, all of them, " +
                    "though only the rows in view exist; each row reads as a list item. A row that comes back into " +
                    "view showing another item is a new item to Narrator.",
                linux: "A virtual list reads as a list box of its name with the number of items it has, all of them, though " +
                    "only the rows in view exist; each row reads as a list item. A row that comes back into view showing " +
                    "another item is a new item to Orca.");
        });

    /// <summary>A row of the list; rows are reused as it scrolls, so the item it shows is a signal.</summary>
    private static void Row(IReadOnlySignal<int> index) =>
        // The details end in an ellipsis where the row is too narrow for them.
        Flex(spacing: 10, alignItems: Alignment.Center, padding: new Thickness(12, 0),
            background: Bind(() => index.Value % 2 == 0 ? Colors.Transparent : Color.FromRgba(128, 128, 128, 26)),
            content: () =>
            {
                Box(width: 10, height: 10, cornerRadius: 5,
                    background: Bind(() => (index.Value % 3) switch
                    {
                        0 => Color.FromRgb(88, 101, 242),
                        1 => Color.FromRgb(46, 160, 67),
                        _ => Color.FromRgb(235, 69, 158),
                    }));
                Label(() => s_titles[index.Value], width: 96);
                Label(() => s_details[index.Value], fontSize: 12, maxLines: 1);
            });

    private static string[] MakeItems(Func<int, string> make)
    {
        var items = new string[ItemCount];
        for (var i = 0; i < items.Length; i++) items[i] = make(i);
        return items;
    }
}
