using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// A <c>For</c> over a <see cref="ReactiveList{T}"/> follows it change by change: it builds, disposes and moves only
/// what each change touched, between the same neighbors, and lets go of the list when what it built goes.
/// </summary>
/// <remarks><c>CIS_FUZZ_SEED</c> runs only that seed and <c>CIS_FUZZ_SEEDS</c> seeds 1 to that many, as in <see cref="FuzzTests"/>.</remarks>
public class ListForTests
{
    private sealed record Item(int Id, string Name);

    private static UIHarness Open(Content content) => new(Window("Test", size: new Size(300, 200), content: content));

    private static Element[] Children(Element element) => [.. Enumerable.Range(0, element.ChildCount).Select(element.GetChild)];

    private static string[] Texts(Element element) => [.. Children(element).Select(c => ((Label)c).Text)];

    public static TheoryData<int> Seeds()
    {
        var data = new TheoryData<int>();
        if (int.TryParse(Environment.GetEnvironmentVariable("CIS_FUZZ_SEED"), out var seed))
        {
            data.Add(seed);
        }
        else
        {
            var count = int.TryParse(Environment.GetEnvironmentVariable("CIS_FUZZ_SEEDS"), out var c) ? c : 12;
            for (var i = 1; i <= count; i++) data.Add(i);
        }
        return data;
    }

    [Fact]
    public void Each_change_builds_disposes_or_moves_only_what_it_touched()
    {
        var items = new ReactiveList<string>(["a", "b", "c"]);
        var builds = new List<string>();
        StackPanel? panel = null;
        using var ui = Open(() => panel = StackPanel(content: () =>
        {
            Label("header");
            For(items, item =>
            {
                builds.Add(item);
                Label(item);
            });
            Label("footer");
        }));
        ui.Frames();
        Assert.Equal(["header", "a", "b", "c", "footer"], Texts(panel!));
        var (a, b, c) = (panel!.GetChild(1), panel.GetChild(2), panel.GetChild(3));
        builds.Clear();

        items.Insert(0, "z");
        Assert.Equal(["header", "z", "a", "b", "c", "footer"], Texts(panel));
        Assert.Equal(["z"], builds);
        items.Move(0, 3);
        Assert.Equal(["header", "a", "b", "c", "z", "footer"], Texts(panel));
        items.Move(3, 1);
        Assert.Equal(["header", "a", "z", "b", "c", "footer"], Texts(panel));
        items.RemoveAt(1);
        items[1] = "B";
        Assert.Equal(["header", "a", "B", "c", "footer"], Texts(panel));
        Assert.Equal(["z", "B"], builds);
        Assert.Same(a, panel.GetChild(1));
        Assert.Same(c, panel.GetChild(3));
        Assert.True(b.IsDisposed);
        ui.Frames();

        items.Clear();
        Assert.Equal(["header", "footer"], Texts(panel));
        Assert.True(a.IsDisposed);
        items.Add("again");
        Assert.Equal(["header", "again", "footer"], Texts(panel));
        ui.Frames();
    }

    [Fact]
    public void One_item_added_to_a_long_list_builds_it_alone_and_works_out_no_other_key()
    {
        var items = new ReactiveList<int>(Enumerable.Range(0, 2000));
        var builds = 0;
        var keys = 0;
        StackPanel? panel = null;
        using var ui = new UIHarness(Window("Test", size: new Size(300, 200), content: () => panel = StackPanel(content: () =>
            For(items, i =>
            {
                builds++;
                Label($"{i}");
            }, key: i =>
            {
                keys++;
                return i;
            }))), checkFrames: false);
        var first = panel!.GetChild(0);
        (builds, keys) = (0, 0);

        items.Insert(0, -1);
        Assert.Equal(1, builds);
        Assert.Equal(1, keys);
        Assert.Same(first, panel.GetChild(1));
        Assert.Equal("-1", ((Label)panel.GetChild(0)).Text);

        items.Move(0, 2000);
        items.RemoveAt(1000);
        Assert.Equal(1, builds);
        Assert.Equal(2000, panel.ChildCount);
        Assert.Equal("-1", ((Label)panel.GetChild(1999)).Text);
    }

    [Fact]
    public void Changes_made_together_are_applied_in_order()
    {
        var items = new ReactiveList<string>(["a", "b"]);
        var builds = new List<string>();
        StackPanel? panel = null;
        using var ui = Open(() => panel = StackPanel(content: () => For(items, item =>
        {
            builds.Add(item);
            Label(item);
        })));
        builds.Clear();

        Reactive.Reactive.Batch(() =>
        {
            items.Add("c");
            items.Insert(0, "x");
            items.Move(3, 0);
            items.RemoveAt(1);
            items[1] = "A";
            // Applied once the batch ends.
            Assert.Equal(2, panel!.ChildCount);
        });

        Assert.Equal(["c", "A", "b"], Texts(panel!));
        Assert.Equal(["c", "x", "A"], builds);
        ui.Frames();
    }

    [Fact]
    public void A_reset_keeps_what_was_built_for_the_keys_still_there()
    {
        var items = new ReactiveList<Item>([new(1, "a"), new(2, "b"), new(3, "c")]);
        var builds = new List<string>();
        StackPanel? panel = null;
        using var ui = Open(() => panel = StackPanel(content: () =>
        {
            Label("header");
            For(items, item =>
            {
                builds.Add(item.Name);
                Label(item.Name);
            }, key: item => item.Id);
        }));
        var b = panel!.GetChild(2);
        builds.Clear();

        items.Reset([new(3, "c"), new(4, "d"), new(2, "b"), new(4, "d again")]);
        Assert.Equal(["header", "c", "d", "b", "d again"], Texts(panel));
        Assert.Same(b, panel.GetChild(3));
        // A key twice: the first keeps or gets what is built, the second is built on its own.
        Assert.Equal(["d", "d again"], builds);
        ui.Frames();
    }

