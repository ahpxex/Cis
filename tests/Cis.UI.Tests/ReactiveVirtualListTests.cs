using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// A virtual list of a <see cref="ReactiveList{T}"/> follows it change by change: rows keep their items as items come,
/// go and move around them, so only rows coming into view, and those whose item was replaced, show another.
/// </summary>
/// <remarks><c>CIS_FUZZ_SEED</c> runs only that seed and <c>CIS_FUZZ_SEEDS</c> seeds 1 to that many, as in <see cref="FuzzTests"/>.</remarks>
public class ReactiveVirtualListTests
{
    private const float RowHeight = 20;

    public static TheoryData<int> Seeds() => ListForTests.Seeds();

    /// <summary>A list of items in a window five rows tall, counting what its rows' labels read.</summary>
    private sealed class Rows : IDisposable
    {
        public readonly UIHarness Ui;
        public readonly VirtualList<string> List;
        public int Reads;

        public Rows(ReactiveList<string> items, bool checkFrames = true)
        {
            VirtualList<string>? list = null;
            Ui = new UIHarness(Window("Test", size: new Size(200, 100), content: () => list = VirtualList(items, rowHeight: RowHeight, template: item =>
                Label(() =>
                {
                    Reads++;
                    return item.Value;
                }))), checkFrames: checkFrames);
            List = list!;
            Ui.Frames();
        }

        /// <summary>The texts of the rows shown, top to bottom.</summary>
        public string[] Shown() =>
        [
            .. Labels(List).OrderBy(row => row.BoundsInWindow.Y).Select(row => row.Text),
        ];

        private static IEnumerable<Label> Labels(Element element) =>
            Enumerable.Range(0, element.ChildCount).Select(element.GetChild).Where(child => child.IsVisible)
                .SelectMany(child => child is Label label ? [label] : Labels(child));

        /// <summary>The items in view at the list's offset, as the rows should show them.</summary>
        public string[] Expected()
        {
            var items = List.Items.Peek();
            var top = List.Offset.Y;
            var first = (int)MathF.Floor(top / RowHeight);
            var last = Math.Min(items.Count, (int)MathF.Ceiling((top + List.ViewportSize.Height) / RowHeight));
            return [.. items.Skip(first).Take(Math.Max(0, last - first))];
        }

        public void Dispose() => Ui.Dispose();
    }

    private static ReactiveList<string> Numbered(int count) => new(Enumerable.Range(0, count).Select(i => $"Item {i}"));

    [Fact]
    public void One_item_inserted_at_the_top_of_ten_thousand_rebinds_one_row()
    {
        var items = Numbered(10_000);
        using var rows = new Rows(items);
        Assert.Equal(["Item 0", "Item 1", "Item 2", "Item 3", "Item 4"], rows.Shown());
        var made = rows.List.RowCount;
        rows.Reads = 0;

        items.Insert(0, "New");
        rows.Ui.Frames();
        Assert.Equal(["New", "Item 0", "Item 1", "Item 2", "Item 3"], rows.Shown());
        // The row that went out of view at the bottom shows the new item; the others kept theirs.
        Assert.Equal(1, rows.Reads);
        Assert.Equal(made, rows.List.RowCount);
        Assert.Equal(10_001, rows.List.Count);
    }

    [Fact]
    public void Removing_moving_and_replacing_rebind_only_the_rows_whose_items_changed()
    {
        var items = Numbered(100);
        using var rows = new Rows(items);
        rows.Reads = 0;

        items.RemoveAt(1);
        rows.Ui.Frames();
        Assert.Equal(["Item 0", "Item 2", "Item 3", "Item 4", "Item 5"], rows.Shown());
        Assert.Equal(1, rows.Reads);

        items.Move(0, 3);
        rows.Ui.Frames();
        Assert.Equal(["Item 2", "Item 3", "Item 4", "Item 0", "Item 5"], rows.Shown());
        Assert.Equal(1, rows.Reads);

        items[2] = "Four";
        items[50] = "Out of view";
        rows.Ui.Frames();
        Assert.Equal(["Item 2", "Item 3", "Four", "Item 0", "Item 5"], rows.Shown());
        Assert.Equal(2, rows.Reads);

        // Inserted above the view: the rows in it shift, and one comes in at the top.
        rows.List.ScrollBy(0, 10 * RowHeight);
        rows.Ui.Frames();
        rows.Reads = 0;
        items.Insert(0, "Above");
        rows.Ui.Frames();
        Assert.Equal(rows.Expected(), rows.Shown());
        Assert.Equal(1, rows.Reads);

        items.Reset(["One", "Two"]);
        rows.Ui.Frames();
        Assert.Equal(["One", "Two"], rows.Shown());
    }

