using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// Values a block provides to what is built inside it (<see cref="Markup.Provide{T}"/>, <see cref="Markup.Use{T}"/>):
/// read where nothing passes them along, in parts built later too, the nearest provider winning.
/// </summary>
public class ContextTests
{
    private sealed record Library(string Name);

    private static readonly Context<Library?> s_library = new(null, "library");
    private static readonly Context<int> s_depth = new(0, "depth");

    [Fact]
    public void A_provided_value_reaches_components_however_deep_and_the_nearest_provider_wins()
    {
        var home = new Library("home");
        var work = new Library("work");
        var seen = new List<(string, Library?, int)>();
        void Shelf(string where) => seen.Add((where, Use(s_library), Use(s_depth)));
        using var ui = new UIHarness(Window("Test", content: () => StackPanel(content: () =>
        {
            Shelf("outside");
            Provide(s_library, home, () =>
            {
                Shelf("home");
                Box(content: () => Provide(s_depth, 1, () => StackPanel(content: () =>
                {
                    Shelf("home, deeper");
                    Provide(s_library, work, () => Shelf("work"));
                    Shelf("home again");
                })));
            });
            Shelf("after");
        })));
        Assert.Equal([("outside", null, 0), ("home", home, 0), ("home, deeper", home, 1), ("work", work, 1), ("home again", home, 1), ("after", null, 0)], seen);
    }

    [Fact]
    public void Providing_adds_no_element_and_keeps_its_place_among_its_neighbors()
    {
        StackPanel? panel = null;
        using var ui = new UIHarness(Window("Test", content: () => panel = StackPanel(content: () =>
        {
            Label("first");
            Provide(s_depth, 3, () =>
            {
                Label("second");
                Label("third");
            });
            Label("fourth");
        })));
        Assert.Equal(["first", "second", "third", "fourth"], panel!.Children.ToArray().Cast<Label>().Select(l => l.Text));
    }

    [Fact]
    public void Parts_built_later_see_what_was_provided_where_they_were_declared()
    {
        var shown = new Signal<bool>(false);
        var items = new ReactiveList<int>();
        var popover = new Signal<bool>(false);
        var expanded = new Signal<bool>(false);
        var later = new List<(string, Library?)>();
        var library = new Library("home");
        Button? anchor = null;
        void Note(string what) => later.Add((what, Use(s_library)));
        using var ui = new UIHarness(Window("Test", size: new Size(300, 400), content: () => Provide(s_library, library, () => StackPanel(content: () =>
        {
            Show(() => shown.Value, () => Note("show"));
            For(items, item =>
            {
                Note("for");
                Label($"{item}");
            });
            VirtualList(2, rowHeight: 20, template: _ =>
            {
                Note("row");
                Label("row");
            });
            anchor = Button("Open", accessibilityLabel: "Open", contextMenu: () =>
            {
                Note("menu");
                MenuItem("Do");
            });
            Popover(popover, anchor, accessibilityLabel: "Panel", content: () =>
            {
                Note("popover");
                Label("inside");
            });
            Expander(expanded, "More", content: () =>
            {
                Note("expander");
                Label("more");
            });
        }))));
        ui.Frames();
        shown.Value = true;
        items.Add(1);
        popover.Value = true;
        expanded.Value = true;
        ui.Frames();
        popover.Value = false;
        ui.Frames();
        Assert.True(ui.Window.ShowContextMenu(anchor!, at: null, highlightFirst: true));
        ui.Frames();
        foreach (var part in new[] { "show", "for", "row", "popover", "expander", "menu" })
        {
            Assert.Contains((part, library), later);
        }
        Assert.DoesNotContain(later, l => l.Item2 is null);
    }

    [Fact]
    public void Use_outside_a_block_throws()
    {
        Assert.Throws<InvalidOperationException>(() => Use(s_depth));
        Assert.Throws<InvalidOperationException>(() => Provide(s_depth, 1, () => { }));
    }
}