    [Fact]
    public void A_template_changing_its_list_has_the_list_matched_afresh()
    {
        var items = new ReactiveList<int>([1]);
        StackPanel? panel = null;
        using var ui = Open(() => panel = StackPanel(content: () => For(items, i =>
        {
            // Each new number below four adds the next one, while it is being built.
            if (i < 4 && !items.Peek().Contains(i + 1)) items.Add(i + 1);
            Label($"{i}");
        })));
        Assert.Equal(["1", "2", "3", "4"], Texts(panel!));
        items.Insert(0, 0);
        Assert.Equal(["0", "1", "2", "3", "4"], Texts(panel!));
        ui.Frames();
    }

    [Fact]
    public void What_was_built_going_lets_go_of_the_list()
    {
        var items = new ReactiveList<string>(["a"]);
        var shown = new Signal<bool>(true);
        var builds = 0;
        using var ui = Open(() => StackPanel(content: () => Show(() => shown.Value, () => For(items, item =>
        {
            builds++;
            Label(item);
        }))));
        Assert.Equal(1, items.FollowerCount);
        shown.Value = false;
        Assert.Equal(0, items.FollowerCount);
        items.Add("b");
        Assert.Equal(1, builds);
        ui.Window.Close();
    }

    [Fact]
    public void A_template_failing_as_it_is_first_built_leaves_the_list_followed_by_nothing_once_its_block_goes()
    {
        var items = new ReactiveList<string>(["a"]);
        var owner = new Owner();
        var region = new Region(new PanelHost(new StackPanel()), new Signal<Theme>(Theme.Light), window: null, values: null);
        Assert.Throws<InvalidOperationException>(() => owner.Run(() => Builder.Fill(region, () =>
            For(items, item => throw new InvalidOperationException("The new code fails")))));
        owner.Dispose();
        Assert.Equal(0, items.FollowerCount);
    }

    [Fact]
    public void A_list_written_out_in_place_is_a_reactive_list_and_may_hold_one_key_twice()
    {
        StackPanel? panel = null;
        using var ui = Open(() => panel = StackPanel(content: () => For([1, 2, 1], i => Label($"{i}"))));
        Assert.Equal(["1", "2", "1"], Texts(panel!));
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Random_changes_leave_the_elements_in_the_lists_order(int seed)
    {
        var random = new Random(seed);
        var items = new ReactiveList<int>(Enumerable.Range(0, random.Next(6)));
        var expected = new List<int>(items.Peek());
        var next = 100;
        StackPanel? panel = null;
        // Items make no elements, one or two, so regions empty, single and plural sit side by side.
        using var ui = Open(() => ScrollView(content: () => panel = StackPanel(content: () =>
        {
            Label("header");
            For(items, i =>
            {
                if (i % 3 == 0) return;
                Label($"{i}");
                if (i % 3 == 2) Label($"{i}'");
            });
            Label("footer");
        })));

        string[] Expected() =>
        [
            "header",
            .. expected.Where(i => i % 3 != 0).SelectMany(i => i % 3 == 2 ? new[] { $"{i}", $"{i}'" } : [$"{i}"]),
            "footer",
        ];

        for (var step = 0; step < 300; step++)
        {
            var batch = random.Next(4) == 0 ? random.Next(2, 6) : 1;
            Reactive.Reactive.Batch(() =>
            {
                for (var b = 0; b < batch; b++) Change();
            });
            Assert.Equal(Expected(), Texts(panel!));
            if (step % 25 == 0) ui.Frames();
        }
        ui.Frames();

        void Change()
        {
            var count = expected.Count;
            switch (random.Next(8))
            {
                case 0 or 1:
                    var at = random.Next(count + 1);
                    items.Insert(at, next);
                    expected.Insert(at, next++);
                    break;
                case 2:
                    var range = Enumerable.Range(next, random.Next(4)).ToArray();
                    next += 4;
                    var into = random.Next(count + 1);
                    items.InsertRange(into, range);
                    expected.InsertRange(into, range);
                    break;
                case 3 when count > 0:
                    var from = random.Next(count);
                    var length = random.Next(Math.Min(3, count - from) + 1);
                    items.RemoveRange(from, length);
                    expected.RemoveRange(from, length);
                    break;
                case 4 or 5 when count > 0:
                    var (source, target) = (random.Next(count), random.Next(count));
                    items.Move(source, target);
                    var moved = expected[source];
                    expected.RemoveAt(source);
                    expected.Insert(target, moved);
                    break;
                case 6 when count > 0:
                    var replaced = random.Next(count);
                    items[replaced] = next;
                    expected[replaced] = next++;
                    break;
                case 7 when random.Next(6) == 0:
                    var kept = expected.Where(_ => random.Next(3) > 0).OrderBy(_ => random.Next()).Append(next++).ToList();
                    items.Reset(kept);
                    expected.Clear();
                    expected.AddRange(kept);
                    break;
                default:
                    items.Add(next);
                    expected.Add(next++);
                    break;
            }
        }
    }
}