    [Fact]
    public void Changes_in_a_batch_leave_the_rows_on_the_items()
    {
        var items = Numbered(20);
        using var rows = new Rows(items);
        Reactive.Reactive.Batch(() =>
        {
            items.RemoveRange(0, 3);
            items.InsertRange(1, ["a", "b"]);
            items.Move(4, 0);
            items[1] = "c";
        });
        rows.Ui.Frames();
        Assert.Equal(rows.Expected(), rows.Shown());
        Assert.Equal(["Item 5", "c", "a", "b", "Item 4"], rows.Shown());
    }

    [Fact]
    public void A_burst_of_changes_above_the_view_tells_assistive_technology_of_each_row_once()
    {
        var items = Numbered(1000);
        using var rows = new Rows(items);
        rows.List.ScrollBy(0, 100 * RowHeight);
        // Two frames: the tree is read after the first, and checked against what was told after the second.
        rows.Ui.Frames();
        rows.Ui.Frames();
        var (removed, told) = (0, 0);
        rows.Ui.View.AccessibilityChanged += (_, changes) =>
        {
            told++;
            if ((changes & Platform.AccessibilityChanges.Removed) != 0) removed++;
        };

        // As a console trims its oldest lines and adds new ones: every row in view shifts, 500 times.
        Reactive.Reactive.Batch(() =>
        {
            for (var i = 0; i < 500; i++)
            {
                items.RemoveAt(0);
                items.Add($"New {i}");
            }
        });
        rows.Ui.Frames();
        Assert.Equal(rows.Expected(), rows.Shown());
        Assert.InRange(removed, 1, rows.List.RowCount);
        // Each row ended, its parent's children changed, the count, the layout: a few notices a row, not a few per change.
        Assert.InRange(told, 1, (3 * rows.List.RowCount) + 10);
    }

    [Fact]
    public void A_list_that_goes_lets_go_of_its_items()
    {
        var items = Numbered(10);
        var shown = new Signal<bool>(true);
        using var ui = new UIHarness(Window("Test", size: new Size(200, 100), content: () => Show(() => shown.Value, () =>
            VirtualList(items, rowHeight: RowHeight, template: item => Label(Prop.From(item))))));
        ui.Frames();
        Assert.Equal(1, items.FollowerCount);
        shown.Value = false;
        Assert.Equal(0, items.FollowerCount);
        items.Add("after");
        ui.Frames();
    }

    [Fact]
    public void Adding_and_removing_at_the_top_in_view_allocates_nothing()
    {
        var items = Numbered(1000);
        using var rows = new Rows(items, checkFrames: false);
        var added = "Added";
        void Change()
        {
            items.Insert(0, added);
            rows.Ui.Frames();
            items.RemoveAt(0);
            rows.Ui.Frames();
        }
        for (var i = 0; i < 40; i++) Change();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Change));
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Random_changes_and_scrolls_leave_every_row_on_its_item(int seed)
    {
        var random = new Random(seed);
        var items = Numbered(random.Next(30));
        var next = 1000;
        using var rows = new Rows(items);
        for (var step = 0; step < 150; step++)
        {
            var batch = random.Next(4) == 0 ? random.Next(2, 6) : 1;
            Reactive.Reactive.Batch(() =>
            {
                for (var b = 0; b < batch; b++) Change();
            });
            if (random.Next(5) == 0) rows.List.ScrollBy(0, (random.NextSingle() - 0.4f) * 8 * RowHeight);
            rows.Ui.Frames();
            Assert.Equal(rows.Expected(), rows.Shown());
        }

        void Change()
        {
            var count = items.Peek().Count;
            switch (random.Next(8))
            {
                case 0 or 1:
                    items.Insert(random.Next(count + 1), $"{next++}");
                    break;
                case 2:
                    items.InsertRange(random.Next(count + 1), Enumerable.Range(next, random.Next(4)).Select(i => $"{i}"));
                    next += 4;
                    break;
                case 3 when count > 0:
                    var from = random.Next(count);
                    items.RemoveRange(from, random.Next(Math.Min(4, count - from) + 1));
                    break;
                case 4 when count > 0:
                    items.Move(random.Next(count), random.Next(count));
                    break;
                case 5 when count > 0:
                    items[random.Next(count)] = $"{next++}";
                    break;
                case 6 when random.Next(8) == 0:
                    items.Reset(items.Peek().Where(_ => random.Next(3) > 0).Append($"{next++}"));
                    break;
                default:
                    items.Add($"{next++}");
                    break;
            }
        }
    }
}
