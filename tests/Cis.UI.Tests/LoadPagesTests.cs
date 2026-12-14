using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// Items a block loads a page at a time (<see cref="LoadPages{TKey, TItem, TCursor}"/>): a list following them builds
/// the rows of a new page alone, a new key starts afresh, and the loads go with the block.
/// </summary>
public sealed class LoadPagesTests
{
    private readonly Signal<string> _key = new("a");
    private readonly List<(string Key, int? Cursor, CancellationToken Token, TaskCompletionSource<Page<string, int>> Answer)> _loads = new();

    private Task<Page<string, int>> First(string key, CancellationToken token) => Ask(key, null, token);

    private Task<Page<string, int>> Next(string key, int cursor, CancellationToken token) => Ask(key, cursor, token);

    private Task<Page<string, int>> Ask(string key, int? cursor, CancellationToken token)
    {
        // Continuations run as the test answers, so the outcome is posted to the window's thread by then.
        var answer = new TaskCompletionSource<Page<string, int>>();
        _loads.Add((key, cursor, token, answer));
        return answer.Task;
    }

    private void Answer(UIHarness ui, int load, Page<string, int> page)
    {
        _loads[load].Answer.SetResult(page);
        ui.Platform.RunPending();
        ui.Frames();
    }

    [Fact]
    public void A_list_of_the_pages_builds_only_the_rows_of_each_new_one()
    {
        PagedResource<string, string, int> found = null!;
        VirtualList<string> list = null!;
        var built = new List<string>();
        using var ui = new UIHarness(Window("Pages", size: new Size(200, 400), content: () =>
        {
            found = LoadPages(() => _key.Value, First, Next);
            list = VirtualList(found.Items, rowHeight: 20, template: item =>
            {
                built.Add(item.Peek());
                Label(Prop.From(item));
            });
        }));
        ui.Frames();
        Assert.Equal(("a", null), (_loads[0].Key, _loads[0].Cursor));

        Answer(ui, 0, new Page<string, int>(["a1", "a2"], 1));
        Assert.Equal(["a1", "a2"], built);
        _ = found.More();
        Answer(ui, 1, new Page<string, int>(["a3"]));
        Assert.Equal(["a1", "a2", "a3"], built);
        Assert.Equal(["a1", "a2", "a3"], Shown(list));

        // Another key: its first page in place of what was shown.
        _key.Value = "b";
        ui.Frames();
        Assert.Empty(Shown(list));
        Answer(ui, 2, new Page<string, int>(["b1"]));
        Assert.Equal(["b1"], Shown(list));
        Assert.False(found.HasMore.Peek());
    }

    /// <summary>The texts of the rows a list shows, top to bottom (the rows it keeps for later are hidden).</summary>
    private static string[] Shown(Element list) =>
        [.. Labels(list).OrderBy(row => row.BoundsInWindow.Y).Select(row => row.Text)];

    private static IEnumerable<Label> Labels(Element element) =>
        Enumerable.Range(0, element.ChildCount).Select(element.GetChild).Where(child => child.IsVisible)
            .SelectMany(child => child is Label label ? [label] : Labels(child));

    [Fact]
    public void What_loads_is_cancelled_when_its_block_goes()
    {
        var open = new Signal<bool>(true);
        PagedResource<string, string, int>? found = null;
        Label label = null!;
        using var ui = new UIHarness(Window("Pages", content: () =>
            Show(() => open.Value, () =>
            {
                found = LoadPages(() => _key.Value, First, Next);
                label = Label(() => found.Loading.Value ? "Loading…" : $"{found.Items.Count} items");
            })));
        ui.Frames();
        Answer(ui, 0, new Page<string, int>(["a1"], 1));
        Assert.Equal("1 items", label.Text);
        _ = found!.More();
        ui.Frames();
        Assert.Equal("Loading…", label.Text);

        open.Value = false;
        ui.Frames();
        Assert.True(_loads[1].Token.IsCancellationRequested);
        // Answering after all the same changes nothing, nor fails.
        _loads[1].Answer.SetException(new InvalidOperationException("torn down"));
        ui.Platform.RunPending();
        ui.Frames();
        Assert.Equal(["a1"], found.Items.Peek());
        _key.Value = "b";
        Assert.Equal(2, _loads.Count);
    }

    [Fact]
    public void Built_before_the_window_opens_it_loads_when_it_opens_and_never_if_gone_by_then()
    {
        var open = new Signal<bool>(true);
        var window = Window("Pages", content: () =>
        {
            _ = LoadPages(() => "kept", First, Next);
            Show(() => open.Value, () => LoadPages(() => "gone", First, Next));
        });
        // The window's thread isn't known yet.
        Assert.Empty(_loads);
        open.Value = false;

        using var ui = new UIHarness(window);
        Assert.Equal("kept", Assert.Single(_loads).Key);
    }

    [Fact]
    public void LoadPages_outside_a_block_says_where_it_belongs()
    {
        var e = Assert.Throws<InvalidOperationException>(() => LoadPages(() => _key.Value, First, Next));
        Assert.Contains("block", e.Message, StringComparison.Ordinal);
    }
}
