using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// A list changed item by item, shown twice: as chips a <c>For</c> builds and as rows of a virtual list. Both follow
/// it change by change, building, moving and disposing only what each change touched.
/// </summary>
public static class ChangesPage
{
    /// <summary>The height of a row of the virtual list.</summary>
    public const float RowHeight = 28;

    /// <summary>The rows the virtual list has room for: fewer than the list holds at most, so it scrolls.</summary>
    public const int RowsShown = 6;

    /// <summary>What the chips are labeled, to find them by.</summary>
    public const string Chips = "Tasks as chips";

    public static void Build(ChangingList tasks)
    {
        var items = tasks.Items;
        Page(GalleryPage.Changes, () =>
        {
            Example("Change it", () =>
                Flex(wrap: true, spacing: 8, lineSpacing: 8, content: () =>
                {
                    Button("Add at the top", onClick: () => tasks.Add(0));
                    Button("Remove the first", enabled: Bind(() => items.Count > 0), onClick: () => items.RemoveAt(0));
                    Button("Move the last to the top", enabled: Bind(() => items.Count > 1), onClick: () => items.Move(items.Peek().Count - 1, 0));
                    Button("Rename the first", enabled: Bind(() => items.Count > 0), onClick: () => tasks.Rename(0));
                    Button("Start over", onClick: tasks.Restore);
                }));
            Example("Built by For", () =>
                Flex(wrap: true, spacing: 6, lineSpacing: 6, accessibilityLabel: Chips, content: () =>
                    For(items, task => Label(task, fontSize: 12, padding: new Thickness(8, 3), cornerRadius: 9,
                        background: Themed(t => t.Accent.WithAlpha(0.14f))))));
            Example("Rows of a virtual list", () =>
                VirtualList(items, rowHeight: RowHeight, height: RowHeight * RowsShown, accessibilityLabel: "Tasks", template: task =>
                    Label(() => task.Value, verticalAlignment: Alignment.Center, padding: new Thickness(8, 0), maxLines: 1)));
            Keyboard(("Tab", "Stops at the buttons that change the list; the chips and the rows only show it."));
            ScreenReader("The chips read as text, one after another, and the rows as list items of a list that tells how many it has. " +
                "A change reaches assistive technology as the items it touched: an item added is a new node, one removed goes, the others keep theirs.");
        });
    }
}
