using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// Data a block loads (<see cref="Load{TKey, TValue}"/>): shown for the latest key on the window's thread, and let go
/// of with the block.
/// </summary>
public sealed class LoadTests
{
    private readonly Signal<string> _key = new("a");
    private readonly List<(string Key, CancellationToken Token, TaskCompletionSource<string> Answer)> _loads = new();

    private Task<string> Fetch(string key, CancellationToken token)
    {
        // Continuations run as the test answers, so the outcome is posted to the window's thread by then.
        var answer = new TaskCompletionSource<string>();
        _loads.Add((key, token, answer));
        return answer.Task;
    }

    [Fact]
    public void A_block_shows_what_it_loads_for_the_latest_key()
    {
        Label label = null!;
        using var ui = new UIHarness(Window("Load", content: () =>
        {
            var name = Load(() => _key.Value, Fetch, initial: "");
            label = Label(() => name.Loading.Value ? "Loading…" : name.Current.Value);
        }));
        ui.Frames();
        Assert.Equal("Loading…", label.Text);

        _loads[0].Answer.SetResult("A");
        ui.Platform.RunPending();
        ui.Frames();
        Assert.Equal("A", label.Text);

        _key.Value = "b";
        _key.Value = "c";
        ui.Frames();
        Assert.Equal("Loading…", label.Text);
        _loads[2].Answer.SetResult("C");
        _loads[1].Answer.SetResult("B");
        ui.Platform.RunPending();
        ui.Frames();
        Assert.Equal("C", label.Text);
    }

    [Fact]
    public void The_load_under_way_is_cancelled_when_its_block_goes()
    {
        var open = new Signal<bool>(true);
        IReadOnlySignal<string>? shown = null;
        using var ui = new UIHarness(Window("Load", content: () =>
            Show(() => open.Value, () =>
            {
                var name = Load(() => _key.Value, Fetch, initial: "");
                shown = name.Current;
                Label(() => name.Current.Value);
            })));
        ui.Frames();
        var load = Assert.Single(_loads);
        Assert.False(load.Token.IsCancellationRequested);

        open.Value = false;
        ui.Frames();
        Assert.True(load.Token.IsCancellationRequested);
        // Answering after all the same changes nothing, nor fails.
        load.Answer.SetException(new InvalidOperationException("torn down"));
        ui.Platform.RunPending();
        ui.Frames();
        Assert.Equal("", shown!.Peek());
        _key.Value = "b";
        Assert.Single(_loads);

        // Built again with the window open, it loads at once.
        open.Value = true;
        Assert.Equal(("b", 2), (_loads[1].Key, _loads.Count));
        _loads[1].Answer.SetResult("B");
        ui.Platform.RunPending();
        ui.Frames();
        Assert.Equal("B", shown!.Peek());
    }

    [Fact]
    public void Built_before_the_window_opens_it_loads_when_it_opens_and_never_if_gone_by_then()
    {
        var open = new Signal<bool>(true);
        var window = Window("Load", content: () =>
        {
            _ = Load(() => "kept", Fetch, initial: "");
            Show(() => open.Value, () => Load(() => "gone", Fetch, initial: ""));
        });
        // The window's thread isn't known yet.
        Assert.Empty(_loads);
        open.Value = false;

        using var ui = new UIHarness(window);
        Assert.Equal("kept", Assert.Single(_loads).Key);
    }

    [Fact]
    public void Load_outside_a_block_says_where_it_belongs()
    {
        var e = Assert.Throws<InvalidOperationException>(() => Load(() => _key.Value, Fetch, initial: ""));
        Assert.Contains("block", e.Message, StringComparison.Ordinal);
    }
}
